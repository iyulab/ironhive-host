using System.Text.Json;
using AwesomeAssertions;
using IronHive.Agent.Mode;
using IronHive.Agent.Permissions;
using IronHive.Cli.Infrastructure;
using IronHive.Cli.Services;
using IronHive.Host.Config;
using IronHive.Host.Protocol;
using IronHive.Host.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace IronHive.Host.Tests.Infrastructure;

/// <summary>
/// «Always approve» outside the terminal prompt: a client's answer is remembered as the terminal's is, and what is allowed can be
/// read and taken back, over the wire and with <c>/approvals</c>.
/// </summary>
public sealed class RememberedApprovalsTests : IDisposable
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "ironhive-remembered");

    private readonly ServiceProvider _services;

    public RememberedApprovalsTests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIronHiveServices();
        var config = new IronHiveConfig();
        config.Permissions.WorkingDirectory = Root;
        services.AddSingleton(config);
        _services = services.BuildServiceProvider();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHumanApprovalService Approver => _services.GetRequiredService<IHumanApprovalService>();

    private ApprovalMemory Memory => _services.GetRequiredService<ApprovalMemory>();

    private static ApprovalRequest Write(string path) => new()
    {
        ToolName = "WriteFile",
        Arguments = new Dictionary<string, object?> { ["path"] = path, ["content"] = "x" },
        RiskAssessment = RiskAssessment.Risky(RiskLevel.Medium, "asked", "Allow this operation?"),
    };

    [Fact]
    public async Task AClientsAlways_CoversTheNextCall_UntilItIsTakenBack_AndAPlainYesDoesNot()
    {
        var bridge = _services.GetRequiredService<HitlBridge>();
        var asked = new List<HitlRequestEvent>();
        var always = false;
        using var client = bridge.Attach((evt, token) =>
        {
            var request = (HitlRequestEvent)evt;
            asked.Add(request);
            var answer = new HitlResponseRequest(true, Id: request.Id, AlwaysApprove: always);
            _ = Task.Run(() => bridge.Resolve(answer), Ct);
            return Task.CompletedTask;
        });

        await Approver.RequestApprovalAsync(Write("a/one"), Ct);
        always = true;
        await Approver.RequestApprovalAsync(Write("a/one"), Ct);
        asked.Should().HaveCount(2, "a plain yes is for one call");
        asked[1].AlwaysCovers.Should().Be($"this tool for files in {Path.Combine(Root, "a")}");

        (await Approver.RequestApprovalAsync(Write("a/two"), Ct)).Approved.Should().BeTrue();
        asked.Should().HaveCount(2);
        await Approver.RequestApprovalAsync(Write("b/one"), Ct);
        asked.Should().HaveCount(3);

        Memory.Forget(Memory.List()[0].Key);
        await Approver.RequestApprovalAsync(Write("a/two"), Ct);
        asked.Should().HaveCount(4);
    }

    [Fact]
    public async Task ACallThatCannotBeRemembered_SaysNothingItWouldCover()
    {
        var bridge = _services.GetRequiredService<HitlBridge>();
        HitlRequestEvent? sent = null;
        using var client = bridge.Attach((evt, token) =>
        {
            sent = (HitlRequestEvent)evt;
            _ = Task.Run(() => bridge.Resolve(new HitlResponseRequest(true, Id: sent.Id, AlwaysApprove: true)), Ct);
            return Task.CompletedTask;
        });

        await Approver.RequestApprovalAsync(Write("a/one") with { Arguments = null }, Ct);

        sent!.AlwaysCovers.Should().BeNull();
        Memory.List().Should().BeEmpty();
    }

    [Fact]
    public async Task TheServer_ListsWhatIsAllowed_AndTakesItBack()
    {
        Memory.Remember(ApprovalScope.Of("k1", "WriteFile for files in a", ""));
        Memory.Remember(ApprovalScope.Of("k\0two", "ExecuteCommand: git log", ""));
        Memory.Remember(ApprovalScope.Of("k3", "web_search", ""));

        var answers = await AskServerAsync(Memory,
            """{"type":"list_approvals","id":"l1"}""",
            """{"type":"forget_approvals","keys":["k\u0000two","not there"],"id":"f1"}""",
            """{"type":"forget_approvals"}""");

        var lists = answers.Cast<ApprovalListEvent>().ToList();
        lists.Select(l => l.Id).Should().Equal("l1", "f1", null);
        lists[0].Approvals.Select(a => a.Label).Should().Equal("WriteFile for files in a", "ExecuteCommand: git log", "web_search");
        lists[0].Approvals[1].Key.Should().Be("k\0two");
        lists[1].Approvals.Select(a => a.Key).Should().Equal("k1", "k3");
        lists[2].Approvals.Should().BeEmpty();
        Memory.List().Should().BeEmpty();
    }

    [Fact]
    public async Task AServerWithoutAMemory_SaysSo()
    {
        var answer = (await AskServerAsync(memory: null, """{"type":"list_approvals","id":"l1"}""")).Should().ContainSingle().Subject;

        answer.Should().BeOfType<ErrorEvent>().Which.Should().Match<ErrorEvent>(e => e.Code == ErrorCodes.NotSupported && e.Id == "l1");
    }

    [Fact]
    public void TheSessionCommand_ListsWhatIsAllowed_AndTakesItBack()
    {
        ApprovalsPrompt.Run("/approvals", Memory).Should().ContainSingle().Which.Should().Contain("Nothing is always approved");
        Memory.Remember(ApprovalScope.Of("k1", "ExecuteCommand: ls [red]", ""));
        Memory.Remember(ApprovalScope.Of("k2", "web_search", ""));

        ApprovalsPrompt.Run("/approvals", Memory)[1].Should().Contain("1").And.Contain("ls [[red]]", "a command is not markup");
        foreach (var unclear in new[] { "/approvals forget", "/approvals forget 0", "/approvals forget 3", "/approvals clear", "/approvals forget -1" })
        {
            ApprovalsPrompt.Run(unclear, Memory).Should().ContainSingle().Which.Should().Contain("Use /approvals");
        }

        Memory.List().Should().HaveCount(2);
        ApprovalsPrompt.Run("/approvals forget 1", Memory).Should().ContainSingle().Which.Should().Contain("ls [[red]]");
        Memory.List().Select(a => a.Key).Should().Equal("k2");
        ApprovalsPrompt.Run("/Approvals forget ALL", Memory);
        Memory.List().Should().BeEmpty();
    }

    [Theory]
    [InlineData("/approvals", true)]
    [InlineData("/approvals forget 1", true)]
    [InlineData("/approvalsheet", false)]
    [InlineData("what does /approvals do?", false)]
    public void OnlyTheCommandItself_IsNotSentToTheModel(string prompt, bool meant) =>
        ApprovalsPrompt.IsMeant(prompt).Should().Be(meant);

    private static async Task<List<ServerEvent>> AskServerAsync(ApprovalMemory? memory, params string[] lines)
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, PropertyNameCaseInsensitive = true };
        using var input = new StringReader(string.Join('\n', lines));
        await using var output = new StringWriter();
        var runner = new AgentServerRunner(
            (_, _) => AsyncEnumerable.Empty<ServerEvent>(), NullLogger<AgentServerRunner>.Instance, options)
        { Approvals = memory };

        await runner.RunAsync(input, output, Ct);

        return [.. output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => JsonSerializer.Deserialize<ServerEvent>(line, options)!)];
    }

    public void Dispose() => _services.Dispose();
}

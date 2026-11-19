using System.Text.Json;
using AwesomeAssertions;
using IronHive.Agent.ErrorRecovery;
using IronHive.Host.Protocol;
using IronHive.Host.Server;
using Microsoft.Extensions.AI;

namespace IronHive.Host.Tests.Server;

/// <summary>
/// A turn may declare tools the client runs (<see cref="TurnOptions.HostTools"/>). The mapper offers them to the model as
/// declarations - callable by the model, runnable by nobody on the server - beside the tools the agent has, and refuses
/// anything it cannot honour with <see cref="InvalidHostToolsException"/> instead of dropping it.
/// </summary>
public class HostToolDeclarationsTests
{
    private static readonly IReadOnlyList<AITool> Registered =
    [
        AIFunctionFactory.Create(() => "read", "ReadFile"),
        AIFunctionFactory.Create(() => "write", "WriteFile"),
    ];

    private static JsonElement Schema(string json = """{"type":"object","properties":{"tab":{"type":"string"}},"required":["tab"]}""") =>
        JsonDocument.Parse(json).RootElement.Clone();

    private static TurnOptions Declaring(params HostToolDeclaration[] tools) => new() { HostTools = tools };

    private static HostToolDeclaration Tool(string name = "read_page", string description = "Reads one open tab.", string? schema = null) =>
        new(name, description, schema is null ? Schema() : Schema(schema));

    [Fact]
    public void Declarations_AreOfferedBesideTheRegisteredTools_AsDeclarationsNobodyRunsOnTheServer()
    {
        var chat = TurnOptionsMapper.ToChatOptions(Declaring(Tool()), Registered)!;

        chat.Tools!.Select(t => t.Name).Should().Equal("ReadFile", "WriteFile", "read_page");
        var declared = chat.Tools![2].Should().BeAssignableTo<AIFunctionDeclaration>().Which;
        declared.Should().NotBeAssignableTo<AIFunction>("a tool the server could run would be run by the server");
        declared.Description.Should().Be("Reads one open tab.");
        declared.JsonSchema.GetProperty("required")[0].GetString().Should().Be("tab");
        chat.Tools.Take(2).Should().OnlyContain(t => Registered.Contains(t), "the registered tools stay the same instances");
    }

    [Fact]
    public void Declarations_FollowTheToolNamesSubset_AndStandAloneWhenNoToolsAreSelected()
    {
        var subset = TurnOptionsMapper.ToChatOptions(new TurnOptions(ToolNames: ["ReadFile"]) { HostTools = [Tool()] }, Registered)!;
        var none = TurnOptionsMapper.ToChatOptions(new TurnOptions(ToolNames: []) { HostTools = [Tool()] }, Registered)!;

        subset.Tools!.Select(t => t.Name).Should().Equal("ReadFile", "read_page");
        none.Tools!.Select(t => t.Name).Should().Equal("read_page");
    }

    [Fact]
    public void NoDeclarations_LeavesTheToolsAlone()
    {
        TurnOptionsMapper.ToChatOptions(new TurnOptions { HostTools = [] }, Registered)!.Tools
            .Should().BeNull("an empty list declares nothing, so the loop's own tools stay");
        TurnOptionsMapper.ToChatOptions(new TurnOptions(ToolNames: ["ReadFile"]) { HostTools = [] }, Registered)!.Tools!
            .Select(t => t.Name).Should().Equal("ReadFile");
    }

    [Fact]
    public void ADeclaredTool_CanBeRequiredByTheToolMode()
    {
        var chat = TurnOptionsMapper.ToChatOptions(new TurnOptions(ToolMode: "require:read_page") { HostTools = [Tool()] }, Registered)!;

        chat.ToolMode.Should().BeOfType<RequiredChatToolMode>().Which.RequiredFunctionName.Should().Be("read_page");
    }

    [Theory]
    [InlineData("ReadFile")]
    [InlineData("WriteFile")]
    public void ANameThatIsAlreadyAnAgentTool_IsRefused_EvenWhenToolNamesLeavesItOut(string name)
    {
        var act = () => TurnOptionsMapper.ToChatOptions(new TurnOptions(ToolNames: []) { HostTools = [Tool(name)] }, Registered);

        act.Should().Throw<InvalidHostToolsException>().Which.Message.Should().Contain(name).And.Contain("already");
    }

    [Fact]
    public void ARepeatedName_IsRefused()
    {
        var act = () => TurnOptionsMapper.ToChatOptions(Declaring(Tool("read_page"), Tool("read_page")), Registered);

        act.Should().Throw<InvalidHostToolsException>().Which.Message.Should().Contain("read_page").And.Contain("twice");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("read page")]
    [InlineData("message.send")]
    [InlineData("héllo")]
    [InlineData("read_page\n")]
    public void ANameTheProvidersCannotCarry_IsRefused(string name)
    {
        var act = () => TurnOptionsMapper.ToChatOptions(Declaring(Tool(name)), Registered);

        act.Should().Throw<InvalidHostToolsException>().Which.Message.Should().Contain("name");
    }

    [Fact]
    public void Bounds_AreEnforced_NamingWhatWasExceeded()
    {
        var tooMany = Enumerable.Range(0, HostToolLimits.MaxTools + 1).Select(i => Tool($"tool_{i}")).ToArray();
        var longName = new string('a', HostToolLimits.MaxNameLength + 1);
        var longDescription = new string('d', HostToolLimits.MaxDescriptionLength + 1);
        var bigSchema = """{"type":"object","description":"{0}"}""".Replace("{0}", new string('s', HostToolLimits.MaxSchemaLength));

        FluentActions.Invoking(() => TurnOptionsMapper.ToChatOptions(Declaring(tooMany), Registered))
            .Should().Throw<InvalidHostToolsException>().Which.Message.Should().Contain(HostToolLimits.MaxTools.ToString(System.Globalization.CultureInfo.InvariantCulture));
        FluentActions.Invoking(() => TurnOptionsMapper.ToChatOptions(Declaring(Tool(longName)), Registered))
            .Should().Throw<InvalidHostToolsException>().Which.Message.Should().Contain("name");
        FluentActions.Invoking(() => TurnOptionsMapper.ToChatOptions(Declaring(Tool(description: longDescription)), Registered))
            .Should().Throw<InvalidHostToolsException>().Which.Message.Should().Contain("description");
        FluentActions.Invoking(() => TurnOptionsMapper.ToChatOptions(Declaring(Tool(schema: bigSchema)), Registered))
            .Should().Throw<InvalidHostToolsException>().Which.Message.Should().Contain("schema");
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("true")]
    [InlineData("\"object\"")]
    public void ASchemaThatIsNotAnObject_IsRefused(string schema)
    {
        var act = () => TurnOptionsMapper.ToChatOptions(Declaring(Tool(schema: schema)), Registered);

        act.Should().Throw<InvalidHostToolsException>().Which.Message.Should().Contain("schema");
    }

    [Fact]
    public void ADefaultInputSchema_IsRefused_BecauseTheClientNamedNone()
    {
        var act = () => TurnOptionsMapper.ToChatOptions(Declaring(new HostToolDeclaration("read_page", "Reads.", default)), Registered);

        act.Should().Throw<InvalidHostToolsException>().Which.Message.Should().Contain("schema");
    }

    [Fact]
    public void TheRefusal_IsAnArgumentException_AndReachesTheClientCodedInvalidHostTools()
    {
        var thrown = FluentActions.Invoking(() => TurnOptionsMapper.ToChatOptions(Declaring(Tool("ReadFile")), Registered))
            .Should().Throw<InvalidHostToolsException>().Which;

        thrown.Should().BeAssignableTo<ArgumentException>("callers that treat bad options as invalid input keep working");
        TurnFailures.ToErrorEvent(thrown, new ErrorRecoveryService()).Code.Should().Be(ErrorCodes.InvalidHostTools);
    }
}

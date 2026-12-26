using System.Reflection;
using System.Text.Json;
using AwesomeAssertions;
using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Cli.Commands;
using IronHive.Host.Protocol;

namespace IronHive.Host.Tests.Cli;

/// <summary>
/// A program that starts <c>ironhive run</c> reads its output with <see cref="RunOutput"/> and tells one end from another by
/// constants, not by text.
/// </summary>
public sealed class RunOutputTests
{
    public static TheoryData<RunRecord> Records() =>
    [
        new RunStartRecord("s1"),
        new RunThinkingRecord("hm"),
        new RunTextRecord("hello"),
        new RunAddendumRecord("note"),
        new RunToolCallRecord("c1", "ReadFile", "{}"),
        new RunToolResultRecord("c1", "ReadFile", null, ToolRefusalCodes.Denied, "no"),
        new RunDoneRecord("s1", StopReasons.StepLimit, 5, 3, 1, 1, new RunUsage(10, 2, 12, 4, null)),
        new RunErrorRecord("down", RunErrorKinds.Provider, StopReasons.Error, null, null),
    ];

    [Theory]
    [MemberData(nameof(Records))]
    public void EveryRecord_IsReadAsItWasWritten(RunRecord record) =>
        RunOutput.ReadLine(RunOutput.WriteLine(record)).Should().Be(record);

    [Fact]
    public void EveryKindOfRecord_IsInTheListAbove() =>
        Records().Select(r => r.Data.GetType()).Should().BeEquivalentTo(
            typeof(RunRecord).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(RunRecord)) && t != typeof(RunUnknownRecord)));

    [Fact]
    public void ANewerVersionsRecordsAndKeys_DoNotStopAReader()
    {
        const string line = """{"type":"progress","percent":40}""";

        var unknown = RunOutput.ReadLine(line).Should().BeOfType<RunUnknownRecord>().Subject;
        unknown.Type.Should().Be("progress");
        unknown.Json.GetProperty("percent").GetInt32().Should().Be(40);
        RunOutput.WriteLine(unknown).Should().Be(line);

        RunOutput.ReadLine("""{"new_key":1,"content":"hi","type":"text"}""").Should().Be(new RunTextRecord("hi"));
    }

    [Fact]
    public void AnOlderVersionsRefusal_WithoutItsKind_IsReadAsNotSaid() =>
        RunOutput.ReadLine("""{"type":"tool_result","id":"c1","name":"X","success":false,"result":"no"}""")
            .Should().Be(new RunToolResultRecord("c1", "X", false, null, "no"));

    [Fact]
    public void AnEmptyLine_IsNoRecord_AndOtherText_IsRefused()
    {
        RunOutput.ReadLine("  ").Should().BeNull();
        foreach (var text in new[] { "Loading model...", "[1]", """{"content":"x"}""", """{"type":3}""" })
        {
            FluentActions.Invoking(() => RunOutput.ReadLine(text)).Should().Throw<JsonException>(text);
        }
    }

    [Fact]
    public void TheDocument_IsReadAsItWasWritten_AlsoTheShortOneOfARunThatDidNotStart()
    {
        var document = new RunDocument
        {
            Content = "done",
            StopReason = StopReasons.Completed,
            DurationMs = 7,
            ToolCalls = 1,
            RefusedToolCalls = 1,
            Calls = [new RunCall("X", RunCallOutcomes.Refused, ToolRefusalCodes.Rejected, "{}", "no")],
            Thinking = new RunThinking("hm", null),
            Usage = new RunUsage(1, 2, 3, null, null),
            SessionId = "s1",
        };
        RunOutput.ReadDocument(RunOutput.WriteDocument(document)).Should().BeEquivalentTo(document);

        var notStarted = RunOutput.ReadDocument(OneShotWire.StartFailure(OneShotFormat.Json, "no key")!);
        notStarted.Error.Should().Be("no key");
        notStarted.ErrorKind.Should().Be(RunErrorKinds.Run);
        notStarted.StopReason.Should().Be(StopReasons.Error);
        notStarted.Calls.Should().BeEmpty();
        notStarted.Content.Should().BeEmpty();
    }

    // The agent names its reasons in enums; the words on the wire are made from them. A new one needs its constant.
    [Fact]
    public void EveryReasonTheAgentCanGive_HasItsConstant()
    {
        Constants(typeof(StopReasons)).Should().Contain(Enum.GetValues<TurnStopReason>().Select(RunOutcome.ReasonOf));
        Constants(typeof(ToolRefusalCodes)).Should().Contain(Enum.GetValues<ToolCallRefusalKind>().Select(kind =>
            RunOutcome.RefusalKindOf(new ToolCallResult { ToolName = "X", Arguments = "{}", Result = "", RefusalKind = kind })));
    }

    private static List<string?> Constants(Type type) =>
        [.. type.GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string?)f.GetRawConstantValue())];
}

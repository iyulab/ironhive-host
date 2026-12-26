using AwesomeAssertions;
using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Cli.Commands;

namespace IronHive.Host.Tests.Cli;

/// <summary>
/// The exact text of every record a one-shot run writes: programs parse it, some by hand, so its keys, their order and its
/// nulls do not change by accident.
/// </summary>
public sealed class OneShotRecordTextTests
{
    private static readonly RunReport Report = new(
        "It is «done».",
        TurnStopReason.StepLimit,
        [
            new ToolCallResult { CallId = "c1", ToolName = "ReadFile", Arguments = "{\"path\":\"a.txt\"}", Result = "x", Success = true },
            new ToolCallResult { CallId = "c2", ToolName = "ExecuteCommand", Arguments = "{}", Result = "not allowed", Success = false, RefusalKind = ToolCallRefusalKind.ApprovalUnavailable },
            new ToolCallResult { CallId = "c3", ToolName = "WriteFile", Arguments = "{}", Result = "", Success = null },
        ],
        new ThinkingContent { Content = "hm", TokenCount = 3 },
        new TokenUsage { InputTokens = 10, OutputTokens = 2, CachedInputTokens = 4 },
        ["c3"]);

    private static async Task<string> WrittenAsync(OneShotFormat format, Func<OneShotOutput, Task> write)
    {
        using var stdout = new StringWriter { NewLine = "\n" };
        await write(OneShotOutput.Create(format, new RunCommand.Settings { ShowThinking = true }, stdout, TextWriter.Null));
        return stdout.ToString().ReplaceLineEndings("\n");
    }

    [Fact]
    public async Task JsonLines()
    {
        var text = await WrittenAsync(OneShotFormat.Jsonl, async output =>
        {
            await output.StartAsync("s1");
            await output.AddAsync(new AgentResponseChunk { ThinkingDelta = "hm" });
            await output.AddAsync(new AgentResponseChunk { TextDelta = "It's <b>" });
            await output.AddAsync(new AgentResponseChunk { Addendum = "note" });
            await output.AddAsync(new AgentResponseChunk { ToolCallDelta = new ToolCallChunk { Id = "c1", NameDelta = "ReadFile", ArgumentsDelta = "{}", IsComplete = true } });
            await output.AddAsync(new AgentResponseChunk { ToolResult = Report.ToolCalls[0] });
            await output.AddAsync(new AgentResponseChunk { ToolResult = Report.ToolCalls[1] });
            await output.EndAsync(Report, 5);
            await output.FailAsync("timeout", "too long", null, Report with { Usage = null }, 5);
            await output.FailAsync("error", "refused", "provider", Report, 5);
        });

        text.Should().Be("""
            {"type":"start","session_id":"s1"}
            {"type":"thinking","content":"hm"}
            {"type":"text","content":"It\u0027s \u003Cb\u003E"}
            {"type":"addendum","content":"note"}
            {"type":"tool_call","id":"c1","name":"ReadFile","arguments":"{}"}
            {"type":"tool_result","id":"c1","name":"ReadFile","success":true,"refusal_kind":null,"result":"x"}
            {"type":"tool_result","id":"c2","name":"ExecuteCommand","success":false,"refusal_kind":"approval_unavailable","result":"not allowed"}
            {"type":"done","session_id":"s1","stop_reason":"step_limit","duration_ms":5,"tool_calls":3,"refused_tool_calls":1,"failed_tool_calls":0,"usage":{"input_tokens":10,"output_tokens":2,"total_tokens":12,"cached_input_tokens":4}}
            {"type":"error","error":"too long","error_kind":null,"stop_reason":"timeout","session_id":"s1","usage":null}
            {"type":"error","error":"refused","error_kind":"provider","stop_reason":"error","session_id":"s1","usage":{"input_tokens":10,"output_tokens":2,"total_tokens":12,"cached_input_tokens":4}}

            """.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task JsonDocument()
    {
        var text = await WrittenAsync(OneShotFormat.Json, async output =>
        {
            await output.StartAsync("s1");
            await output.EndAsync(Report, 5);
        });

        text.Should().Be("""
            {
              "error": null,
              "error_kind": null,
              "content": "It is \u00ABdone\u00BB.",
              "stop_reason": "step_limit",
              "duration_ms": 5,
              "tool_calls": 3,
              "refused_tool_calls": 1,
              "failed_tool_calls": 0,
              "calls": [
                {
                  "tool": "ReadFile",
                  "outcome": "ok",
                  "refusal_kind": null,
                  "arguments": "{\u0022path\u0022:\u0022a.txt\u0022}",
                  "refusal": null
                },
                {
                  "tool": "ExecuteCommand",
                  "outcome": "refused",
                  "refusal_kind": "approval_unavailable",
                  "arguments": "{}",
                  "refusal": "not allowed"
                },
                {
                  "tool": "WriteFile",
                  "outcome": "unfinished",
                  "refusal_kind": null,
                  "arguments": "{}",
                  "refusal": null
                }
              ],
              "thinking": {
                "content": "hm",
                "token_count": 3
              },
              "usage": {
                "input_tokens": 10,
                "output_tokens": 2,
                "total_tokens": 12,
                "cached_input_tokens": 4
              },
              "session_id": "s1"
            }

            """.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void ARunThatDidNotStart()
    {
        OneShotWire.StartFailure(OneShotFormat.Json, "no key")!.ReplaceLineEndings("\n").Should().Be("""
            {
              "error": "no key",
              "error_kind": "run",
              "stop_reason": "error",
              "duration_ms": 0,
              "session_id": null
            }
            """.ReplaceLineEndings("\n"));
        OneShotWire.StartFailure(OneShotFormat.Jsonl, "no key").Should().Be(
            """{"type":"error","error":"no key","error_kind":"run","stop_reason":"error","session_id":null,"usage":null}""");
    }
}

using System.Text.Json;
using AwesomeAssertions;
using IronHive.Host.Protocol;

namespace IronHive.Host.Tests.Server;

/// <summary>
/// The wire shape of tools the client runs: the <c>tool_result</c> request that answers a turn ended with
/// <c>awaiting_host_tools</c>, and the per-turn declarations that offer the client's tools to the model.
/// </summary>
public class HostToolsProtocolTests
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    [Fact]
    public void ToolResultRequest_SerializesAsToolResult_WithOneEntryPerCall_AndOmitsIsErrorWhenFalse()
    {
        ServerRequest request = new ToolResultRequest(
        [
            new HostToolResult("c1", "page text"),
            new HostToolResult("c2", "no such tab", IsError: true),
        ]);

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(request, Options));
        var root = doc.RootElement;

        root.GetProperty("type").GetString().Should().Be("tool_result");
        var results = root.GetProperty("results");
        results.GetArrayLength().Should().Be(2);
        results[0].GetProperty("call_id").GetString().Should().Be("c1");
        results[0].GetProperty("output").GetString().Should().Be("page text");
        results[0].TryGetProperty("is_error", out _).Should().BeFalse("false is the default and stays off the wire");
        results[1].GetProperty("is_error").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public void ToolResultRequest_ReadsFromTheWire()
    {
        const string json = """{"type":"tool_result","results":[{"call_id":"c1","output":"ok"},{"call_id":"c2","output":"boom","is_error":true}]}""";

        var request = JsonSerializer.Deserialize<ServerRequest>(json, Options).Should().BeOfType<ToolResultRequest>().Which;

        request.Results.Should().HaveCount(2);
        request.Results[0].Should().Be(new HostToolResult("c1", "ok"));
        request.Results[1].Should().Be(new HostToolResult("c2", "boom", IsError: true));
    }

    [Fact]
    public void TurnOptions_CarryHostToolDeclarations_AndOmitThemWhenNull()
    {
        var schema = JsonDocument.Parse("""{"type":"object","properties":{"tab":{"type":"string"}},"required":["tab"]}""").RootElement.Clone();
        ServerRequest withTools = new UserMessageRequest("read it", Options: new TurnOptions
        {
            HostTools = [new HostToolDeclaration("read_page", "Reads one open tab.", schema)],
        });
        ServerRequest without = new UserMessageRequest("hello", Options: new TurnOptions(ToolNames: ["a"]));

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(withTools, Options));
        var declared = doc.RootElement.GetProperty("options").GetProperty("host_tools");
        declared.GetArrayLength().Should().Be(1);
        declared[0].GetProperty("name").GetString().Should().Be("read_page");
        declared[0].GetProperty("description").GetString().Should().Be("Reads one open tab.");
        declared[0].GetProperty("input_schema").GetProperty("required")[0].GetString().Should().Be("tab");

        JsonSerializer.Serialize(without, Options).Should().NotContain("host_tools");

        var roundTripped = JsonSerializer.Deserialize<ServerRequest>(JsonSerializer.Serialize(withTools, Options), Options)
            .Should().BeOfType<UserMessageRequest>().Which;
        roundTripped.Options!.HostTools.Should().ContainSingle().Which.Name.Should().Be("read_page");
    }

    [Fact]
    public void TheNewCodes_HaveTheirWireSpellings()
    {
        ErrorCodes.NoPendingHostTools.Should().Be("no_pending_host_tools");
        ErrorCodes.HostResultsMismatch.Should().Be("host_results_mismatch");
        ErrorCodes.HostToolsPending.Should().Be("host_tools_pending");
        ErrorCodes.InvalidHostTools.Should().Be("invalid_host_tools");
        ToolRefusalCodes.MixedRound.Should().Be("mixed_round");
    }

    [Fact]
    public void ToolStartEvent_MarksAHostRunCall_OnlyWhenItIsOne()
    {
        JsonSerializer.Serialize<ServerEvent>(new ToolStartEvent("read_page", null, "c1") { HostRun = true }, Options)
            .Should().Contain("\"host_run\":true");
        JsonSerializer.Serialize<ServerEvent>(new ToolStartEvent("read_file", null, "c2"), Options)
            .Should().NotContain("host_run");
    }
}

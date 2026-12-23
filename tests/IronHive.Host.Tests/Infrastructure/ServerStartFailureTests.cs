using System.Text.Json;
using AwesomeAssertions;
using IronHive.Agent.Loop;
using IronHive.Cli.Commands;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Config;
using IronHive.Host.Protocol;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace IronHive.Host.Tests.Infrastructure;

/// <summary>
/// <c>run --server</c> that cannot start its loop: stdout is the protocol channel, so a client reading every line as a wire
/// event gets the reason as an <c>error</c> event instead of a sentence it cannot parse.
/// </summary>
public sealed class ServerStartFailureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_server_whose_loop_cannot_be_created_ends_with_the_error_event_and_exit_code_1()
    {
        var factory = Substitute.For<IHostAgentLoopFactory>();
        factory.CreateWithPipelineAsync(Arg.Any<AgentLoopFactoryOptions>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("llama-server failed to start: the process exited before answering /health."));
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = await new RunCommand(factory).RunServerModeAsync(new RunCommand.Settings { Server = true }, Ct, stdout, stderr);

        exit.Should().Be(1);
        using var doc = JsonDocument.Parse(stdout.ToString().Trim());
        doc.RootElement.GetProperty("type").GetString().Should().Be("error");
        doc.RootElement.GetProperty("code").GetString().Should().Be("start_failed");
        doc.RootElement.GetProperty("message").GetString().Should().Contain("llama-server failed to start");
        stderr.ToString().Should().Contain("llama-server failed to start");
    }

    [Fact]
    public async Task The_command_lines_limits_apply_to_a_server_before_its_loop_is_created()
    {
        var config = new IronHiveConfig();
        (int? Window, int? Output) seen = default;
        var factory = Substitute.For<IHostAgentLoopFactory>();
        factory.CreateWithPipelineAsync(Arg.Any<AgentLoopFactoryOptions>(), Arg.Any<CancellationToken>()).Returns<CreatedAgentLoop>(_ =>
        {
            seen = (config.Compaction.MaxContextTokens, config.ChatBehavior.MaxOutputTokens);
            throw new InvalidOperationException("enough");
        });

        await new RunCommand(factory, config: config).RunServerModeAsync(
            new RunCommand.Settings { Server = true, MaxContextTokens = 32_000, MaxOutputTokens = 900 }, Ct, new StringWriter(), new StringWriter());

        seen.Should().Be((32_000, 900));
    }

    [Fact]
    public async Task A_provider_named_without_its_model_ends_the_server_with_an_error_event_that_names_what_is_missing()
    {
        var factory = Substitute.For<IHostAgentLoopFactory>();
        var config = new IronHiveConfig { OpenAICompatible = { Endpoint = "http://gateway:8000/v1" } };
        var stdout = new StringWriter();

        var exit = await new RunCommand(factory, config: config).RunServerModeAsync(
            new RunCommand.Settings { Server = true, Provider = "openaiCompatible", Model = "m" }, Ct, stdout, new StringWriter());

        exit.Should().Be(1);
        using var doc = JsonDocument.Parse(stdout.ToString().Trim());
        doc.RootElement.GetProperty("message").GetString().Should().Contain("'openaiCompatible'").And.Contain("model is not set");
        await factory.DidNotReceive().CreateWithPipelineAsync(Arg.Any<AgentLoopFactoryOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_start_failure_is_one_error_event_on_stdout_and_the_sentence_on_stderr()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        await ServerStartFailure.ReportAsync(new InvalidOperationException("llama-server failed to start"), stdout, stderr, Ct);

        var lines = stdout.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var line = lines.Should().ContainSingle().Which;
        using var doc = JsonDocument.Parse(line);
        doc.RootElement.GetProperty("type").GetString().Should().Be("error");
        doc.RootElement.GetProperty("message").GetString().Should().Be("llama-server failed to start");
        doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.StartFailed).And.Be("start_failed");
        stderr.ToString().Should().Contain("Error: llama-server failed to start");
        stdout.ToString().Should().NotContain("Error:", "stdout carries wire events only");
    }

    [Fact]
    public void A_built_in_provider_without_its_model_is_named_with_what_it_lacks()
    {
        // The reported case: the endpoint is set, the model variable is not, and `-p openaiCompatible -m <model>` names the provider.
        var config = new IronHiveConfig { OpenAICompatible = { Endpoint = "http://gateway:8000/v1" } };

        var message = ServerStartFailure.UnconfiguredProviderMessage("openaiCompatible", config);

        message.Should().Contain("openaiCompatible").And.Contain("model is not set").And.Contain("config.yaml");
    }

    [Fact]
    public void An_alias_of_a_built_in_provider_is_named_by_its_own_name()
    {
        var config = new IronHiveConfig();

        ServerStartFailure.UnconfiguredProviderMessage("claude", config).Should().StartWith("Provider 'anthropic' is built in but not configured");
    }

    [Fact]
    public void A_configured_provider_a_local_provider_and_a_missing_config_say_nothing()
    {
        var configured = new IronHiveConfig { OpenAICompatible = { Endpoint = "http://gateway:8000/v1", Model = "m" } };

        ServerStartFailure.UnconfiguredProviderMessage("openaiCompatible", configured).Should().BeNull("a complete block needs no explanation");
        ServerStartFailure.UnconfiguredProviderMessage("lmsupply", new IronHiveConfig()).Should().BeNull("the local provider is not a configured block");
        ServerStartFailure.UnconfiguredProviderMessage("somethingElse", new IronHiveConfig()).Should().BeNull("an unknown name keeps the factory's own message");
        ServerStartFailure.UnconfiguredProviderMessage(null, new IronHiveConfig()).Should().BeNull();
        ServerStartFailure.UnconfiguredProviderMessage("openaiCompatible", null).Should().BeNull();
    }
}

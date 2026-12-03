using System.Net;
using System.Net.Sockets;
using AwesomeAssertions;
using IronHive.Host.Config;
using Microsoft.Extensions.AI;
using CliServices = IronHive.Cli.Infrastructure.ServiceCollectionExtensions;

namespace IronHive.Host.Tests.Config;

/// <summary>
/// <c>apiKeySource</c>: a provider's key read from an environment variable or a file on every request - for a credential that
/// expires and is refreshed by something else. The source is the whole credential decision: no value means no request.
/// </summary>
[Collection(nameof(ProcessWorkingDirectoryScope))]
public sealed class ProviderKeySourceTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _dir = Directory.CreateTempSubdirectory("ironhive-keysource-").FullName;
    private readonly HttpListener _listener = new();
    private readonly List<string?> _authorizations = [];
    private readonly string _origin;

    public ProviderKeySourceTests()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        _origin = $"http://localhost:{port}";
        _listener.Prefixes.Add(_origin + "/");
        _listener.Start();
        _ = Task.Run(ServeAsync);
    }

    public void Dispose()
    {
        _listener.Close();
        Directory.Delete(_dir, recursive: true);
    }

    [Theory]
    [InlineData("openai", "openai")]
    [InlineData("gpustack", "gpuStack")]
    [InlineData("openaiCompatible", "openaiCompatible")]
    [InlineData("xai", "xai")]
    [InlineData("gateway", "providers")]
    public async Task ABlockWithAFileSource_SendsWhatTheFileHoldsAtEachRequest_AndNothingWhenItIsEmpty(string provider, string section)
    {
        var token = Token("key-1");
        var config = Load(provider == "gateway"
            ? $"providers:\n  - id: gateway\n    wire: Anthropic\n    baseUrl: {_origin}\n    model: m\n    apiKeySource: '{Source(token)}'"
            : $"{section}:\n  endpoint: {_origin}/v1\n  model: m\n  apiKeySource: '{Source(token)}'");
        await using var registered = CliServices.ProviderFactories(config)[provider]();
        var chat = await registered.GetChatClientAsync(cancellationToken: Ct);
        Func<Task> send = () => chat.GetResponseAsync("hi", cancellationToken: Ct);

        (await SentAsync(send)).Should().Be("Bearer key-1");
        // Same length and the same write time, as a projected volume swapped through a link looks: the file is still read.
        var written = File.GetLastWriteTimeUtc(token);
        Token("key-2");
        File.SetLastWriteTimeUtc(token, written);
        (await SentAsync(send)).Should().Be("Bearer key-2");

        Token("  ");
        var before = Count;
        (await send.Should().ThrowAsync<Exception>()).Which.ToString().Should().Contain("apiKeySource");
        await Task.Delay(100, Ct);
        Count.Should().Be(before, "no request goes out without the key - not the older one, not an empty one");
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("openaiCompatible")]
    [InlineData("gpustack")]
    [InlineData("xai")]
    public async Task TheModelList_AsksTheSameSource(string provider)
    {
        var token = Token("key-1");
        var section = provider == "gpustack" ? "gpuStack" : provider;
        await using var registered = CliServices.ProviderFactories(
            Load($"{section}:\n  endpoint: {_origin}/v1\n  model: m\n  apiKeySource: '{Source(token)}'"))[provider]();

        Token("key-2");

        (await SentAsync(() => registered.GetAvailableModelsAsync(Ct))).Should().Be("Bearer key-2");
    }

    // These two have no endpoint setting to point at a stub: the resolver their registration hands the library is read directly.
    [Fact]
    public void TheAnthropicAndGoogleRegistrations_HandTheLibraryTheSource()
    {
        var token = Token("key-1");
        var config = Load($"anthropic:\n  model: m\n  apiKeySource: '{Source(token)}'\ngoogleai:\n  model: m\n  apiKeySource: '{Source(token)}'");
        var anthropic = CliServices.CreateAnthropicConfig(config.Anthropic);
        var google = CliServices.CreateGoogleAIConfig(config.GoogleAI);

        anthropic.ApiKeyResolver!().Should().Be("key-1");
        google.ApiKeyResolver!().Should().Be("key-1");
        Token("key-2");
        anthropic.ApiKeyResolver!().Should().Be("key-2");
        google.ApiKeyResolver!().Should().Be("key-2");

        File.Delete(token);
        anthropic.Invoking(c => c.ApiKeyResolver!()).Should().Throw<InvalidOperationException>().WithMessage("anthropic.apiKeySource*gave no value*");
        google.Invoking(c => c.ApiKeyResolver!()).Should().Throw<InvalidOperationException>().WithMessage("googleai.apiKeySource*gave no value*");
    }

    [Theory]
    [InlineData("openai", "OPENAI_API_KEY")]
    [InlineData("anthropic", "ANTHROPIC_API_KEY")]
    [InlineData("googleai", "GOOGLEAI_API_KEY")]
    [InlineData("xai", "XAI_API_KEY")]
    [InlineData("openaiCompatible", "OPENAI_COMPATIBLE_API_KEY")]
    [InlineData("gpuStack", "GPUSTACK_API_KEY")]
    public void ASourceInTheBlock_IsNotReplacedByTheKeyVariable(string section, string variable)
    {
        using var env = new ScopedEnv((variable, "from-the-environment"));

        var endpoint = section is "anthropic" or "googleai" ? string.Empty : $"  endpoint: {_origin}\n";
        var config = Load($"{section}:\n{endpoint}  model: m\n  apiKeySource: env:MY_ROTATING_KEY");

        var block = Block(config, section);
        block.ApiKey.Should().BeNull();
        block.Configured.Should().BeTrue("a source is a key");
        ProviderBlocks.Problems(config).Should().BeEmpty();
    }

    [Fact]
    public void BothAKeyAndASource_AreAProblem()
    {
        var config = Load("openai:\n  model: m\n  apiKey: k\n  apiKeySource: env:X\nproviders:\n  - id: a\n    wire: Anthropic\n    baseUrl: https://a.example.com\n    model: m\n    apiKey: k\n    apiKeySource: env:X");

        ProviderBlocks.Problems(config).Should().BeEquivalentTo(
            "openai.apiKey and openai.apiKeySource are both set; set one",
            "providers[0].apiKey and providers[0].apiKeySource are both set; set one");
    }

    // A key pasted where a source belongs must not be printed back.
    [Theory]
    [InlineData("sk-pasted-secret")]
    [InlineData("Bearer file:/run/token")]
    [InlineData("env:")]
    public void ATextThatIsNotASource_IsAProblemThatDoesNotQuoteIt(string text)
    {
        var config = Load($"anthropic:\n  model: m\n  apiKeySource: '{text}'");

        ProviderBlocks.Problems(config).Should().Equal("anthropic.apiKeySource must be 'env:NAME' or 'file:PATH' (the variable or file holds the key alone)");
    }

    [Fact]
    public void TheShellTool_DoesNotSeeTheVariablesTheSourcesRead_UnlessPassedThrough()
    {
        var config = Load("openai:\n  model: m\n  apiKeySource: env:MY_OPENAI_KEY\nproviders:\n  - id: a\n    wire: Anthropic\n    baseUrl: https://a.example.com\n    model: m\n    apiKeySource: env:MY_GATEWAY_KEY");

        var options = config.ShellForTools().ToToolOptions();

        options.RemoveEnvironmentVariables.Should().Contain(["MY_OPENAI_KEY", "MY_GATEWAY_KEY", "OPENAI_API_KEY"]);
        config.Shell.Environment.Passthrough.Add("MY_GATEWAY_KEY");
        config.ShellForTools().ToToolOptions().RemoveEnvironmentVariables.Should().NotContain("MY_GATEWAY_KEY");
        config.Shell.Environment.Remove.Should().BeEmpty("the loaded settings are not rewritten");
    }

    // A declaration cannot carry a source: handing one out without it would send requests with no key.
    [Fact]
    public async Task AnEntryWithASource_IsBuiltThroughTheEntry_NotThroughABareDeclaration()
    {
        var token = Token("key-1");
        var entry = Load($"providers:\n  - id: gateway\n    wire: Anthropic\n    baseUrl: {_origin}\n    model: m\n    apiKeySource: '{Source(token)}'").Providers[0];

        entry.Invoking(e => e.ToDeclaration()).Should().Throw<InvalidOperationException>().WithMessage("*apiKeySource*CreateProvider*");
        await using var provider = entry.CreateProvider();
        var chat = await provider.GetChatClientAsync(cancellationToken: Ct);
        (await SentAsync(() => chat.GetResponseAsync("hi", cancellationToken: Ct))).Should().Be("Bearer key-1");
    }

    private static (string? ApiKey, bool Configured) Block(IronHiveConfig config, string section) => section switch
    {
        "openai" => (config.OpenAI.ApiKey, config.OpenAI.IsConfigured),
        "anthropic" => (config.Anthropic.ApiKey, config.Anthropic.IsConfigured),
        "googleai" => (config.GoogleAI.ApiKey, config.GoogleAI.IsConfigured),
        "xai" => (config.Xai.ApiKey, config.Xai.IsConfigured),
        "openaiCompatible" => (config.OpenAICompatible.ApiKey, config.OpenAICompatible.IsConfigured),
        _ => (config.GpuStack.ApiKey, config.GpuStack.IsConfigured),
    };

    private IronHiveConfig Load(string yaml)
    {
        var global = Path.Combine(_dir, "config.yaml");
        File.WriteAllText(global, yaml);
        ConfigurationManager.FindUnknownKeys(yaml).Should().BeEmpty();
        return new ConfigurationManager(_dir, global, readProjectFiles: false).Load();
    }

    private string Token(string content)
    {
        var path = Path.Combine(_dir, "token");
        File.WriteAllText(path, content + "\n");
        return path;
    }

    private static string Source(string path) => "file:" + path.Replace("'", "''", StringComparison.Ordinal);

    private int Count
    {
        get
        {
            lock (_authorizations)
            {
                return _authorizations.Count;
            }
        }
    }

    private async Task<string?> SentAsync(Func<Task> send)
    {
        var before = Count;
        try { await send(); }
        catch { /* the stub answers 400; only the request matters here */ }

        for (var i = 0; i < 100; i++)
        {
            lock (_authorizations)
            {
                if (_authorizations.Count > before)
                {
                    return _authorizations[before];
                }
            }
            await Task.Delay(20, Ct);
        }

        throw new InvalidOperationException("no request was made");
    }

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch { return; }

            lock (_authorizations)
            {
                _authorizations.Add(context.Request.Headers["Authorization"]);
            }

            context.Response.StatusCode = 400;
            context.Response.ContentType = "application/json";
            await context.Response.OutputStream.WriteAsync("{\"error\":{\"message\":\"stub\",\"type\":\"invalid_request_error\"}}"u8.ToArray());
            context.Response.Close();
        }
    }
}

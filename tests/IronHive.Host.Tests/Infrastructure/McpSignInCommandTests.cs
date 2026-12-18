using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using AwesomeAssertions;
using IronHive.Agent.Mcp;
using IronHive.Cli.Commands;
using IronHive.Cli.Infrastructure;
using IronHive.Cli.Services;
using IronHive.Host.Config;
using Microsoft.Extensions.DependencyInjection;

namespace IronHive.Host.Tests.Infrastructure;

/// <summary>
/// <c>ironhive mcp login</c> against an authorization server and a protected MCP endpoint in this process: the person
/// signs in once with the command, and the engine's own manager (which never asks) then connects with what it left
/// under the host's home.
/// </summary>
[Collection("ProcessWorkingDirectoryScope")]
public sealed class McpSignInCommandTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _home = Directory.CreateTempSubdirectory("mcp-home").FullName;
    private readonly string? _homeBefore = Environment.GetEnvironmentVariable(IronHiveHome.EnvironmentVariable);
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private readonly string _base;
    private readonly int _callbackPort;

    private readonly ConcurrentDictionary<string, string> _codes = new();
    private readonly ConcurrentDictionary<string, byte> _accessTokens = new();
    private readonly ConcurrentDictionary<string, byte> _refreshTokens = new();
    private readonly ConcurrentBag<string> _redirectUris = [];
    private readonly ConcurrentBag<string> _clientIds = [];
    private int _registrations;
    private int _authorizations;
    private int _refreshes;
    private volatile string? _denyWith;

    private readonly StringWriter _out = new();
    private readonly StringWriter _error = new();

    public McpSignInCommandTests()
    {
        Environment.SetEnvironmentVariable(IronHiveHome.EnvironmentVariable, _home);
        _base = $"http://localhost:{FreePort()}";
        _callbackPort = FreeCallbackPort();
        _listener.Prefixes.Add(_base + "/");
        _listener.Start();
        _loop = Task.Run(ServeAsync);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(IronHiveHome.EnvironmentVariable, _homeBefore);
        _stop.Cancel();
        _listener.Close();
        try
        {
            _loop.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // the listener was closed under the loop
        }

        _stop.Dispose();
        _out.Dispose();
        _error.Dispose();
        Directory.Delete(_home, recursive: true);
    }

    private string Url => _base + "/mcp";

    private McpPluginsConfig Plugins() => McpPluginsConfigLoader.Parse($$"""
        { "mcpServers": {
            "hub": { "url": "{{Url}}", "oauth": { "callbackPort": {{_callbackPort}} } },
            "local": { "command": "npx" } } }
        """);

    private BrowserSignInPrompt Person() => new(_error, openBrowser: true, open: page =>
    {
        _ = Task.Run(async () =>
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var http = new HttpClient(handler);
            using var shown = await http.GetAsync(page);
            if (shown.Headers.Location is { } back)
            {
                using var done = await http.GetAsync(back);
            }
        });
        return true;
    });

    [Fact]
    public async Task LoginOnce_ThenTheEnginesManagerConnectsWithoutAsking_AndLogoutEndsIt()
    {
        var tokens = McpSignInActions.TokenDirectory();
        tokens.Should().Be(Path.Combine(_home, "mcp-auth"));

        // Before anyone signed in: the engine's manager fails that plugin and says what to run.
        await using (var before = EngineManager())
        {
            var act = () => before.ConnectAsync("hub", Plugins().Plugins["hub"], Ct);
            (await act.Should().ThrowAsync<McpSignInRequiredException>()).WithMessage("*ironhive mcp login*");
        }

        _authorizations.Should().Be(0);

        (await McpSignInActions.LoginAsync(Plugins(), "hub", tokens, Person(), _out, _error, Ct)).Should().Be(0);
        _out.ToString().Should().Contain("Signed in to 'hub' (1 tools).");
        _error.ToString().Should().Contain("/authorize?");
        _authorizations.Should().Be(1);

        await using (var after = EngineManager())
        {
            await after.ConnectAsync("hub", Plugins().Plugins["hub"], Ct);
            (await after.GetToolsAsync("hub", Ct)).Should().ContainSingle();
        }

        _authorizations.Should().Be(1, "the engine used what the command left under the home");

        var listed = new StringWriter();
        McpSignInActions.List(Plugins(), tokens, listed).Should().Be(0);
        listed.ToString().Should().Contain($"hub  {Url}  signed in").And.NotContain("local  ", "a stdio server is not something one signs in to");

        McpSignInActions.Logout(Plugins(), "hub", tokens, _out, _error).Should().Be(0);
        _out.ToString().Should().Contain("Signed out of 'hub'.");
        Directory.GetFiles(tokens).Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, "name the server")]
    [InlineData("nope", "no MCP server named 'nope'")]
    [InlineData("local", "'local' is not an HTTP server")]
    public async Task LoginOfSomethingThatCannotBeSignedInTo_SaysWhy(string? server, string because)
    {
        (await McpSignInActions.LoginAsync(Plugins(), server, McpSignInActions.TokenDirectory(), Person(), _out, _error, Ct)).Should().Be(1);

        _error.ToString().Should().Contain(because);
        _authorizations.Should().Be(0);
    }

    [Fact]
    public async Task ARefusedSignIn_EndsTheCommandWithTheReason()
    {
        _denyWith = "access_denied";

        (await McpSignInActions.LoginAsync(Plugins(), "hub", McpSignInActions.TokenDirectory(), Person(), _out, _error, Ct)).Should().Be(1);

        _error.ToString().Should().Contain("'hub' is not signed in").And.Contain("access_denied");
    }

    [Fact]
    public async Task NoBrowser_PrintsTheAddress_AndOpensNothing()
    {
        var opened = 0;
        var prompt = new BrowserSignInPrompt(_error, openBrowser: false, open: _ => { opened++; return true; });

        await prompt.ShowAsync(new McpSignInRequest("hub", new Uri("https://hub.example/authorize?x=1")), Ct);

        opened.Should().Be(0);
        _error.ToString().Should().Contain("Open this address to sign in to 'hub':").And.Contain("https://hub.example/authorize?x=1");
    }

    [Theory]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("ms-settings:privacy")]
    public async Task AnAddressThatIsNotAWebPage_IsNotHandedToTheShell(string address)
    {
        var opened = 0;
        var prompt = new BrowserSignInPrompt(_error, openBrowser: true, open: _ => { opened++; return true; });

        var act = () => prompt.ShowAsync(new McpSignInRequest("hub", new Uri(address)), Ct);

        await act.Should().ThrowAsync<InvalidOperationException>();
        opened.Should().Be(0);
    }

    [Fact]
    public void TheList_ShowsNoCredentialAUrlCarries()
    {
        var plugins = McpPluginsConfigLoader.Parse("""
            { "mcpServers": { "hub": { "url": "https://someone:s3cret@hub.example:8443/mcp?token=abc#frag" } } }
            """);
        var listed = new StringWriter();

        McpSignInActions.List(plugins, McpSignInActions.TokenDirectory(), listed).Should().Be(0);

        listed.ToString().Should().Contain("hub  https://hub.example:8443/mcp  not signed in")
            .And.NotContain("s3cret").And.NotContain("someone").And.NotContain("abc");
    }

    [Fact]
    public void TheCommandReadsThePluginsTheRunWouldRead()
    {
        McpSignInActions.ReadPlugins(WorkspaceConfigPolicy.SkipWorkingFolder).Should().BeNull();

        var file = Path.Combine(_home, "host-plugins.json");
        File.WriteAllText(file, $$"""{ "mcpServers": { "only": { "url": "{{Url}}" } } }""");
        McpSignInActions.ReadPlugins(WorkspaceConfigPolicy.SkipWorkingFolder.WithPluginsFile(file))!.Plugins.Should().ContainKey("only");

        var act = () => McpSignInActions.ReadPlugins(WorkspaceConfigPolicy.ReadWorkingFolder.WithPluginsFile("relative.json"));
        act.Should().Throw<InvalidOperationException>().WithMessage("*absolute*");
    }

    // The manager the container gives the engine, with the options the CLI registers.
    private static McpPluginManager EngineManager()
    {
        var services = new ServiceCollection();
        services.AddIronHiveServices(WorkspaceConfigPolicy.SkipWorkingFolder);
        var provider = services.BuildServiceProvider();
        var manager = (McpPluginManager)provider.GetRequiredService<IMcpPluginManager>();
        manager.SignIn.Should().NotBeNull();
        manager.SignIn!.Prompt.Should().BeNull("a run never opens a sign-in page itself");
        return manager;
    }

    // Below the ranges systems hand to outgoing connections (Linux from 32768, Windows from 49152): a port up there comes back
    // as the source port of one of this test's own requests, and the listener then finds it taken.
    private static int FreeCallbackPort()
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var port = Random.Shared.Next(20000, 32000);
            var v4 = new System.Net.Sockets.TcpListener(IPAddress.Loopback, port);
            var v6 = new System.Net.Sockets.TcpListener(IPAddress.IPv6Loopback, port);
            try
            {
                v4.Start();
                try
                {
                    v6.Start();
                }
                catch (System.Net.Sockets.SocketException ex) when (ex.SocketErrorCode
                    is System.Net.Sockets.SocketError.AddressFamilyNotSupported or System.Net.Sockets.SocketError.AddressNotAvailable)
                {
                    // No IPv6 loopback on this machine: the listener under test does without it too.
                }

                return port;
            }
            catch (System.Net.Sockets.SocketException)
            {
                // Taken; try another.
            }
            finally
            {
                v4.Stop();
                v6.Stop();
            }
        }

        throw new InvalidOperationException("No free loopback port for the sign-in callback.");
    }

    private static int FreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    // ── The servers ──

    private async Task ServeAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception) when (_stop.IsCancellationRequested || !_listener.IsListening)
            {
                return;
            }

            _ = Task.Run(() => HandleAsync(context));
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        var request = context.Request;
        var response = context.Response;
        try
        {
            var path = request.Url!.AbsolutePath;
            if (path.StartsWith("/.well-known/oauth-protected-resource", StringComparison.Ordinal))
            {
                await JsonAsync(response, $$"""{"resource":"{{Url}}","authorization_servers":["{{_base}}"],"scopes_supported":["mcp"]}""");
            }
            else if (path.StartsWith("/.well-known/oauth-authorization-server", StringComparison.Ordinal)
                || path.StartsWith("/.well-known/openid-configuration", StringComparison.Ordinal))
            {
                await JsonAsync(response, $$"""
                    {"issuer":"{{_base}}","authorization_endpoint":"{{_base}}/authorize","token_endpoint":"{{_base}}/token",
                     "registration_endpoint":"{{_base}}/register","response_types_supported":["code"],
                     "grant_types_supported":["authorization_code","refresh_token"],"code_challenge_methods_supported":["S256"],
                     "token_endpoint_auth_methods_supported":["none"],"scopes_supported":["mcp"]}
                    """);
            }
            else if (path == "/register" && request.HttpMethod == "POST")
            {
                Interlocked.Increment(ref _registrations);
                using var body = JsonDocument.Parse(await ReadAsync(request));
                var redirects = body.RootElement.GetProperty("redirect_uris").GetRawText();
                response.StatusCode = 201;
                await JsonAsync(response, $$"""{"client_id":"registered-client","redirect_uris":{{redirects}},"token_endpoint_auth_method":"none"}""");
            }
            else if (path == "/authorize")
            {
                var query = HttpUtility.ParseQueryString(request.Url.Query);
                Interlocked.Increment(ref _authorizations);
                _redirectUris.Add(query["redirect_uri"]!);
                _clientIds.Add(query["client_id"]!);
                var state = Uri.EscapeDataString(query["state"] ?? string.Empty);
                string back;
                if (_denyWith is { } error)
                {
                    back = $"{query["redirect_uri"]}?error={error}&error_description=free+text+from+outside&state={state}";
                }
                else
                {
                    var code = Guid.NewGuid().ToString("N");
                    _codes[code] = query["code_challenge"]!;
                    back = $"{query["redirect_uri"]}?code={code}&state={state}";
                }

                response.StatusCode = 302;
                response.RedirectLocation = back;
            }
            else if (path == "/token" && request.HttpMethod == "POST")
            {
                var form = HttpUtility.ParseQueryString(await ReadAsync(request));
                if (form["grant_type"] == "authorization_code")
                {
                    var verifier = form["code_verifier"] ?? string.Empty;
                    var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
                        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
                    if (!_codes.TryRemove(form["code"] ?? string.Empty, out var expected) || expected != challenge)
                    {
                        response.StatusCode = 400;
                        await JsonAsync(response, """{"error":"invalid_grant"}""");
                        return;
                    }
                }
                else if (form["grant_type"] == "refresh_token")
                {
                    if (!_refreshTokens.TryRemove(form["refresh_token"] ?? string.Empty, out _))
                    {
                        response.StatusCode = 400;
                        await JsonAsync(response, """{"error":"invalid_grant"}""");
                        return;
                    }

                    Interlocked.Increment(ref _refreshes);
                }
                else
                {
                    response.StatusCode = 400;
                    await JsonAsync(response, """{"error":"unsupported_grant_type"}""");
                    return;
                }

                var access = "at-" + Guid.NewGuid().ToString("N");
                var refresh = "rt-" + Guid.NewGuid().ToString("N");
                _accessTokens[access] = 0;
                _refreshTokens[refresh] = 0;
                await JsonAsync(response, $$"""{"access_token":"{{access}}","token_type":"Bearer","expires_in":3600,"refresh_token":"{{refresh}}","scope":"mcp"}""");
            }
            else if (path == "/mcp")
            {
                await McpAsync(request, response);
            }
            else
            {
                response.StatusCode = 404;
            }
        }
        finally
        {
            response.Close();
        }
    }

    private async Task McpAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var authorization = request.Headers["Authorization"];
        if (authorization is null || !authorization.StartsWith("Bearer ", StringComparison.Ordinal)
            || !_accessTokens.ContainsKey(authorization["Bearer ".Length..]))
        {
            response.StatusCode = 401;
            response.AddHeader("WWW-Authenticate", $"Bearer resource_metadata=\"{_base}/.well-known/oauth-protected-resource/mcp\"");
            return;
        }

        if (request.HttpMethod != "POST")
        {
            response.StatusCode = 405; // no standalone event stream
            return;
        }

        using var body = JsonDocument.Parse(await ReadAsync(request));
        var root = body.RootElement;
        if (!root.TryGetProperty("id", out var id))
        {
            response.StatusCode = 202; // a notification
            return;
        }

        var result = root.GetProperty("method").GetString() switch
        {
            "server/discover" => "{\"supportedVersions\":[\"2026-07-28\"],\"capabilities\":{\"tools\":{}},\"serverInfo\":{\"name\":\"fake\",\"version\":\"1.0\"}}",
            "tools/list" => """{"tools":[{"name":"ping","description":"p","inputSchema":{"type":"object"}}]}""",
            "tools/call" => """{"content":[{"type":"text","text":"pong"}]}""",
            _ => "{}",
        };
        await JsonAsync(response, $$"""{"jsonrpc":"2.0","id":{{id.GetRawText()}},"result":{{result}}}""");
    }

    private static async Task<string> ReadAsync(HttpListenerRequest request)
    {
        using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    private static async Task JsonAsync(HttpListenerResponse response, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        response.ContentType = "application/json";
        await response.OutputStream.WriteAsync(bytes);
    }
}

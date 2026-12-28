using System.Net;
using System.Net.Sockets;
using System.Text;
using AwesomeAssertions;
using IronHive.Host.Tools;
using WebLookup;

namespace IronHive.Host.Tests.Tools;

/// <summary>
/// The model names the site to explore. An address that is not a public internet address is refused before anything is
/// sent, and the model reads that reason instead of «robots.txt allows nothing».
/// </summary>
public sealed class PublicSiteExplorerTests
{
    [Fact]
    public async Task ASiteOnAPrivateAddress_IsNotRequested_AndTheModelReadsWhy()
    {
        using var site = new LoopbackSite();
        using var explorer = WebSearchTool.CreatePublicSiteExplorer();
        var tool = new WebSearchTool(new WebSearchClient(), explorer);

        var act = () => tool.ExploreSite(site.Address, cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*not a public internet address*webSearch.publicAddressesOnly*");
        site.Pending.Should().BeFalse("the service on that address must not see a connection");
    }

    [Fact]
    public async Task OneRefusal_IsNotCarriedIntoTheNextExploration()
    {
        using var site = new LoopbackSite();
        using var explorer = WebSearchTool.CreatePublicSiteExplorer();
        var refusing = new WebSearchTool(new WebSearchClient(), explorer);
        using var client = new HttpClient(new Answering("User-agent: *\nDisallow: /x"));
        using var other = new SiteExplorer(client);
        var answering = new WebSearchTool(new WebSearchClient(), other);
        var ct = TestContext.Current.CancellationToken;

        await FluentActions.Awaiting(() => refusing.ExploreSite(site.Address, cancellationToken: ct)).Should().ThrowAsync<InvalidOperationException>();

        (await answering.ExploreSite("https://example.com", cancellationToken: ct)).Should().Contain("Rules: 1");
    }

    [Fact]
    public async Task WithAnExplorerOfYourOwn_AnyAddressIsRead()
    {
        using var site = new LoopbackSite();
        using var explorer = new SiteExplorer();
        var tool = new WebSearchTool(new WebSearchClient(), explorer);
        var ct = TestContext.Current.CancellationToken;

        var serving = site.ServeOnceAsync("User-agent: *\nDisallow: /private", ct);
        var result = await tool.ExploreSite(site.Address, cancellationToken: ct);
        await serving;

        result.Should().Contain("Rules: 1");
    }

    private sealed class Answering(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }

    private sealed class LoopbackSite : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public LoopbackSite() => _listener.Start();

        public string Address => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/";

        public bool Pending => _listener.Pending();

        public async Task ServeOnceAsync(string body, CancellationToken cancellationToken)
        {
            using var client = await _listener.AcceptTcpClientAsync(cancellationToken);
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            while (await reader.ReadLineAsync(cancellationToken) is { Length: > 0 })
            {
            }

            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"), cancellationToken);
        }

        public void Dispose() => _listener.Dispose();
    }
}

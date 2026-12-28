using System.Net;
using System.Net.Sockets;
using AwesomeAssertions;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Config;
using IronHive.Host.Tests.Config;
using IronHive.Host.Tools;
using Microsoft.Extensions.DependencyInjection;

namespace IronHive.Host.Tests.Infrastructure;

/// <summary><c>webSearch.publicAddressesOnly</c> reaches the tool the container gives a session, and is on when nothing is said.</summary>
[Collection(nameof(ProcessWorkingDirectoryScope))]
public sealed class PublicAddressesOnlyWiringTests : IDisposable
{
    private readonly string _home = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "public-" + Guid.NewGuid().ToString("N"))).FullName;

    [Theory]
    [InlineData("webSearch: { defaultMaxResults: 7 }\n", false)]
    [InlineData("webSearch: { publicAddressesOnly: false }\n", true)]
    public async Task TheSetting_DecidesWhetherAPrivateSiteIsAsked(string yaml, bool asked)
    {
        await File.WriteAllTextAsync(Path.Combine(_home, "config.yaml"), yaml, TestContext.Current.CancellationToken);
        using var env = new ScopedEnv((IronHiveHome.EnvironmentVariable, _home));
        var services = new ServiceCollection();
        services.AddIronHiveServices(WorkspaceConfigPolicy.SkipWorkingFolder);
        await using var provider = services.BuildServiceProvider();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var exploring = provider.GetRequiredService<WebSearchTool>()
            .ExploreSite($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/", cancellationToken: limit.Token);

        if (asked)
        {
            using var connection = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
            await limit.CancelAsync();
            await FluentActions.Awaiting(() => exploring).Should().ThrowAsync<OperationCanceledException>();
        }
        else
        {
            await FluentActions.Awaiting(() => exploring).Should().ThrowAsync<InvalidOperationException>();
            listener.Pending().Should().BeFalse();
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_home, recursive: true); } catch (IOException) { }
    }
}

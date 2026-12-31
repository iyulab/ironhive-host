using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using WebFlux.Services;
using WebLookup;

namespace IronHive.Host.Tools;

/// <summary>
/// Web search and site exploration tools for the CLI agent.
/// Uses WebLookup library (DuckDuckGo by default, Tavily/SearchApi optional).
/// </summary>
public sealed class WebSearchTool
{
    private readonly WebSearchClient _searchClient;
    private readonly SiteExplorer _siteExplorer;
    private readonly int _defaultMaxResults;
    private readonly int _maxSitemapEntries;

    public WebSearchTool(
        WebSearchClient searchClient,
        SiteExplorer siteExplorer,
        int defaultMaxResults = 10,
        int maxSitemapEntries = 50)
    {
        _searchClient = searchClient ?? throw new ArgumentNullException(nameof(searchClient));
        _siteExplorer = siteExplorer ?? throw new ArgumentNullException(nameof(siteExplorer));
        _defaultMaxResults = defaultMaxResults;
        _maxSitemapEntries = maxSitemapEntries;
    }

    /// <summary>
    /// Creates a site explorer that opens public internet addresses only: the model names the site to explore, so a
    /// loopback, private or link-local (cloud metadata) address is refused when the connection is made, also when a name
    /// resolves to one or a site redirects to one. <see cref="ExploreSite"/> tells the model why. No proxy is used.
    /// </summary>
    public static SiteExplorer CreatePublicSiteExplorer()
    {
        var sockets = new SocketsHttpHandler();
        PublicAddresses.Require(sockets);

        // The explorer does not own the client; both live as long as the tool, which is as long as the process.
        var client = new HttpClient(new RefusalHandler(sockets));
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ironhive");
        return new SiteExplorer(client);
    }

    /// <summary>
    /// Searches the web for information and returns relevant URLs and descriptions.
    /// </summary>
    [Description("Search the web for information and return relevant URLs with titles and descriptions. Use this to find up-to-date information or research specific topics.")]
    public async Task<string> WebSearch(
        [Description("Search query")] string query,
        [Description("Maximum number of results (default: 10)")] int? maxResults = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new ArgumentException("Search query is required.", nameof(query));
        }

        try
        {
            var max = maxResults ?? _defaultMaxResults;
            var results = await _searchClient.SearchAsync(query, new WebSearchOptions
            {
                MaxResultsPerProvider = max
            }, cancellationToken);

            if (results.Count == 0)
            {
                return $"No results found for: {query}";
            }

            var sb = new StringBuilder();
            sb.AppendLine(CultureInfo.InvariantCulture, $"Found {results.Count} results for \"{query}\":");
            sb.AppendLine();

            foreach (var result in results)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  [{result.Title}]");
                sb.AppendLine(CultureInfo.InvariantCulture, $"  URL: {result.Url}");
                if (!string.IsNullOrWhiteSpace(result.Description))
                {
                    sb.AppendLine(CultureInfo.InvariantCulture, $"  {result.Description}");
                }
                sb.AppendLine();
            }

            return sb.ToString();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Web search failed: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Explores a website's structure by analyzing its robots.txt and sitemap.
    /// </summary>
    [Description("Explore a website's structure by analyzing its robots.txt and sitemap. Returns URL list and site structure. Use this to systematically discover content on a specific site.")]
    public async Task<string> ExploreSite(
        [Description("Base URL of the site (e.g., https://example.com)")] string baseUrl,
        [Description("Whether to include sitemap URLs (default: true)")] bool includeSitemap = true,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new ArgumentException("Base URL is required.", nameof(baseUrl));
        }

        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"Invalid URL: {baseUrl}", nameof(baseUrl));
        }

        try
        {
            var refused = RefusalHandler.Listen();
            var robots = await _siteExplorer.GetRobotsAsync(uri, cancellationToken);
            if (!refused.IsEmpty)
            {
                // Without this the site would read as one whose robots.txt disallows everything.
                throw new InvalidOperationException(
                    "its address is not a public internet address, and only those are opened (webSearch.publicAddressesOnly).");
            }

            var sb = new StringBuilder();
            sb.AppendLine(CultureInfo.InvariantCulture, $"Site exploration: {baseUrl}");
            sb.AppendLine();
            if (robots.Source == RobotsSource.Unreachable)
            {
                // Such an answer carries one rule that disallows everything; it is not what the site wrote.
                var reason = robots.StatusCode is { } status
                    ? $"the server answered {(int)status}"
                    : robots.Failure?.Message ?? "no answer";
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"robots.txt could not be read ({reason}). The site's rules and sitemaps are unknown; do not take this as the site disallowing access.");
                return sb.ToString();
            }

            sb.AppendLine(CultureInfo.InvariantCulture, $"Sitemaps found: {robots.Sitemaps.Count}");

            foreach (var sitemapUrl in robots.Sitemaps)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  - {sitemapUrl}");
            }

            sb.AppendLine(CultureInfo.InvariantCulture, $"Crawl delay: {robots.CrawlDelay?.TotalSeconds ?? 0}s");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Rules: {robots.Rules.Count}");
            sb.AppendLine();

            if (includeSitemap && robots.Sitemaps.Count > 0)
            {
                sb.AppendLine("Sitemap entries:");

                var totalEntries = 0;
                foreach (var sitemapUrl in robots.Sitemaps)
                {
                    if (!Uri.TryCreate(sitemapUrl, UriKind.Absolute, out var sitemapUri))
                    {
                        continue;
                    }

                    await foreach (var entry in _siteExplorer.StreamSitemapAsync(sitemapUri, cancellationToken))
                    {
                        sb.AppendLine(CultureInfo.InvariantCulture, $"  {entry.Url}");
                        if (entry.LastModified.HasValue)
                        {
                            sb.AppendLine(CultureInfo.InvariantCulture, $"    Last modified: {entry.LastModified.Value:yyyy-MM-dd}");
                        }

                        if (++totalEntries >= _maxSitemapEntries)
                        {
                            break;
                        }
                    }

                    if (!refused.IsEmpty)
                    {
                        sb.AppendLine(CultureInfo.InvariantCulture,
                            $"  Not read, not on a public internet address: {string.Join(", ", refused.Distinct())}");
                        refused.Clear();
                    }

                    if (totalEntries >= _maxSitemapEntries)
                    {
                        sb.AppendLine(CultureInfo.InvariantCulture, $"  ... (truncated at {_maxSitemapEntries} entries)");
                        break;
                    }
                }

                sb.AppendLine(CultureInfo.InvariantCulture, $"Total entries shown: {totalEntries}");
            }

            return sb.ToString();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Exploring {baseUrl} failed: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Notes the addresses that were refused for the exploration that asked. <see cref="SiteExplorer"/> answers a failed
    /// request with «nothing allowed» or «no entries», so the reason has to reach the tool beside it.
    /// </summary>
    private sealed class RefusalHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private static readonly AsyncLocal<ConcurrentQueue<Uri?>?> Current = new();

        /// <summary>The refusals of the requests made from here on in this flow.</summary>
        public static ConcurrentQueue<Uri?> Listen() => Current.Value = new ConcurrentQueue<Uri?>();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var asked = request.RequestUri;
            try
            {
                return await base.SendAsync(request, cancellationToken);
            }
            catch (HttpRequestException ex) when (PublicAddresses.IsRefusal(ex))
            {
                Current.Value?.Enqueue(asked);
                throw;
            }
        }
    }
}

using System.Text.Json.Nodes;
using AwesomeAssertions;
using IronHive.Cli.Plugins;

namespace IronHive.Host.Tests.Plugins;

public sealed class PluginSourceTests
{
    [Theory]
    [InlineData("owner/repo", "https://github.com/owner/repo.git")]
    [InlineData("https://git.example.com/a/b.git", "https://git.example.com/a/b.git")]
    [InlineData("ssh://git@example.com/a/b.git", "ssh://git@example.com/a/b.git")]
    [InlineData("git@example.com:a/b.git", "git@example.com:a/b.git")]
    public void ASource_IsReadAsAPersonWritesIt(string text, string location) =>
        PluginSource.Parse(text).Location.Should().Be(location);

    [Theory]
    [InlineData("")]
    [InlineData("--upload-pack=x")]
    [InlineData("ext::sh -c x")]
    [InlineData("a/b/c")]
    [InlineData("name")]
    public void AnythingElse_IsRefused(string text) =>
        FluentActions.Invoking(() => PluginSource.Parse(text)).Should().Throw<PluginException>().WithMessage("*is not a source*");

    [Fact]
    public void ARefThatIsAnOption_IsRefused() =>
        FluentActions.Invoking(() => PluginSource.Parse("owner/repo", "--upload-pack=x")).Should().Throw<PluginException>();

    [Fact]
    public void AnAddress_IsShownWithoutItsPassword() =>
        PluginSource.Parse("https://me:secret@example.com/a.git", "v1").ToString().Should().Be("https://example.com/a.git at v1");

    [Theory]
    [InlineData("""{ "source": "github", "repo": "o/r", "ref": "main" }""", "https://github.com/o/r.git", "main", null)]
    [InlineData("""{ "source": "git-subdir", "url": "o/r", "path": "a/b", "ref": "main", "sha": "abc" }""", "https://github.com/o/r.git", "abc", "a/b")]
    [InlineData("""{ "source": "url", "url": "https://example.com/r.git" }""", "https://example.com/r.git", null, null)]
    public void AnEntryOfAMarketplace_NamesItsSource(string entry, string location, string? reference, string? path) =>
        PluginSource.OfEntry(JsonNode.Parse(entry)).Should().Be((new PluginSource(location, reference, path), (string?)null));

    [Fact]
    public void AKindThatIsNotFetched_IsNamed() =>
        FluentActions.Invoking(() => PluginSource.OfEntry(JsonNode.Parse("""{ "source": "npm", "package": "x" }"""))).Should().Throw<PluginException>().WithMessage("*npm*");
}

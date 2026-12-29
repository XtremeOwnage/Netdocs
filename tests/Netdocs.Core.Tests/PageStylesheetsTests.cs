using Microsoft.Extensions.Logging.Abstractions;
using Netdocs.Abstractions;
using Netdocs.Core.Content;
using Netdocs.Core.Plugins;
using Xunit;

namespace Netdocs.Core.Tests;

/// <summary>Per-page stylesheets: a <c>page.css</c> next to <c>page.md</c>, and front matter <c>extra_css</c>.</summary>
public class PageStylesheetsTests : IDisposable
{
    private readonly string _root;
    private readonly string _docs;

    public PageStylesheetsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ndpagecss-" + Guid.NewGuid().ToString("N"));
        _docs = Path.Combine(_root, "docs");
        Directory.CreateDirectory(Path.Combine(_docs, "guide"));
        Directory.CreateDirectory(Path.Combine(_docs, "assets", "css"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private static Page PageAt(string rel, object? extraCss = null, string? source = null)
    {
        var fm = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (extraCss is not null) fm["extra_css"] = extraCss;
        return new Page { SourcePath = source ?? rel, RelativePath = rel, FrontMatter = fm };
    }

    [Theory]
    [InlineData("guide/setup.md", "guide/setup.css")]
    [InlineData("index.markdown", "index.css")]
    [InlineData("a/b.txt", null)]
    public void SiblingPathSwapsTheExtension(string md, string? css) =>
        Assert.Equal(css, PageStylesheets.SiblingPath(md));

    [Theory]
    [InlineData("assets/css/landing.css", "assets/css/landing.css")]
    [InlineData("/assets/css/landing.css", "assets/css/landing.css")]
    [InlineData("./local.css", "guide/local.css")]
    [InlineData("../shared.css", "shared.css")]
    [InlineData("../../outside.css", null)]
    [InlineData("https://cdn.example.com/x.css", "https://cdn.example.com/x.css")]
    [InlineData("//cdn.example.com/x.css", "//cdn.example.com/x.css")]
    public void FrontMatterEntriesResolve(string entry, string? expected) =>
        Assert.Equal(expected, PageStylesheets.Resolve(PageAt("guide/setup.md"), entry));

    [Fact]
    public void ScalarAndListValuesAreAccepted()
    {
        Assert.Equal(["a.css"], PageStylesheets.For(PageAt("x.md", "a.css")));
        Assert.Equal(["a.css", "b.css"], PageStylesheets.For(PageAt("x.md", new List<object?> { "a.css", " b.css ", "", "a.css" })));
    }

    [Fact]
    public void SiblingIsAddedOnlyWhenItExists()
    {
        var md = Path.Combine(_docs, "guide", "setup.md");
        File.WriteAllText(md, "# Setup\n");
        Assert.Empty(PageStylesheets.For(PageAt("guide/setup.md", source: md)));

        File.WriteAllText(Path.Combine(_docs, "guide", "setup.css"), "h1{color:red}");
        Assert.Equal(["guide/setup.css"], PageStylesheets.For(PageAt("guide/setup.md", source: md)));
    }

    [Fact]
    public void GeneratedPagesHaveNoSibling()
    {
        File.WriteAllText(Path.Combine(_docs, "tags.css"), "");
        var page = new Page { SourcePath = Path.Combine(_docs, "tags.md"), RelativePath = "tags.md", IsGenerated = true };
        Assert.Null(PageStylesheets.SiblingHref(page));
    }

    [Fact]
    public void MissingListsLocalEntriesWithoutAFile()
    {
        File.WriteAllText(Path.Combine(_docs, "assets", "css", "landing.css"), "");
        var config = new SiteConfig { ProjectRoot = _root, DocsDir = "docs" };
        var page = PageAt("x.md", new List<object?> { "assets/css/landing.css", "nope.css", "https://cdn.example.com/x.css", "../../up.css" });
        Assert.Equal(["nope.css", "../../up.css"], PageStylesheets.Missing(config, page));
    }

    [Fact]
    public async Task BuildLinksPageStylesheetsAfterSiteWideOnes()
    {
        File.WriteAllText(Path.Combine(_docs, "index.md"), "# Home\n");
        File.WriteAllText(Path.Combine(_docs, "guide", "setup.md"), "---\nextra_css:\n  - assets/css/landing.css\n---\n# Setup\n");
        File.WriteAllText(Path.Combine(_docs, "guide", "setup.css"), "h1 { color: red; }");
        File.WriteAllText(Path.Combine(_docs, "assets", "css", "landing.css"), ".hero { margin: 0; }");
        File.WriteAllText(Path.Combine(_docs, "assets", "css", "site.css"), "body { margin: 0; }");

        var config = new SiteConfig
        {
            ProjectRoot = _root,
            DocsDir = "docs",
            SiteDir = "site",
            SiteName = "Page CSS",
            ExtraCss = ["assets/css/site.css"],
        };
        await new BuildEngine(config, new BuildOptions { Clean = true }, new PluginRegistry(), NullLoggerFactory.Instance).BuildAsync();

        var setup = File.ReadAllText(Path.Combine(_root, "site", "guide", "setup", "index.html"));
        var site = setup.IndexOf("../../assets/css/site.css", StringComparison.Ordinal);
        var landing = setup.IndexOf("../../assets/css/landing.css", StringComparison.Ordinal);
        var own = setup.IndexOf("../../guide/setup.css", StringComparison.Ordinal);
        Assert.True(site >= 0 && landing > site && own > landing, setup);
        Assert.True(File.Exists(Path.Combine(_root, "site", "guide", "setup.css")));

        var home = File.ReadAllText(Path.Combine(_root, "site", "index.html"));
        Assert.Contains("assets/css/site.css", home);
        Assert.DoesNotContain("landing.css", home);
        Assert.DoesNotContain("setup.css", home);
    }
    [Theory]
    [InlineData("about.md", "about.css", "about/index.html")]
    [InlineData("guide/setup.md", "guide/setup.css", "guide/setup/index.html")]
    [InlineData("index.md", "index.css", "index.html")]
    [InlineData("guide/index.md", "guide/index.css", "guide/index.html")]
    public async Task PageNamedStylesheetLoadsOnItsPageOnly(string md, string css, string output)
    {
        foreach (var page in new[] { "index.md", "about.md", "guide/index.md", "guide/setup.md" })
            File.WriteAllText(Path.Combine(_docs, page), $"# {page}\n");
        Assert.Equal(css, PageStylesheets.SiblingPath(md));
        File.WriteAllText(Path.Combine(_docs, css), ".page-rule { color: red; }");

        var config = new SiteConfig { ProjectRoot = _root, DocsDir = "docs", SiteDir = "site", SiteName = "Page CSS" };
        await new BuildEngine(config, new BuildOptions { Clean = true }, new PluginRegistry(), NullLoggerFactory.Instance).BuildAsync();

        var siteDir = Path.Combine(_root, "site");
        var htmlPath = Path.Combine(siteDir, output);
        var html = File.ReadAllText(htmlPath);

        // The page has a <link> to the stylesheet, and the href resolves to the copied file.
        var href = System.Text.RegularExpressions.Regex.Matches(html, "<link rel=\"stylesheet\" href=\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value)
            .Single(h => h.Split('?')[0].EndsWith(css, StringComparison.Ordinal));
        var resolved = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(htmlPath)!, href.Split('?')[0]));
        Assert.Equal(Path.GetFullPath(Path.Combine(siteDir, css)), resolved);
        Assert.Contains(".page-rule", File.ReadAllText(resolved));

        // No other page links it.
        foreach (var other in new[] { "index.html", "about/index.html", "guide/index.html", "guide/setup/index.html" }.Where(o => o != output))
            Assert.DoesNotContain(css, File.ReadAllText(Path.Combine(siteDir, other)));
    }
}

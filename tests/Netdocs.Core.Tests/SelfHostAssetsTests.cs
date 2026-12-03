using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Netdocs.Abstractions;
using Netdocs.Core.Optimization;
using Xunit;

namespace Netdocs.Core.Tests;

/// <summary>Covers the offline self-hosting pass: asset extraction, download, and page rewriting.</summary>
public sealed class SelfHostAssetsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "netdocs-offline-" + Guid.NewGuid().ToString("N"));

    public SelfHostAssetsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    private SiteContext NewSite()
    {
        Directory.CreateDirectory(Path.Combine(_root, "site"));
        return new SiteContext
        {
            Config = new SiteConfig { ProjectRoot = _root, SiteDir = "site", DocsDir = "docs" },
            Options = new BuildOptions(),
            LoggerFactory = NullLoggerFactory.Instance,
        };
    }

    private string WritePage(string relDir, string html)
    {
        var dir = Path.Combine(_root, "site", relDir);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "index.html");
        File.WriteAllText(path, html);
        return path;
    }

    [Fact]
    public async Task SelfHostsScriptAndRewritesToRelativePath()
    {
        var site = NewSite();
        var page = WritePage("guide",
            "<html><body><script src=\"https://cdn.example.com/lib.js\"></script></body></html>");

        await SelfHostAssets.RunAsync(site, NullLogger.Instance, Fetch, default);

        var html = File.ReadAllText(page);
        Assert.DoesNotContain("https://cdn.example.com/lib.js", html);
        Assert.Contains("../assets/external/", html);
        Assert.Contains("lib.js", html);
        Assert.True(Directory.EnumerateFiles(Path.Combine(_root, "site", "assets", "external"), "*lib.js").Any());
    }

    [Fact]
    public async Task LeavesAnchorLinksAlone()
    {
        var site = NewSite();
        var page = WritePage("guide",
            "<a href=\"https://github.com/x/y\">repo</a><link rel=\"preconnect\" href=\"https://fonts.gstatic.com\">");

        await SelfHostAssets.RunAsync(site, NullLogger.Instance, Fetch, default);

        var html = File.ReadAllText(page);
        // <a> links and preconnect hints are not assets — must remain untouched.
        Assert.Contains("https://github.com/x/y", html);
        Assert.Contains("https://fonts.gstatic.com", html);
    }

    [Fact]
    public async Task LeavesNavigationalLinkRelsAlone()
    {
        var site = NewSite();
        var page = WritePage("discord",
            "<link rel=\"canonical\" href=\"https://cdn.example.com/lib.js\">"
            + "<link rel=\"alternate\" type=\"application/rss+xml\" href=\"https://cdn.example.com/lib.js\">"
            + "<link rel=\"prefetch\" href=\"https://cdn.example.com/lib.js\">");

        await SelfHostAssets.RunAsync(site, NullLogger.Instance, Fetch, default);

        var html = File.ReadAllText(page);
        // canonical/alternate point at documents and prefetch warms a page, not an asset. None of
        // them may be downloaded or repointed at a local copy.
        Assert.Equal(3, html.Split("https://cdn.example.com/lib.js").Length - 1);
        Assert.DoesNotContain("assets/external", html);
    }

    [Fact]
    public async Task RewritesOnlyTheAssetTagWhenSameUrlIsAlsoLinked()
    {
        var site = NewSite();
        // A redirect page shape: the target URL appears as navigable content in three places, and
        // the very same URL is a real asset elsewhere on the page.
        var page = WritePage("discord",
            "<link rel=\"canonical\" href=\"https://cdn.example.com/lib.js\">"
            + "<meta http-equiv=\"refresh\" content=\"0; url=https://cdn.example.com/lib.js\">"
            + "<script src=\"https://cdn.example.com/lib.js\"></script>"
            + "<body>Redirecting to <a href=\"https://cdn.example.com/lib.js\">https://cdn.example.com/lib.js</a>…</body>");

        await SelfHostAssets.RunAsync(site, NullLogger.Instance, Fetch, default);

        var html = File.ReadAllText(page);
        // The <script src> is now local...
        Assert.Contains("<script src=\"../assets/external/", html);
        // ...while the canonical, the meta refresh, and both halves of the anchor are untouched.
        Assert.Contains("<link rel=\"canonical\" href=\"https://cdn.example.com/lib.js\">", html);
        Assert.Contains("content=\"0; url=https://cdn.example.com/lib.js\"", html);
        Assert.Contains("<a href=\"https://cdn.example.com/lib.js\">https://cdn.example.com/lib.js</a>", html);
    }

    [Fact]
    public async Task RewritesMermaidDynamicImport()
    {
        var site = NewSite();
        var page = WritePage("ref",
            "<script type=\"module\">const m = await import(\"https://cdn.example.com/mermaid.mjs\");</script>");

        await SelfHostAssets.RunAsync(site, NullLogger.Instance, Fetch, default);

        var html = File.ReadAllText(page);
        Assert.DoesNotContain("https://cdn.example.com/mermaid.mjs", html);
        Assert.Contains("assets/external/", html);
    }

    [Fact]
    public async Task DynamicImportOnRootPageIsDotRelative()
    {
        var site = NewSite();
        var page = WritePage("", "<script>import(\"https://cdn.example.com/lib.js\");</script>");

        await SelfHostAssets.RunAsync(site, NullLogger.Instance, Fetch, default);

        Assert.Contains("import(\"./assets/external/", File.ReadAllText(page));
    }

    [Fact]
    public async Task InlinesCssUrlReferences()
    {
        var site = NewSite();
        WritePage("guide",
            "<link rel=\"stylesheet\" href=\"https://fonts.example.com/font.css\">");

        await SelfHostAssets.RunAsync(site, NullLogger.Instance, Fetch, default);

        var cssFile = Directory.EnumerateFiles(Path.Combine(_root, "site", "assets", "external"), "*.css").Single();
        var css = File.ReadAllText(cssFile);
        // The @font-face gstatic URL must have been rewritten to a local filename.
        Assert.DoesNotContain("https://fonts.example.com/font.woff2", css);
        Assert.Contains(".woff2", css);
        Assert.True(Directory.EnumerateFiles(Path.Combine(_root, "site", "assets", "external"), "*.woff2").Any());
    }

    [Fact]
    public async Task SharesDownloadsAcrossPages()
    {
        var site = NewSite();
        var p1 = WritePage("a", "<script src=\"https://cdn.example.com/lib.js\"></script>");
        var p2 = WritePage("b", "<script src=\"https://cdn.example.com/lib.js\"></script>");

        await SelfHostAssets.RunAsync(site, NullLogger.Instance, Fetch, default);

        // One shared asset file, both pages rewritten.
        Assert.Single(Directory.EnumerateFiles(Path.Combine(_root, "site", "assets", "external"), "*lib.js"));
        Assert.DoesNotContain("https://cdn.example.com", File.ReadAllText(p1));
        Assert.DoesNotContain("https://cdn.example.com", File.ReadAllText(p2));
    }

    /// <summary>
    /// The regression behind the broken published docs: a bundled ESM entry is a stub that pulls
    /// its chunks by relative specifier at runtime. Self-hosting only the entry left every one of
    /// those resolving to a file that was never written, so the import rejected and every Mermaid
    /// diagram on the site silently failed.
    /// </summary>
    [Fact]
    public async Task SelfHostsAModulesRelativeImportsRecursively()
    {
        var site = NewSite();
        var page = WritePage("ref",
            "<script type=\"module\">await import(\"https://cdn.example.com/dist/app.mjs\");</script>");

        await SelfHostAssets.RunAsync(site, NullLogger.Instance, Fetch, default);

        var external = Path.Combine(_root, "site", "assets", "external");
        var entry = Directory.EnumerateFiles(external, "app.mjs", SearchOption.AllDirectories).Single();
        var moduleRoot = Path.GetDirectoryName(entry)!;

        // Mirrored layout: every specifier resolves relative to the entry, exactly as on the CDN.
        Assert.True(File.Exists(Path.Combine(moduleRoot, "chunks", "one.mjs")));
        Assert.True(File.Exists(Path.Combine(moduleRoot, "chunks", "two.mjs")));
        Assert.True(File.Exists(Path.Combine(moduleRoot, "chunks", "nested", "deep.mjs")));

        // The module itself is untouched — mirroring is what makes rewriting unnecessary.
        Assert.Contains("./chunks/one.mjs", File.ReadAllText(entry));

        var html = File.ReadAllText(page);
        Assert.DoesNotContain("https://cdn.example.com/dist/app.mjs", html);
        Assert.Contains("app.mjs", html);
    }

    [Fact]
    public async Task ModuleGraphIsTrackedSoItSurvivesPruning()
    {
        var site = NewSite();
        WritePage("ref", "<script type=\"module\">await import(\"https://cdn.example.com/dist/app.mjs\");</script>");

        await SelfHostAssets.RunAsync(site, NullLogger.Instance, Fetch, default);

        var external = Path.Combine(_root, "site", "assets", "external");
        foreach (var file in Directory.EnumerateFiles(external, "*.mjs", SearchOption.AllDirectories))
            Assert.True(site.WrittenOutputs.ContainsKey(Path.GetFullPath(file)), file + " was not tracked");
    }

    [Fact]
    public async Task ModuleCyclesAndEscapingSpecifiersDoNotBreakTheBuild()
    {
        var site = NewSite();
        var page = WritePage("ref", "<script type=\"module\">await import(\"https://cdn.example.com/dist/cyclic.mjs\");</script>");

        await SelfHostAssets.RunAsync(site, NullLogger.Instance, Fetch, default);

        // Self-import must not loop, and `../outside.mjs` has nowhere to live in the mirrored tree,
        // so it is skipped rather than written outside the module root.
        var external = Path.Combine(_root, "site", "assets", "external");
        Assert.Single(Directory.EnumerateFiles(external, "cyclic.mjs", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(external, "outside.mjs", SearchOption.AllDirectories));
        Assert.DoesNotContain("https://cdn.example.com/dist/cyclic.mjs", File.ReadAllText(page));
    }

    [Fact]
    public async Task NonModuleScriptsKeepTheFlatLayout()
    {
        var site = NewSite();
        WritePage("ref", "<script src=\"https://cdn.example.com/lib.js\"></script>");

        await SelfHostAssets.RunAsync(site, NullLogger.Instance, Fetch, default);

        var external = Path.Combine(_root, "site", "assets", "external");
        Assert.Single(Directory.EnumerateFiles(external, "*.js", SearchOption.TopDirectoryOnly));
        Assert.Empty(Directory.EnumerateDirectories(external));
    }

    // Fake network: returns canned bytes/media types for the test URLs.
    private static Task<(byte[] Bytes, string? MediaType)?> Fetch(string url, CancellationToken ct)
    {
        (byte[], string?)? result = url switch
        {
            "https://cdn.example.com/lib.js" => (Encoding.UTF8.GetBytes("console.log(1)"), "application/javascript"),
            "https://cdn.example.com/mermaid.mjs" => (Encoding.UTF8.GetBytes("export default {}"), "text/javascript"),
            // A bundled ESM entry: a stub that pulls sibling chunks by relative specifier, the way
            // mermaid.esm.min.mjs pulls its 52.
            "https://cdn.example.com/dist/app.mjs" => (Encoding.UTF8.GetBytes(
                "import{a}from\"./chunks/one.mjs\";export*from\"./chunks/two.mjs\";export default {}"), "text/javascript"),
            "https://cdn.example.com/dist/chunks/one.mjs" => (Encoding.UTF8.GetBytes(
                "import\"./nested/deep.mjs\";export const a=1"), "text/javascript"),
            "https://cdn.example.com/dist/chunks/two.mjs" => (Encoding.UTF8.GetBytes("export const b=2"), "text/javascript"),
            "https://cdn.example.com/dist/chunks/nested/deep.mjs" => (Encoding.UTF8.GetBytes("export const c=3"), "text/javascript"),
            // Imports a sibling that loops back to the entry, and one that escapes the entry's directory.
            "https://cdn.example.com/dist/cyclic.mjs" => (Encoding.UTF8.GetBytes(
                "import\"./cyclic.mjs\";import\"../outside.mjs\";export default {}"), "text/javascript"),
            "https://fonts.example.com/font.css" =>
                (Encoding.UTF8.GetBytes("@font-face{src:url(https://fonts.example.com/font.woff2) format('woff2')}"), "text/css"),
            "https://fonts.example.com/font.woff2" => ([1, 2, 3, 4], "font/woff2"),
            _ => null,
        };
        return Task.FromResult(result);
    }
}

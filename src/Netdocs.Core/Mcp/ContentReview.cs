using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Netdocs.Core.Cms;

namespace Netdocs.Core.Mcp;

/// <summary>A place where a page or the site does by hand something Netdocs has built in.</summary>
public sealed record ReviewFinding(string Rule, string Message, string Fix, string? Path = null, int? Line = null);

/// <summary>
/// Flags raw HTML and hand-built structures that have a Netdocs equivalent (admonitions,
/// collapsibles, tabs, grids, buttons, tables, icons, Mermaid, nav, plugins), and markup the
/// visual editor cannot parse. Run by <c>review_page</c>, <c>check_site</c> and after page saves.
/// </summary>
public static partial class ContentReview
{
    /// <summary>Findings for one page body. <paramref name="path"/> is only copied into the results.</summary>
    public static IReadOnlyList<ReviewFinding> ReviewPage(string? path, string body, IReadOnlyDictionary<string, object?>? frontMatter = null)
    {
        var findings = new List<ReviewFinding>();
        var lines = body.Replace("\r\n", "\n").Split('\n');
        var inFence = false;
        string? fence = null;
        int contentLines = 0, htmlLines = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(string rule, int line, string message, string fix)
        {
            // One finding per rule per page keeps the output short; the line is the first hit.
            if (seen.Add(rule)) findings.Add(new ReviewFinding(rule, message, fix, path, line));
        }

        for (var i = 0; i < lines.Length; i++)
        {
            // Inline code is an example, not markup.
            var line = InlineCode().Replace(lines[i], "``");
            var trimmed = line.TrimStart();
            var fenceMatch = Fence().Match(trimmed);
            if (fenceMatch.Success)
            {
                if (!inFence) { inFence = true; fence = fenceMatch.Value; }
                else if (trimmed.StartsWith(fence!, StringComparison.Ordinal)) { inFence = false; fence = null; }
                continue;
            }
            if (inFence || line.StartsWith("    ", StringComparison.Ordinal) && !trimmed.StartsWith('<')) { if (trimmed.Length > 0) contentLines++; continue; }
            if (trimmed.Length == 0) continue;
            contentLines++;
            var n = i + 1;
            if (trimmed.StartsWith('<') && !trimmed.StartsWith("<!--", StringComparison.Ordinal)) htmlLines++;

            if (Details().IsMatch(line))
                Add("html-details", n, "<details> is a hand-built collapsible.", "Use `??? note \"Title\"` (closed) or `???+ note \"Title\"` (open) with the body indented 4 spaces.");
            if (CalloutDiv().IsMatch(line))
                Add("html-callout", n, "A <div> styled as a callout.", "Use an admonition: `!!! note \"Title\"` with the body indented 4 spaces. Types: " + string.Join(", ", BlockCatalog.AdmonitionTypes) + ".");
            if (TabMarkup().IsMatch(line))
                Add("html-tabs", n, "Hand-built tab markup.", "Use content tabs: `=== \"Tab name\"` with the body indented 4 spaces.");
            if (Table().IsMatch(line))
                Add("html-table", n, "An HTML <table>.", "Use a pipe table (`| a | b |`). For tables from data files, see read_docs plugins/table-reader.");
            if (Button().IsMatch(line))
                Add("html-button", n, "A hand-built button.", "Use `[Label](page.md){ .md-button }` or `{ .md-button .md-button--primary }`.");
            if (Svg().IsMatch(line))
                Add("html-svg", n, "Inline <svg> icon.", "Use an icon shortcode such as `:material-rocket-launch:`; find one with search_icons.");
            if (MermaidDiv().IsMatch(line))
                Add("html-mermaid", n, "Mermaid in a <div>/<pre>.", "Use a ```mermaid fenced code block.");
            if (HtmlText().IsMatch(line))
                Add("html-text", n, "HTML for headings, paragraphs, lists, links or images.", "Write markdown: `#` headings, blank-line paragraphs, `-` lists, `[text](page.md)`, `![alt](img.png){ width=\"400\" }`.");
            if (Style().IsMatch(line))
                Add("inline-style", n, "Inline style attribute.", "Add a class with `{ .my-class }` (attr_list) and style it in the page's own stylesheet (page.css next to page.md) or a site-wide one in `extraCss`.");
            if (StyleBlock().IsMatch(line))
                Add("html-style", n, "A <style> block in page content.", "Move the rules to the page's own stylesheet (page.css next to page.md), or a site-wide one in `extraCss`.");
            if (Script().IsMatch(line))
                Add("html-script", n, "Script in page content.", "Put scripts in a file listed in `extraJavascript`.");

            if (GridOpen().Match(line) is { Success: true } grid)
            {
                var cls = Regex.Replace(grid.Groups["cls"].Value.Trim(), @"\s+", " ");
                if (cls != "grid" && cls != "grid cards")
                    Add("grid-class", n, $"Grid wrapper class \"{cls}\". The visual editor only recognizes class=\"grid\" or class=\"grid cards\" and shows anything else as raw markdown.",
                        "Use exactly `<div class=\"grid\" markdown>` or `<div class=\"grid cards\" markdown>`. Put styling hooks in another attribute (e.g. `data-x=\"...\"`) or on an outer wrapper.");
                if (!grid.Value.Contains(" markdown", StringComparison.Ordinal))
                    Add("grid-markdown", n, "Grid wrapper without the `markdown` attribute; its content is not parsed as markdown.", "Write `<div class=\"grid\" markdown>`.");
            }
            if (MarkdownWrapperOpen().IsMatch(line) && i + 1 < lines.Length && lines[i + 1].Trim().Length > 0)
                Add("wrapper-blank-lines", n, "A `markdown` wrapper tag is not followed by a blank line, so the editor cannot split its blocks.", "Put a blank line after the opening tag and before the closing `</div>`.");
            if (trimmed.StartsWith("</div>", StringComparison.Ordinal) && i > 0 && lines[i - 1].Trim().Length > 0 && !lines[i - 1].TrimStart().StartsWith('<'))
                Add("wrapper-blank-lines", n, "A closing `</div>` is not preceded by a blank line, so the editor cannot split its blocks.", "Put a blank line before the closing `</div>`.");
        }

        if (contentLines >= 8 && htmlLines * 10 >= contentLines * 4)
            findings.Insert(0, new ReviewFinding("mostly-html", $"{htmlLines} of {contentLines} content lines are HTML.",
                "Rewrite as markdown with built-in blocks (call list_blocks). Keep HTML only for `<div class=\"grid\" markdown>` wrappers.", path, null));

        var hasTitle = frontMatter?.ContainsKey("title") == true || lines.Any(l => l.StartsWith("# ", StringComparison.Ordinal));
        if (!hasTitle)
            findings.Add(new ReviewFinding("no-title", "No `title` in front matter and no `# ` heading.", "Add `title:` front matter or start the page with `# Title`.", path, null));
        return findings;
    }

    /// <summary>Site-level findings: nav, theme overrides, custom menus, plugins the content needs.</summary>
    public static IReadOnlyList<ReviewFinding> ReviewSite(CmsSite site)
    {
        var findings = new List<ReviewFinding>();
        var pages = site.Content.List();
        var nav = site.Nav.Read();
        var plugins = site.Plugins.List();
        bool On(string name) => plugins.Any(p => p.Enabled && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        if (nav.Count == 0 && pages.Count > 3)
            findings.Add(new ReviewFinding("nav-unset", "The site has no `nav`, so the menu is built from file and folder names.",
                "Call set_nav with the page order and sections (titles, children, icons)."));
        else if (nav.Count > 0)
        {
            var missing = pages.Where(p => !p.InNav && !p.Draft && !IsGeneratedSection(p.Path)).Select(p => p.Path).ToList();
            if (missing.Count > 0)
                findings.Add(new ReviewFinding("not-in-nav", $"{missing.Count} page(s) are not in the nav: {string.Join(", ", missing.Take(10))}{(missing.Count > 10 ? ", ..." : "")}.",
                    "Add them with set_nav, or ignore this for pages that are only linked from other pages."));
        }

        var overridden = site.Templates.List().Where(t => t.Overridden).Select(t => t.Name).ToList();
        foreach (var name in overridden.Where(n => n is "main.html" or "base.html"))
            findings.Add(new ReviewFinding("override-" + name.Replace(".html", ""), $"`{name}` is overridden. Replacing the page template can drop the theme stylesheet, scripts (Mermaid, search) and the editor hooks.",
                "Remove the override and use built-in blocks, `extraCss`, theme settings and partial overrides instead.", site.Templates.CustomDir is { } d ? Path.Combine(d, name) : name));

        foreach (var name in overridden.Where(n => n.StartsWith("partials/", StringComparison.Ordinal)
            && (n.Contains("tabs", StringComparison.Ordinal) || n.Contains("nav", StringComparison.Ordinal) || n.Contains("header", StringComparison.Ordinal))))
            findings.Add(new ReviewFinding("override-nav", $"`{name}` is overridden. The theme builds the header, tabs and sidebar from `nav`.",
                "Remove the override and set the menu with set_nav and theme features (navigation.tabs, navigation.sections).", site.Templates.CustomDir is { } d ? Path.Combine(d, name) : name));

        var json = site.Templates.ReadConfigFile();
        if (JsonSpanEditor.Get(json, "Netdocs", "extra") is JsonObject extra)
            foreach (var (key, _) in extra)
                if (key.Contains("menu", StringComparison.OrdinalIgnoreCase) || key.Equals("nav", StringComparison.OrdinalIgnoreCase) || key.Contains("navigation", StringComparison.OrdinalIgnoreCase))
                    findings.Add(new ReviewFinding("custom-menu", $"`extra.{key}` looks like a hand-built menu.", "Use the `nav` setting (get_nav / set_nav); the theme builds tabs, sections and the sidebar from it."));

        if (!On("tags") && pages.Any(p => p.Tags.Count > 0))
            findings.Add(new ReviewFinding("plugin-tags", "Pages have `tags` but the tags plugin is off.", "Enable it with save_plugin name=\"tags\" (see read_docs plugins/tags)."));
        if (!On("blog") && pages.Count(p => p.Date is not null) >= 3)
            findings.Add(new ReviewFinding("plugin-blog", "Several pages have a `date`, which suggests posts, but the blog plugin is off.", "If they are posts, enable save_plugin name=\"blog\" (see read_docs plugins/blog)."));
        if (!On("search"))
            findings.Add(new ReviewFinding("plugin-search", "The search plugin is off.", "Enable it with save_plugin name=\"search\"."));

        var htmlFiles = site.Media.List().Where(m => m.Path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || m.Path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)).Select(m => m.Path).ToList();
        if (htmlFiles.Count > 0)
            findings.Add(new ReviewFinding("html-pages", $"HTML files in the docs folder: {string.Join(", ", htmlFiles.Take(10))}.", "Convert them to markdown pages; HTML files are copied as-is and get no theme, nav or search."));
        return findings;
    }

    private static bool IsGeneratedSection(string path) => path.Contains("/posts/", StringComparison.OrdinalIgnoreCase) || path.StartsWith("blog/", StringComparison.OrdinalIgnoreCase) && path != "blog/index.md";

    [GeneratedRegex(@"(`+)[^`].*?\1")]
    private static partial Regex InlineCode();

    [GeneratedRegex(@"^(`{3,}|~{3,})")]
    private static partial Regex Fence();

    [GeneratedRegex(@"<details\b", RegexOptions.IgnoreCase)]
    private static partial Regex Details();

    [GeneratedRegex(@"<(div|aside|section|blockquote)\b[^>]*class\s*=\s*[""'][^""']*\b(admonition|callout|alert|note|warning|tip|info|danger|notice)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CalloutDiv();

    [GeneratedRegex(@"(role\s*=\s*[""']tab(list)?[""']|class\s*=\s*[""'][^""']*\b(tabs?|tab-pane|tabbed-set)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex TabMarkup();

    [GeneratedRegex(@"<table\b", RegexOptions.IgnoreCase)]
    private static partial Regex Table();

    [GeneratedRegex(@"(<button\b|<a\b[^>]*class\s*=\s*[""'][^""']*\b(btn|button)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex Button();

    [GeneratedRegex(@"<svg\b", RegexOptions.IgnoreCase)]
    private static partial Regex Svg();

    [GeneratedRegex(@"<(div|pre)\b[^>]*class\s*=\s*[""'][^""']*\bmermaid\b", RegexOptions.IgnoreCase)]
    private static partial Regex MermaidDiv();

    [GeneratedRegex(@"<(h[1-6]|p|ul|ol|li|img|a\s+href|br|strong|em|b|i)\b", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlText();

    [GeneratedRegex(@"\sstyle\s*=\s*[""']", RegexOptions.IgnoreCase)]
    private static partial Regex Style();

    [GeneratedRegex(@"<style[\s>]", RegexOptions.IgnoreCase)]
    private static partial Regex StyleBlock();

    [GeneratedRegex(@"<script\b", RegexOptions.IgnoreCase)]
    private static partial Regex Script();

    [GeneratedRegex(@"<div\b[^>]*class\s*=\s*[""'](?<cls>[^""']*\bgrid\b[^""']*)[""'][^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex GridOpen();

    [GeneratedRegex(@"^\s*<div\b[^>]*\smarkdown(\s*=\s*[""'][^""']*[""'])?[^>]*>\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex MarkdownWrapperOpen();
}

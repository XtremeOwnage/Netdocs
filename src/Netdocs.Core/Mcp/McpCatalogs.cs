using System.Text.RegularExpressions;

namespace Netdocs.Core.Mcp;

/// <summary>A markdown snippet for a built-in block.</summary>
public sealed record BlockSnippet(string Id, string Group, string Label, string Markdown);

/// <summary>Built-in blocks. Same ids and markdown as <c>insertTemplates</c> in
/// <c>src/Netdocs.Cms.Ui/src/shared/markdown.ts</c>.</summary>
public static class BlockCatalog
{
    public static readonly string[] AdmonitionTypes =
        ["note", "abstract", "info", "tip", "success", "question", "warning", "failure", "danger", "bug", "example", "quote"];

    public static readonly IReadOnlyList<BlockSnippet> Blocks =
    [
        new("p", "Text", "Paragraph", "New paragraph."),
        new("h2", "Text", "Heading 2", "## Heading"),
        new("h3", "Text", "Heading 3", "### Heading"),
        new("h4", "Text", "Heading 4", "#### Heading"),
        new("ul", "Text", "Bulleted list", "- List item"),
        new("ol", "Text", "Numbered list", "1. First step"),
        new("task", "Text", "Task list", "- [ ] To do"),
        new("quote", "Text", "Quote", "> Quoted text."),
        new("deflist", "Text", "Definition list", "Term\n:   Definition of the term."),
        new("hr", "Text", "Divider", "---"),
        new("table", "Text", "Table", "| Column | Column |\n| ------ | ------ |\n| Cell   | Cell   |"),
        new("image", "Media", "Image", "![Description](image.png)"),
        new("figure", "Media", "Image with caption", "^^^\n![Description](image.png){ width=\"400\" }\n^^^ Caption"),
        new("note", "Callouts", "Admonition (note)", "!!! note \"Note\"\n\n    Text inside the note."),
        new("tip", "Callouts", "Admonition (tip)", "!!! tip\n\n    A helpful suggestion."),
        new("warning", "Callouts", "Admonition (warning)", "!!! warning\n\n    Something to be careful about."),
        new("details", "Callouts", "Collapsible (closed)", "??? note \"Click to expand\"\n\n    Hidden until expanded."),
        new("details-open", "Callouts", "Collapsible (open)", "???+ note \"Expanded by default\"\n\n    Shown until collapsed."),
        new("tabs", "Layout", "Content tabs", "=== \"First tab\"\n\n    Content of the first tab.\n\n=== \"Second tab\"\n\n    Content of the second tab."),
        new("cards", "Layout", "Card grid", "<div class=\"grid cards\" markdown>\n\n- :material-rocket-launch: **First card**\n\n    ---\n\n    Card text.\n\n    [:octicons-arrow-right-24: Read more](index.md)\n\n- :material-puzzle: **Second card**\n\n    ---\n\n    Card text.\n\n</div>"),
        new("grid", "Layout", "Plain grid", "<div class=\"grid\" markdown>\n\nLeft column.\n\nRight column.\n\n</div>"),
        new("code", "Code", "Code block", "```python title=\"example.py\"\nprint(\"Hello\")\n```"),
        new("code-lines", "Code", "Code with line numbers", "```python linenums=\"1\" hl_lines=\"2\"\nfirst = 1\nsecond = 2\n```"),
        new("mermaid", "Code", "Mermaid diagram", "```mermaid\ngraph LR\n  A[Start] --> B{Choice}\n  B -->|Yes| C[Done]\n  B -->|No| A\n```"),
        new("math", "Code", "Math block", "$$\nE = mc^2\n$$"),
        new("timeline", "Code", "Timeline (timeline plugin)", "```timeline\ntitle: Project\ninputs:\n  - name: start\n    label: Project start\n    default: 01/04/2027\noutputs:\n  - name: kickoff\n    label: Kick-off meeting\n    type: weekdays\n    expr: start + 1\n  - name: build\n    label: Build\n    type: weekdays\n    expr: kickoff + 1\n    duration: 10\n```"),
        new("footnote", "Extras", "Footnote definition", "[^1]: The footnote text."),
        new("abbr", "Extras", "Abbreviation", "*[HTML]: HyperText Markup Language"),
        new("button", "Extras", "Button link", "[Get started](index.md){ .md-button .md-button--primary }"),
        new("html", "Extras", "Raw HTML", "<div markdown>\n\nHTML block with **markdown** inside.\n\n</div>"),
    ];
}

/// <summary>A bundled documentation page.</summary>
public sealed record DocsTopic(string Topic, string Title);

/// <summary>The Netdocs reference, plugin and CMS docs, embedded from <c>docs-site/docs</c>.</summary>
public static partial class DocsCatalog
{
    private const string Prefix = "docs/";

    private static readonly Lazy<IReadOnlyList<DocsTopic>> All = new(() =>
    [
        .. typeof(DocsCatalog).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal) && n.EndsWith(".md", StringComparison.Ordinal))
            .Select(n => n[Prefix.Length..^3])
            .Order(StringComparer.Ordinal)
            .Select(t => new DocsTopic(t, TitleOf(Read(t)!, t))),
    ]);

    public static IReadOnlyList<DocsTopic> Topics => All.Value;

    /// <summary>The markdown of a topic such as <c>reference/markdown-extensions</c>, or null.</summary>
    public static string? Read(string topic)
    {
        topic = topic.Trim().Trim('/');
        if (topic.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) topic = topic[..^3];
        using var stream = typeof(DocsCatalog).Assembly.GetManifestResourceStream(Prefix + topic + ".md");
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string TitleOf(string markdown, string topic)
    {
        var m = TitleLine().Match(markdown);
        if (m.Success) return m.Groups[1].Value.Trim().Trim('"', '\'');
        var h = Heading().Match(markdown);
        return h.Success ? h.Groups[1].Value.Trim() : topic;
    }

    [GeneratedRegex(@"\A---\s*\n(?:.*\n)*?title:\s*(.+)\n")]
    private static partial Regex TitleLine();

    [GeneratedRegex(@"^#\s+(.+)$", RegexOptions.Multiline)]
    private static partial Regex Heading();
}

/// <summary>What each built-in feature is for, written for AI clients.</summary>
public static class FeatureMap
{
    /// <summary>One line per built-in plugin: when to turn it on.</summary>
    public static readonly IReadOnlyDictionary<string, string> PluginUseWhen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["abbreviations"] = "Hover definitions for terms (HTML, CSS) from a shared list.",
        ["arithmatex"] = "LaTeX math ($...$, $$...$$).",
        ["b64"] = "Pages that must be self-contained (images embedded as data: URIs).",
        ["blog"] = "Dated posts: index, categories, archive and author pages.",
        ["calculator"] = "Interactive calculators in ```calc blocks.",
        ["file-filter"] = "Keeping labelled or listed pages out of production builds.",
        ["git-revision-date-localized"] = "Showing each page's last-updated date from git.",
        ["glightbox"] = "Click-to-zoom images and galleries.",
        ["imported-docs"] = "Pulling docs from other git repos or S3.",
        ["link-notes"] = "Notes (e.g. affiliate disclosures) on links that match rules.",
        ["macros"] = "Variables and macros in page text.",
        ["meta"] = "Front-matter defaults for every page in a folder (.meta.yml).",
        ["redirects"] = "Old or short URLs that must keep working after pages move.",
        ["rss"] = "RSS/Atom feed of blog posts (needs blog).",
        ["search"] = "The search box. On for almost every site.",
        ["snippets"] = "Including shared files into pages with --8<--.",
        ["social"] = "Open Graph images for link previews.",
        ["table-reader"] = "Tables from CSV/Excel/JSON files.",
        ["tags"] = "Page tags with a tag index page.",
        ["template"] = "Generating pages or blocks from data with templates.",
        ["timeline"] = "Project timelines with computed dates in ```timeline blocks.",
        ["typeset"] = "Smart quotes, dashes and ellipses.",
        ["versioning"] = "A version selector for multi-version docs.",
    };

    /// <summary>Where to look up Netdocs behavior, most efficient first.</summary>
    public const string Sources = """
        1. `read_docs` (MCP): every page of the Netdocs docs, bundled with the installed version; works offline. Topics are docs paths, e.g. `reference/grids`, `plugins/blog`, `setup/migrating-from-mkdocs`.
        2. Without the MCP server, or for docs newer than the installed version: the same pages as plain markdown on GitHub, https://raw.githubusercontent.com/XtremeOwnage/Netdocs/main/docs-site/docs/<topic>.md. Page list: https://github.com/XtremeOwnage/Netdocs/tree/main/docs-site/docs
        3. Source, when the docs don't answer it: https://github.com/XtremeOwnage/Netdocs. Plugins: `src/Netdocs.Plugins/<Name>Plugin.cs`. Markdown pipeline: `src/Netdocs.Core/Markdown/`. Config keys: `src/Netdocs.Abstractions/SiteConfig.cs`. Theme templates and CSS: `src/Netdocs.Theme.Material/`.
        4. Rendered docs site, for viewing examples: https://xtremeownage.github.io/Netdocs/
        Material for MkDocs docs are a last resort: Netdocs follows its conventions but differs in config format (appsettings.json, not mkdocs.yml) and plugin set.
        """;

    /// <summary>Need → Netdocs feature. Shared by AGENTS.md and the MCP instructions.</summary>
    public const string Table = """
        | Need | Use | Not |
        |---|---|---|
        | Site menu, sections, page order | `nav` in the config (get_nav / set_nav); theme features `navigation.tabs`, `navigation.sections`, `navigation.indexes` | A hand-built menu, `extra.*` menu keys, template overrides |
        | Callout, note, warning | `!!! note "Title"` (types: note, abstract, info, tip, success, question, warning, failure, danger, bug, example, quote) | `<div class="note">` |
        | Collapsible / FAQ | `??? question "Q"` (closed), `???+` (open) | `<details>` |
        | Tabs | `=== "Tab"` blocks | Tab markup, JS |
        | Columns, feature boxes, link panels | `<div class="grid" markdown>` / `<div class="grid cards" markdown>`, class exactly as shown, blank lines inside | Extra classes on the wrapper, flex/CSS grid HTML |
        | Button | `[Label](page.md){ .md-button .md-button--primary }` | `<a class="btn">`, `<button>` |
        | Icon | `:material-name:` shortcodes (search_icons) | Inline `<svg>` |
        | Image size, caption, zoom | `![alt](img.webp){ width="400" }`, `^^^` figure, glightbox plugin | `<img style=...>` |
        | Table | Pipe tables; table-reader plugin for data files | `<table>` |
        | Diagram | ```mermaid block | Images of diagrams, `<div class="mermaid">` |
        | Code | Fences with `title="file.py"`, `linenums="1"`, `hl_lines="2"` | `<pre>` |
        | Posts, tags, feeds, old URLs | blog, tags, rss, redirects plugins (save_plugin) | Hand-made index pages |
        | Colors, fonts, logo, dark mode | Theme settings: palette, font, logo, favicon (update_settings) | Overriding main.html |
        | Custom look, every page | A stylesheet in `extraCss` (write_stylesheet, site_wide) plus `{ .class }` attributes | Inline styles, `<style>` blocks, replacing templates |
        | Custom look, one page | `page.css` next to `page.md` (write_stylesheet, page); shared by a few pages: `extra_css:` front matter | Inline styles, `<style>` blocks |
        """;
}

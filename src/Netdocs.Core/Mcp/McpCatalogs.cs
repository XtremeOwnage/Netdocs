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

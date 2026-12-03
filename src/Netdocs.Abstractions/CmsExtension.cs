namespace Netdocs.Abstractions;

/// <summary>
/// Optional interface for a plugin that describes itself to the local CMS (<c>netdocs serve</c>):
/// its entry on the Plugins screen, blocks for the insert menu, and a block editor script.
/// Read without calling <see cref="IPlugin.Configure"/>, so the plugin is listed even when the
/// site does not enable it.
/// </summary>
public interface ICmsExtension
{
    CmsExtensionInfo GetCmsInfo();
}

/// <summary>What a plugin adds to the CMS.</summary>
public sealed record CmsExtensionInfo
{
    /// <summary>Name on the Plugins screen. Defaults to the plugin name.</summary>
    public string? Label { get; init; }

    /// <summary>An emoji or short text shown next to the name.</summary>
    public string? Icon { get; init; }

    /// <summary>One line on what the plugin does.</summary>
    public string? Summary { get; init; }

    /// <summary>Link to the plugin's documentation.</summary>
    public string? DocsUrl { get; init; }

    /// <summary>Options edited as a form on the Plugins screen. Other options stay editable as JSON.</summary>
    public IReadOnlyList<CmsOption> Options { get; init; } = [];

    /// <summary>Fence info words the plugin handles, such as <c>template</c> for <c>```template</c>.</summary>
    public IReadOnlyList<string> Fences { get; init; } = [];

    /// <summary>Entries for the editor's insert menu.</summary>
    public IReadOnlyList<CmsBlockTemplate> Blocks { get; init; } = [];

    /// <summary>
    /// Source of an ES module the in-page editor imports. Its default export is called with the
    /// editor API (<c>window.netdocsCms</c>) and registers block editors. See the external plugins docs.
    /// </summary>
    public string? EditorScript { get; init; }

    /// <summary>CSS added to the page while the editor runs.</summary>
    public string? EditorStylesheet { get; init; }
}

/// <summary>A plugin option shown as a form field. <see cref="Type"/> is one of
/// <c>bool</c>, <c>int</c>, <c>string</c>, <c>select</c>, <c>list</c> or <c>color</c>.</summary>
public sealed record CmsOption(string Key, string Label, string Type = "string")
{
    /// <summary>The value the plugin uses when the option is not set.</summary>
    public object? Default { get; init; }
    public string? Hint { get; init; }

    /// <summary>Values for a <c>select</c> option.</summary>
    public IReadOnlyList<string>? Choices { get; init; }
}

/// <summary>A block the insert menu adds: <see cref="Markdown"/> is inserted as written.</summary>
public sealed record CmsBlockTemplate(string Id, string Label, string Markdown)
{
    /// <summary>Insert menu group. Defaults to <c>Plugins</c>.</summary>
    public string Group { get; init; } = "Plugins";
}

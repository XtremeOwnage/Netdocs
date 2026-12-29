using System.Text.Json.Nodes;
using Netdocs.Abstractions;

namespace Netdocs.Core.Cms;

/// <summary>A stylesheet in the docs folder and where it loads.</summary>
/// <param name="SiteWide">Listed in <c>extraCss</c>: loads on every page.</param>
/// <param name="Page">The page this file belongs to (<c>page.css</c> next to <c>page.md</c>), if any.</param>
/// <param name="Pages">Pages that list it in their <c>extra_css</c> front matter.</param>
public sealed record StylesheetInfo(string Path, long Size, DateTimeOffset Modified, bool SiteWide, string? Page, IReadOnlyList<string> Pages);

/// <summary>A stylesheet opened for editing. <c>Hash</c> is null when the file does not exist yet.</summary>
public sealed record StylesheetDocument(string Path, bool Exists, string Text, string? Hash, bool SiteWide, string? Page);

/// <summary>
/// Stylesheets under the docs folder: site-wide ones (<c>extraCss</c> in the config), a page's own
/// <c>page.css</c>, and files pages list in <c>extra_css</c>. Read, write, delete, and add to or
/// remove from <c>extraCss</c>.
/// </summary>
public sealed class StylesheetService(CmsWorkspace workspace, ContentStore content)
{
    public const string ConfigKey = "extraCss";

    public IReadOnlyList<StylesheetInfo> List()
    {
        var siteWide = SiteWide();
        var users = ExtraCssUsers();
        var result = new List<StylesheetInfo>();
        if (Directory.Exists(workspace.DocsDir))
        {
            foreach (var file in Directory.EnumerateFiles(workspace.DocsDir, "*.css", SearchOption.AllDirectories))
            {
                var rel = workspace.ToDocsRelative(file);
                if (rel.Split('/').Any(s => s.StartsWith('.'))) continue;
                var info = new FileInfo(file);
                result.Add(new StylesheetInfo(rel, info.Length, info.LastWriteTimeUtc,
                    siteWide.Contains(rel, StringComparer.OrdinalIgnoreCase), OwnerPage(rel), users.GetValueOrDefault(rel) ?? []));
            }
        }
        return [.. result.OrderBy(s => s.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The <c>extraCss</c> entries, as written in the config (local paths and URLs).</summary>
    public IReadOnlyList<string> SiteWide()
    {
        var list = ReadConfigList();
        return list?.Select(Text).Where(s => s.Length > 0).Select(s => IsRemote(s) ? s : s.TrimStart('/')).ToList() ?? [];
    }

    public StylesheetDocument Read(string path)
    {
        var (rel, full) = Require(path);
        var exists = File.Exists(full);
        var text = exists ? File.ReadAllText(full) : "";
        return new StylesheetDocument(rel, exists, text, exists ? CmsWorkspace.Hash(text) : null,
            SiteWide().Contains(rel, StringComparer.OrdinalIgnoreCase), OwnerPage(rel));
    }

    /// <summary>Writes a stylesheet, creating it when missing. Refuses when the file changed since
    /// <paramref name="expectedHash"/> was read; pass null for a new file.</summary>
    public StylesheetDocument Save(string path, string? expectedHash, string text, bool? siteWide = null)
    {
        var (rel, full) = Require(path);
        var current = File.Exists(full) ? CmsWorkspace.Hash(File.ReadAllText(full)) : null;
        if (current != expectedHash)
            throw new CmsConflictException(current is null
                ? $"'{rel}' no longer exists. Reload to start it again."
                : $"'{rel}' was changed outside the editor since it was opened. Reload it to get the latest version.");
        CmsWorkspace.WriteText(full, text);
        if (siteWide is { } wide) SetSiteWide(rel, wide);
        return Read(rel);
    }

    /// <summary>Deletes a stylesheet and removes it from <c>extraCss</c>.</summary>
    public void Delete(string path)
    {
        var (rel, full) = Require(path);
        if (!File.Exists(full)) throw new CmsNotFoundException($"'{rel}' does not exist.");
        File.Delete(full);
        SetSiteWide(rel, false);
    }

    /// <summary>Adds the stylesheet to <c>extraCss</c> (at the end) or removes it.</summary>
    public StylesheetDocument SetSiteWide(string path, bool siteWide)
    {
        var (rel, _) = Require(path);
        var list = ReadConfigList() ?? [];
        var index = -1;
        for (var i = 0; i < list.Count; i++)
            if (string.Equals(Text(list[i]).TrimStart('/'), rel, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
        if (siteWide == index >= 0) return Read(rel);

        if (siteWide) list.Add(rel);
        else list.RemoveAt(index);
        var json = File.ReadAllText(workspace.ConfigPath);
        json = JsonSpanEditor.Set(json, list.Count == 0 ? null : list.DeepClone(), "Netdocs", ConfigKeyName(json));
        TemplateService.ValidateConfig(workspace, json);
        CmsWorkspace.WriteText(workspace.ConfigPath, json);
        workspace.Reload();
        return Read(rel);
    }

    /// <summary>Docs-relative path of a page's own stylesheet.</summary>
    public string PageStylesheetPath(string page) =>
        PageStylesheets.SiblingPath(content.Read(page).Path) ?? throw new CmsException($"'{page}' is not a markdown page.");

    private (string Rel, string Full) Require(string path)
    {
        var full = workspace.ResolveDocsPath(path);
        if (!full.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
            throw new CmsException($"'{path}' is not a .css file.");
        var rel = workspace.ToDocsRelative(full);
        if (rel.Split('/').Any(s => s.StartsWith('.')))
            throw new CmsException($"'{path}' is in a hidden folder, which the build skips.");
        return (rel, full);
    }

    private string? OwnerPage(string cssRel)
    {
        var stem = cssRel[..^".css".Length];
        foreach (var ext in new[] { ".md", ".markdown" })
            if (File.Exists(workspace.ResolveDocsPath(stem + ext))) return stem + ext;
        return null;
    }

    private Dictionary<string, List<string>> ExtraCssUsers()
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var rel in content.AllPagePaths())
        {
            IReadOnlyDictionary<string, object?> meta;
            try { (meta, _) = Content.FrontMatter.Split(File.ReadAllText(workspace.ResolveDocsPath(rel))); }
            catch (Exception) { continue; }
            var page = new Page { SourcePath = rel, RelativePath = rel, FrontMatter = meta };
            foreach (var entry in PageStylesheets.FrontMatterEntries(page))
            {
                if (PageStylesheets.Resolve(page, entry) is not { } href || IsRemote(href)) continue;
                if (!result.TryGetValue(href, out var list)) result[href] = list = [];
                list.Add(rel);
            }
        }
        return result;
    }

    private JsonArray? ReadConfigList()
    {
        var json = File.ReadAllText(workspace.ConfigPath);
        return JsonSpanEditor.Get(json, "Netdocs", ConfigKeyName(json)) is JsonArray a ? (JsonArray)a.DeepClone() : null;
    }

    /// <summary>The key as spelled in the file (the loader matches it case-insensitively).</summary>
    private static string ConfigKeyName(string json) =>
        (JsonSpanEditor.Get(json, "Netdocs") as JsonObject)?.FirstOrDefault(p => p.Key.Equals(ConfigKey, StringComparison.OrdinalIgnoreCase)).Key ?? ConfigKey;

    private static string Text(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";

    private static bool IsRemote(string href) =>
        href.Contains("://", StringComparison.Ordinal) || href.StartsWith("//", StringComparison.Ordinal);
}

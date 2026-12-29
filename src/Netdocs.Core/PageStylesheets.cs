using Netdocs.Abstractions;

namespace Netdocs.Core;

/// <summary>
/// Stylesheets that apply to one page: the front matter <c>extra_css</c> list, then a
/// <c>.css</c> file with the same name as the page's markdown file (<c>guide/setup.md</c> ->
/// <c>guide/setup.css</c>). Both load after the site-wide stylesheets.
/// </summary>
public static class PageStylesheets
{
    public const string FrontMatterKey = "extra_css";

    /// <summary>Site-relative hrefs (or remote URLs) for <paramref name="page"/>.</summary>
    public static List<string> For(Page page)
    {
        var result = new List<string>();
        foreach (var entry in FrontMatterEntries(page))
        {
            var href = Resolve(page, entry);
            if (href is not null && !result.Contains(href, StringComparer.Ordinal)) result.Add(href);
        }
        var sibling = SiblingHref(page);
        if (sibling is not null && !result.Contains(sibling, StringComparer.Ordinal)) result.Add(sibling);
        return result;
    }

    /// <summary>Docs-relative path of the page's own stylesheet, whether or not it exists.</summary>
    public static string? SiblingPath(string relativeMarkdownPath)
    {
        var rel = relativeMarkdownPath.Replace('\\', '/');
        var ext = Path.GetExtension(rel);
        if (!ext.Equals(".md", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase))
            return null;
        return rel[..^ext.Length] + ".css";
    }

    /// <summary>The page's own stylesheet href, when the file exists next to the page's source.</summary>
    public static string? SiblingHref(Page page)
    {
        if (page.IsGenerated || string.IsNullOrEmpty(page.SourcePath)) return null;
        var rel = SiblingPath(page.RelativePath);
        if (rel is null) return null;
        return File.Exists(Path.ChangeExtension(page.SourcePath, ".css")) ? rel.TrimStart('/') : null;
    }

    /// <summary>Raw <c>extra_css</c> values: a list or a single string.</summary>
    public static IEnumerable<string> FrontMatterEntries(Page page)
    {
        if (!page.FrontMatter.TryGetValue(FrontMatterKey, out var value)) yield break;
        if (value is string one)
        {
            if (one.Trim().Length > 0) yield return one.Trim();
        }
        else if (value is IEnumerable<object?> items)
        {
            foreach (var item in items)
                if (item?.ToString()?.Trim() is { Length: > 0 } s) yield return s;
        }
    }

    /// <summary>
    /// Remote URLs pass through. <c>./</c> and <c>../</c> paths resolve from the page's folder;
    /// other paths are relative to the docs folder, like the site-wide <c>extraCss</c>.
    /// Returns null for a path that leaves the docs folder.
    /// </summary>
    public static string? Resolve(Page page, string entry)
    {
        if (IsRemote(entry)) return entry;
        var path = entry.Replace('\\', '/');
        if (path.StartsWith("./", StringComparison.Ordinal) || path.StartsWith("../", StringComparison.Ordinal))
        {
            var dir = Path.GetDirectoryName(page.RelativePath.Replace('\\', '/'))?.Replace('\\', '/') ?? "";
            path = dir.Length == 0 ? path : dir + "/" + path;
        }
        var parts = new List<string>();
        foreach (var seg in path.TrimStart('/').Split('/'))
        {
            if (seg is "" or ".") continue;
            if (seg == "..")
            {
                if (parts.Count == 0) return null;
                parts.RemoveAt(parts.Count - 1);
            }
            else parts.Add(seg);
        }
        return parts.Count == 0 ? null : string.Join('/', parts);
    }

    /// <summary>Local <c>extra_css</c> entries whose file is missing from the docs folder.</summary>
    public static IEnumerable<string> Missing(SiteConfig config, Page page)
    {
        foreach (var entry in FrontMatterEntries(page))
        {
            if (IsRemote(entry)) continue;
            var href = Resolve(page, entry);
            if (href is null)
            {
                yield return entry;
                continue;
            }
            var path = href;
            var cut = path.IndexOfAny(['?', '#']);
            if (cut >= 0) path = path[..cut];
            if (!File.Exists(Path.Combine(config.AbsoluteDocsDir, path.Replace('/', Path.DirectorySeparatorChar))))
                yield return entry;
        }
    }

    private static bool IsRemote(string href) =>
        href.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || href.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || href.StartsWith("//", StringComparison.Ordinal);
}

using Microsoft.Extensions.Logging;
using Netdocs.Abstractions;
using Netdocs.Core;
using SixLabors.Fonts;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Drawing.Processing;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using RectangularPolygon = SixLabors.ImageSharp.Drawing.RectangularPolygon;

namespace Netdocs.Plugins;

/// <summary>
/// Generates Material-style social (Open Graph) cards for each page. Layout, colors, size, fonts,
/// format and output directory are configurable through <see cref="SocialCardOptions"/>; with no
/// options at all the card is drawn from the theme palette.
/// </summary>
public sealed partial class SocialPlugin : IPlugin, IBuildHook
{
    private ILogger _log = null!;
    private SocialCardOptions _options = new();
    private string _projectRoot = "";
    private string _docsDir = "";
    private string? _themeLogo;
    private string? _siteUrl;
    private CardFonts? _fonts;

    public string Name => "social";

    public void Configure(IPluginContext ctx)
    {
        _log = ctx.Logger;
        _projectRoot = ctx.Config.ProjectRoot;
        _docsDir = ctx.Config.AbsoluteDocsDir;
        _themeLogo = ctx.Config.Theme.Logo;
        _siteUrl = ctx.Config.SiteUrl;
        var palette = ctx.Config.Theme.Palette.Count > 0 ? ctx.Config.Theme.Palette[0] : null;
        _options = SocialCardOptions.Parse(ctx.PluginOptions, palette);
    }

    /// <summary>
    /// Publishes the card location before pages render, so <c>og:image</c> points at the file this
    /// plugin will write — and, when cards are off or no font is available, so no page advertises
    /// an image that will never exist. The font is resolved here, not at draw time, precisely
    /// because pages are rendered first: deciding later would be too late to affect their markup.
    /// </summary>
    public Task OnBuildStartAsync(SiteContext site, CancellationToken ct)
    {
        _fonts = null;
        if (!Generating(site)) return Task.CompletedTask;

        _fonts = LoadFonts();
        if (_fonts is null)
        {
            _log.LogWarning("social: no usable font found; skipping card generation");
            return Task.CompletedTask;
        }

        site.State[SocialImagePath.StateKey] = _options.PathSettings;
        return Task.CompletedTask;
    }

    public async Task OnBuildCompleteAsync(SiteContext site, CancellationToken ct)
    {
        if (!Generating(site)) return;

        // OnBuildStart resolves the font; a null here means it already reported why.
        var fonts = _fonts;
        if (fonts is null) return;

        var layout = LoadLayout(site.Config);
        var renderer = new SocialCardRenderer(_options, fonts.Value.Family, _log, _projectRoot);
        using var background = LoadImage(_options.BackgroundImage, "background_image");
        using var logo = _options.ShowLogo ? LoadImage(_options.Logo, "logo") ?? LoadThemeLogo() : null;

        var count = 0;
        Parallel.ForEach(site.Pages, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Environment.ProcessorCount }, page =>
        {
            var relative = SocialImagePath.For(page, _options.PathSettings);
            var dest = Path.Combine(site.Config.AbsoluteSiteDir, relative.Replace('/', Path.DirectorySeparatorChar));
            site.TrackOutput(dest);
            if (_options.Cache && File.Exists(dest)) return;

            // Defensive: ensure the parent directory exists even if the output dir was pruned or
            // the configured cards_dir is nested. Cheap + idempotent.
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);

            var (title, description) = CardText(site, page);
            using var pageImage = _options.PageImage ? LoadPageImage(site, page) : null;
            using var image = renderer.Render(layout, new SocialCardData(
                title, description, site.Config.SiteName, _siteUrl, page.FrontMatter, pageImage, background, logo));
            Save(image, dest);
            Interlocked.Increment(ref count);
        });

        _log.LogInformation("social: generated {Count} card(s) in {Dir}", count, _options.CardsDir);
        await Task.CompletedTask;
    }

    /// <summary>
    /// Cards are cached by file existence, so a serve session only pays the cost once (on the
    /// first build). Generate on serve by default; large sites can opt out.
    /// </summary>
    private bool Generating(SiteContext site) =>
        _options.Cards && !(site.Options.IsServe && !_options.EnabledOnServe);

    /// <summary>Front matter wins, then the configured static override, then the site defaults.</summary>
    private (string Title, string Description) CardText(SiteContext site, Page page)
    {
        var (pageTitle, pageDescription) = SocialCardOptions.PageOverrides(page.FrontMatter);

        var title = pageTitle
            ?? _options.Title
            ?? (string.IsNullOrWhiteSpace(page.DisplayTitle) ? site.Config.SiteName : page.DisplayTitle);

        var description = pageDescription
            ?? (page.FrontMatter.GetValueOrDefault("description") is string d && d.Length > 0 ? d : null)
            ?? _options.Description
            ?? site.Config.SiteDescription
            ?? "";

        return (title, description);
    }

    private void Save(Image image, string path)
    {
        switch (_options.Format)
        {
            case SocialCardFormat.Jpeg:
                image.SaveAsJpeg(path, new JpegEncoder { Quality = _options.Quality });
                break;
            case SocialCardFormat.Webp:
                image.SaveAsWebp(path, new WebpEncoder { Quality = _options.Quality });
                break;
            default:
                image.SaveAsPng(path);
                break;
        }
    }

    /// <summary>Loads a configured decoration (background/logo), or null when unset or unreadable.
    /// A bad path degrades the card rather than failing the build.</summary>
    private Image? LoadImage(string? configured, string optionName)
    {
        if (configured is null) return null;

        var path = Path.IsPathRooted(configured) ? configured : Path.Combine(_projectRoot, configured);
        try
        {
            return Image.Load(path);
        }
        catch (Exception ex) when (ex is IOException or UnknownImageFormatException or InvalidImageContentException or NotSupportedException)
        {
            _log.LogWarning("social: could not load {Option} '{Path}' ({Message}); ignoring", optionName, configured, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// <c>cards_layout</c>: a file path (<c>.yml</c>, <c>.yaml</c>, <c>.json</c>, relative to the
    /// project root) or a layout name looked up in <c>&lt;custom_dir&gt;/partials/social/</c>, then the
    /// theme. Falls back to the built-in layout when the layout is missing or invalid.
    /// </summary>
    private SocialCardLayout LoadLayout(SiteConfig config)
    {
        var name = _options.CardsLayout;
        var candidates = new List<string>();
        if (name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            candidates.Add(Path.IsPathRooted(name) ? name : Path.Combine(_projectRoot, name));
        }
        else
        {
            var dirs = new List<string>();
            if (!string.IsNullOrEmpty(config.Theme.CustomDir))
                dirs.Add(Path.Combine(_projectRoot, config.Theme.CustomDir, "partials", "social"));
            dirs.Add(Path.Combine(ThemePaths.TemplatesDir, "partials", "social"));
            foreach (var dir in dirs)
                foreach (var ext in new[] { ".yml", ".yaml", ".json" })
                    candidates.Add(Path.Combine(dir, name + ext));
        }

        foreach (var path in candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                return SocialCardLayout.Parse(File.ReadAllText(path), Path.GetRelativePath(_projectRoot, path));
            }
            catch (FormatException ex)
            {
                _log.LogWarning("social: invalid layout ({Message}); using the built-in layout", ex.Message);
                return SocialCardLayout.BuiltIn();
            }
        }

        if (name != "default")
            _log.LogWarning("social: cards_layout '{Layout}' not found; using the built-in layout", name);
        return SocialCardLayout.BuiltIn();
    }

    /// <summary>The page's <c>cover</c> front matter, or else the first local image in its
    /// content. Null when there is none or it cannot be read.</summary>
    private Image? LoadPageImage(SiteContext site, Page page)
    {
        if (page.FrontMatter.GetValueOrDefault("cover") is string cover && cover.Trim().Length > 0)
            return LoadImageFile(site, page, cover);

        foreach (System.Text.RegularExpressions.Match match in ImgTag().Matches(page.HtmlContent))
        {
            // Skip images sized as icons or badges in the markup.
            var size = ImgSize().Match(match.Value);
            if (size.Success && int.TryParse(size.Groups[1].Value, out var px) && px < 200) continue;

            if (LoadImageFile(site, page, System.Net.WebUtility.HtmlDecode(match.Groups[1].Value)) is { } found)
                return found;
        }
        return null;
    }

    private Image? LoadImageFile(SiteContext site, Page page, string src)
    {
        src = src.Split('?', '#')[0].Trim();
        if (src.Length == 0 || src.Contains("://") || src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
            || src.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            return null;
        src = Uri.UnescapeDataString(src);

        var docsDir = site.Config.AbsoluteDocsDir;
        var siteDir = site.Config.AbsoluteSiteDir;
        var candidates = new List<string>();
        if (src.StartsWith('/'))
        {
            candidates.Add(Path.Combine(siteDir, src.TrimStart('/')));
            candidates.Add(Path.Combine(docsDir, src.TrimStart('/')));
        }
        else
        {
            // Relative to the page URL (rendered HTML), then to the source file (markdown).
            var fromUrl = NormalizeRelative(page.Url.Contains('/') ? page.Url[..(page.Url.LastIndexOf('/') + 1)] + src : src);
            if (fromUrl is not null)
            {
                candidates.Add(Path.Combine(siteDir, fromUrl));
                candidates.Add(Path.Combine(docsDir, fromUrl));
            }
            var sourceDir = Path.GetDirectoryName(page.RelativePath.Replace('\\', '/')) ?? "";
            if (NormalizeRelative(Path.Combine(sourceDir, src).Replace('\\', '/')) is { } fromSource)
                candidates.Add(Path.Combine(docsDir, fromSource));
        }

        foreach (var candidate in candidates)
        {
            if (!File.Exists(candidate)) continue;
            try
            {
                // Skip icons and badges.
                var info = Image.Identify(candidate);
                if (info.Width < 300 || info.Height < 200) return null;
                return Image.Load(candidate);
            }
            catch (Exception ex) when (ex is IOException or UnknownImageFormatException or InvalidImageContentException or NotSupportedException)
            {
                return null;
            }
        }
        return null;
    }

    /// <summary>Collapses <c>.</c> and <c>..</c> segments; null when the path climbs above the root.</summary>
    private static string? NormalizeRelative(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (parts.Count == 0) return null;
                parts.RemoveAt(parts.Count - 1);
            }
            else parts.Add(part);
        }
        return string.Join(Path.DirectorySeparatorChar, parts);
    }

    [System.Text.RegularExpressions.GeneratedRegex("<img\\b[^>]*?\\bsrc\\s*=\\s*[\"']([^\"']+)[\"'][^>]*>", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex ImgTag();

    [System.Text.RegularExpressions.GeneratedRegex("\\b(?:width|height)\\s*=\\s*[\"']?(\\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex ImgSize();

    /// <summary>The theme logo (relative to the docs dir), when it is a raster image.</summary>
    private Image? LoadThemeLogo()
    {
        if (_themeLogo is null || _themeLogo.Contains("://") || _themeLogo.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            return Image.Load(Path.Combine(_docsDir, _themeLogo.TrimStart('/')));
        }
        catch (Exception ex) when (ex is IOException or UnknownImageFormatException or InvalidImageContentException or NotSupportedException)
        {
            return null;
        }
    }

    private readonly record struct CardFonts(FontFamily Family);

    private CardFonts? LoadFonts()
    {
        var family = ResolveFontFamily();
        if (family is null) return null;

        return new CardFonts(family.Value);
    }

    private FontFamily? ResolveFontFamily()
    {
        // An explicit font file needs nothing installed on the machine — the reliable option for
        // containers and CI, where system fonts are often absent entirely.
        if (_options.FontPath is { } fontPath)
        {
            var path = Path.IsPathRooted(fontPath) ? fontPath : Path.Combine(_projectRoot, fontPath);
            try
            {
                return new FontCollection().Add(path);
            }
            catch (Exception ex) when (ex is IOException or FontException)
            {
                _log.LogWarning("social: could not load font_path '{Path}' ({Message}); falling back", fontPath, ex.Message);
            }
        }

        if (_options.FontFamily is { } configured)
        {
            if (SystemFonts.TryGet(configured, out var requested)) return requested;
            _log.LogWarning("social: font_family '{Font}' is not installed; falling back", configured);
        }

        foreach (var name in new[] { "Inter", "Open Sans", "Roboto", "Segoe UI", "Arial", "Helvetica", "DejaVu Sans", "Liberation Sans", "Noto Sans" })
            if (SystemFonts.TryGet(name, out var family))
                return family;

        // SystemFonts.Families.FirstOrDefault() returns a *default* FontFamily struct
        // (not null) when no fonts are installed -- e.g. inside a minimal container.
        // Calling CreateFont on that default throws "Cannot use the default value type
        // instance to create a font" and fails the whole build. Only return a family
        // when one genuinely exists, so callers can skip card generation instead.
        var first = SystemFonts.Families.FirstOrDefault();
        if (first != default)
        {
            _log.LogInformation("social: using fallback system font '{Font}'", first.Name);
            return first;
        }

        return null;
    }
}

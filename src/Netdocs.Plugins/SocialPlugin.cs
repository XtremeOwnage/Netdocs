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
            using var image = RenderCard(title, site.Config.SiteName, description, fonts.Value, background, logo, pageImage);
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

    private Image<Rgba32> RenderCard(string title, string siteName, string description,
        CardFonts fonts, Image? background, Image? logo, Image? pageImage)
    {
        var o = _options;
        var image = new Image<Rgba32>(o.Width, o.Height);
        var pad = o.Padding;
        var left = pad + o.AccentWidth;
        var panelWidth = pageImage is null ? 0 : (int)(o.Width * 0.4f);
        var textWidth = o.Width - panelWidth - left - pad;

        image.Mutate(ctx =>
        {
            ctx.Fill(o.BackgroundColor);
            if (o.Gradient)
            {
                var dark = Mix(o.BackgroundColor, Color.Black, 0.45f);
                ctx.Fill(new LinearGradientBrush(new PointF(0, 0), new PointF(o.Width, o.Height),
                    GradientRepetitionMode.None,
                    new ColorStop(0, o.BackgroundColor), new ColorStop(1, dark)));
            }

            if (background is not null)
            {
                using var scaled = background.Clone(c => c.Resize(new ResizeOptions
                {
                    Size = new Size(o.Width, o.Height),
                    Mode = ResizeMode.Crop,
                }));
                ctx.DrawImage(scaled, 1f);
                if (o.BackgroundOverlay > 0)
                    ctx.Fill(o.BackgroundColor.WithAlpha(o.BackgroundOverlay));
            }

            if (pageImage is not null)
            {
                using var scaled = pageImage.Clone(c => c.Resize(new ResizeOptions
                {
                    Size = new Size(panelWidth, o.Height),
                    Mode = ResizeMode.Crop,
                }));
                using var panel = scaled.CloneAs<Rgba32>();
                FadeLeftEdge(panel, (int)Math.Min(panelWidth / 2f, o.Width * 0.12f));
                ctx.DrawImage(panel, new Point(o.Width - panelWidth, 0), 1f);
            }

            if (o.AccentWidth > 0)
                ctx.Fill(o.AccentColor, new RectangularPolygon(0, 0, o.AccentWidth, o.Height));

            // Header: logo and site name.
            var headerHeight = 0f;
            var headerX = (float)left;
            if (logo is not null)
            {
                using var scaled = logo.Clone(c => c.Resize(new ResizeOptions
                {
                    Size = new Size(o.LogoSize, o.LogoSize),
                    Mode = ResizeMode.Max,
                }));
                ctx.DrawImage(scaled, new Point(left, pad), 1f);
                headerHeight = scaled.Height;
                headerX += scaled.Width + o.SiteNameFontSize * 0.7f;
            }

            if (siteName.Length > 0)
            {
                var nameSize = TextMeasurer.MeasureSize(siteName, new TextOptions(fonts.SiteName));
                var nameY = pad + Math.Max(0, (headerHeight - nameSize.Height) / 2);
                var nameOptions = new RichTextOptions(fonts.SiteName)
                {
                    Origin = new PointF(headerX, nameY),
                    WrappingLength = o.Width - panelWidth - pad - headerX,
                };
                ctx.DrawText(nameOptions, FitLines(siteName, nameOptions, 1), o.TitleColor.WithAlpha(0.9f));
                headerHeight = Math.Max(headerHeight, nameSize.Height);
            }

            // Footer: site host.
            var footerTop = (float)(o.Height - pad);
            if (o.ShowUrl && SiteHost(_siteUrl) is { } host)
            {
                var urlOptions = new RichTextOptions(fonts.Url)
                {
                    Origin = new PointF(left, o.Height - pad),
                    VerticalAlignment = VerticalAlignment.Bottom,
                };
                ctx.DrawText(urlOptions, host, o.DescriptionColor);
                footerTop -= TextMeasurer.MeasureSize(host, new TextOptions(fonts.Url)).Height;
            }

            // Body: accent rule, title, description, centred between header and footer.
            var gap = o.Height * 0.06f;
            var bodyTop = pad + headerHeight + gap;
            var bodyBottom = footerTop - gap;
            var ruleHeight = o.AccentWidth > 0 ? 0f : 6f;
            var ruleGap = ruleHeight > 0 ? o.TitleFontSize * 0.45f : 0f;
            var descGap = o.DescriptionFontSize * 0.35f;

            var desc = Truncate(description, o.DescriptionLength);
            RichTextOptions? descOptions = null;
            var descHeight = 0f;
            if (desc.Length > 0)
            {
                descOptions = new RichTextOptions(fonts.Description) { WrappingLength = textWidth, LineSpacing = 1.25f };
                desc = FitLines(desc, descOptions, o.DescriptionMaxLines);
                descHeight = BlockHeight(desc, descOptions);
            }

            var available = bodyBottom - bodyTop - ruleHeight - ruleGap - (descHeight > 0 ? descGap + descHeight : 0);
            var (titleOptions, titleText) = FitTitle(title, fonts.Family, textWidth, available);
            var titleHeight = BlockHeight(titleText, titleOptions);

            var total = ruleHeight + ruleGap + titleHeight + (descHeight > 0 ? descGap + descHeight : 0);
            var y = bodyTop + Math.Max(0, (bodyBottom - bodyTop - total) / 2);

            if (ruleHeight > 0)
            {
                ctx.Fill(o.AccentColor, new RectangularPolygon(left, y, o.TitleFontSize * 1.2f, ruleHeight));
                y += ruleHeight + ruleGap;
            }

            titleOptions.Origin = new PointF(left, y);
            ctx.DrawText(titleOptions, titleText, o.TitleColor);
            y += titleHeight;

            if (descOptions is not null)
            {
                descOptions.Origin = new PointF(left, y + descGap);
                ctx.DrawText(descOptions, desc, o.DescriptionColor);
            }
        });

        return image;
    }

    /// <summary>Largest title size, stepping down to <see cref="SocialCardOptions.TitleMinFontSize"/>,
    /// that fits the line limit and the space left; truncated with an ellipsis if none does.</summary>
    private (RichTextOptions Options, string Text) FitTitle(string title, FontFamily family, float width, float height)
    {
        var o = _options;
        RichTextOptions? last = null;
        for (var size = o.TitleFontSize; size >= o.TitleMinFontSize; size -= 2)
        {
            last = new RichTextOptions(family.CreateFont(size, FontStyle.Bold)) { WrappingLength = width, LineSpacing = 1.1f };
            if (TextMeasurer.CountLines(title, last) <= o.TitleMaxLines && BlockHeight(title, last) <= height)
                return (last, title);
        }

        last ??= new RichTextOptions(family.CreateFont(o.TitleMinFontSize, FontStyle.Bold)) { WrappingLength = width, LineSpacing = 1.1f };
        return (last, FitLines(title, last, o.TitleMaxLines));
    }

    /// <summary>Height of the wrapped text as line boxes, so spacing does not depend on which glyphs it holds.</summary>
    private static float BlockHeight(string text, TextOptions options) =>
        TextMeasurer.CountLines(text, options) * options.Font.Size * options.LineSpacing * 1.2f;

    /// <summary>Cuts <paramref name="text"/> at a word boundary so it wraps to at most
    /// <paramref name="maxLines"/> lines, adding an ellipsis when cut.</summary>
    private static string FitLines(string text, TextOptions options, int maxLines)
    {
        if (TextMeasurer.CountLines(text, options) <= maxLines) return text;

        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int lo = 0, hi = words.Length - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (TextMeasurer.CountLines(Join(words, mid), options) <= maxLines) lo = mid;
            else hi = mid - 1;
        }

        if (lo > 0) return Join(words, lo);

        // A single word too long for the line: cut by characters.
        var word = words.Length > 0 ? words[0] : text;
        for (var n = word.Length - 1; n > 0; n--)
            if (TextMeasurer.CountLines(word[..n] + "…", options) <= maxLines)
                return word[..n] + "…";
        return "…";
    }

    private static string Join(string[] words, int count) =>
        string.Join(' ', words, 0, count).TrimEnd(',', '.', ';', ':', '-', ' ') + "…";

    private static string? SiteHost(string? siteUrl) =>
        Uri.TryCreate(siteUrl, UriKind.Absolute, out var uri) && uri.Host.Length > 0
            ? (uri.AbsolutePath.Trim('/') is { Length: > 0 } path ? $"{uri.Host}/{path}" : uri.Host)
            : null;

    /// <summary>Ramps alpha from 0 to opaque across the first <paramref name="width"/> columns.</summary>
    private static void FadeLeftEdge(Image<Rgba32> image, int width)
    {
        if (width <= 0) return;
        image.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < Math.Min(width, row.Length); x++)
                {
                    var t = (float)x / width;
                    row[x].A = (byte)(row[x].A * t * t * (3 - 2 * t));
                }
            }
        });
    }

    private static Color Mix(Color a, Color b, float amount)
    {
        var x = a.ToPixel<Rgba32>();
        var y = b.ToPixel<Rgba32>();
        byte Lerp(byte p, byte q) => (byte)Math.Round(p + (q - p) * amount);
        return Color.FromRgba(Lerp(x.R, y.R), Lerp(x.G, y.G), Lerp(x.B, y.B), x.A);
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

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max].TrimEnd() + "…";

    private readonly record struct CardFonts(FontFamily Family, Font Description, Font SiteName, Font Url);

    private CardFonts? LoadFonts()
    {
        var family = ResolveFontFamily();
        if (family is null) return null;

        return new CardFonts(
            family.Value,
            family.Value.CreateFont(_options.DescriptionFontSize, FontStyle.Regular),
            family.Value.CreateFont(_options.SiteNameFontSize, FontStyle.Bold),
            family.Value.CreateFont(_options.SiteNameFontSize * 0.85f, FontStyle.Regular));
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

using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Scriban;
using Scriban.Parsing;
using Scriban.Runtime;
using SixLabors.Fonts;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Drawing.Processing;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using YamlDotNet.Serialization;
using EllipsePolygon = SixLabors.ImageSharp.Drawing.EllipsePolygon;
using RectangularPolygon = SixLabors.ImageSharp.Drawing.RectangularPolygon;

namespace Netdocs.Plugins;

/// <summary>
/// A social card layout: an ordered list of layers (<c>rect</c>, <c>image</c>, <c>text</c>) read
/// from YAML or JSON. Numeric, color and <c>when</c> fields accept Scriban expressions over the
/// card variables; <c>text</c> content is a Scriban template.
/// </summary>
public sealed class SocialCardLayout
{
    public const string BuiltInResource = "theme/templates/partials/social/default.yml";

    public required IReadOnlyList<IReadOnlyDictionary<string, object?>> Layers { get; init; }

    public string Source { get; init; } = "";

    /// <summary>Parses layout text. Throws <see cref="FormatException"/> on an invalid layout.</summary>
    public static SocialCardLayout Parse(string text, string source)
    {
        object? root;
        try
        {
            root = new DeserializerBuilder().Build().Deserialize<object>(text);
        }
        catch (YamlDotNet.Core.YamlException ex)
        {
            throw new FormatException($"{source}: {ex.Message}", ex);
        }

        if (Normalize(root) is not Dictionary<string, object?> map
            || map.GetValueOrDefault("layers") is not List<object?> list)
            throw new FormatException($"{source}: expected a 'layers' list");

        var layers = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var item in list)
        {
            if (item is not Dictionary<string, object?> layer || layer.GetValueOrDefault("type") is not string type)
                throw new FormatException($"{source}: every layer needs a 'type'");
            if (type is not ("rect" or "image" or "text"))
                throw new FormatException($"{source}: unknown layer type '{type}'");
            layers.Add(layer);
        }

        return new SocialCardLayout { Layers = layers, Source = source };
    }

    /// <summary>The layout shipped with the theme.</summary>
    public static SocialCardLayout BuiltIn()
    {
        using var stream = typeof(Netdocs.Core.ThemePaths).Assembly.GetManifestResourceStream(BuiltInResource)
            ?? throw new InvalidOperationException($"missing resource {BuiltInResource}");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd(), "built-in default");
    }

    private static object? Normalize(object? value) => value switch
    {
        IDictionary<object, object> map => map.ToDictionary(
            kv => kv.Key.ToString() ?? "", kv => Normalize(kv.Value), StringComparer.OrdinalIgnoreCase),
        IList<object> list => list.Select(Normalize).ToList(),
        _ => value,
    };
}

/// <summary>Inputs for one card.</summary>
public sealed record SocialCardData(
    string Title,
    string Description,
    string SiteName,
    string? SiteUrl,
    IReadOnlyDictionary<string, object?> FrontMatter,
    Image? PageImage,
    Image? BackgroundImage,
    Image? Logo);

/// <summary>Draws a <see cref="SocialCardLayout"/>.</summary>
public sealed class SocialCardRenderer(SocialCardOptions options, FontFamily family, ILogger log, string projectRoot)
{
    private static readonly ConcurrentDictionary<string, Template> Expressions = new();
    private static readonly ConcurrentDictionary<string, Template> Templates = new();
    private readonly ConcurrentDictionary<string, Image?> _files = new();
    private readonly ConcurrentDictionary<string, bool> _warned = new();

    public Image<Rgba32> Render(SocialCardLayout layout, SocialCardData data)
    {
        var o = options;
        var image = new Image<Rgba32>(o.Width, o.Height);
        var bounds = new Dictionary<string, RectangleF>(StringComparer.OrdinalIgnoreCase);
        var context = CreateContext(data, bounds);

        image.Mutate(ctx =>
        {
            for (var i = 0; i < layout.Layers.Count; i++)
            {
                var layer = layout.Layers[i];
                var name = layer.GetValueOrDefault("id") as string ?? $"layer {i + 1}";
                try
                {
                    if (layer.ContainsKey("when") && !Truthy(Eval(layer["when"], context)))
                        continue;

                    var drawn = (string)layer["type"]! switch
                    {
                        "rect" => DrawRect(ctx, layer, context),
                        "image" => DrawImage(ctx, layer, context, data),
                        _ => DrawText(ctx, layer, context),
                    };
                    if (drawn is { } r && layer.GetValueOrDefault("id") is string id)
                        bounds[id] = r;
                }
                catch (Exception ex) when (ex is FormatException or InvalidCastException or Scriban.Syntax.ScriptRuntimeException)
                {
                    Warn($"{layout.Source} {name}", ex.Message);
                }
            }
        });

        return image;
    }

    private TemplateContext CreateContext(SocialCardData data, Dictionary<string, RectangleF> bounds)
    {
        var o = options;
        var vars = new ScriptObject
        {
            ["width"] = o.Width,
            ["height"] = o.Height,
            ["padding"] = o.Padding,
            ["accent_width"] = o.AccentWidth,
            ["left"] = o.Padding + o.AccentWidth,
            ["title_font_size"] = o.TitleFontSize,
            ["title_min_font_size"] = o.TitleMinFontSize,
            ["title_max_lines"] = o.TitleMaxLines,
            ["description_font_size"] = o.DescriptionFontSize,
            ["description_max_lines"] = o.DescriptionMaxLines,
            ["description_length"] = o.DescriptionLength,
            ["site_name_font_size"] = o.SiteNameFontSize,
            ["logo_size"] = o.LogoSize,
            ["background_overlay"] = o.BackgroundOverlay,
            ["gradient"] = o.Gradient,
            ["background"] = Hex(o.BackgroundColor),
            ["background_dark"] = Hex(Mix(o.BackgroundColor, Color.Black, 0.45f)),
            ["accent"] = Hex(o.AccentColor),
            ["title_color"] = Hex(o.TitleColor),
            ["description_color"] = Hex(o.DescriptionColor),
            ["site_name_color"] = Hex(o.SiteNameColor),
            ["url_color"] = Hex(o.UrlColor),
            ["logo_background"] = o.LogoBackground is { } lb ? Hex(lb) : "none",
            ["title"] = data.Title,
            ["description"] = Truncate(data.Description, o.DescriptionLength),
            ["site_name"] = data.SiteName,
            ["site_url"] = data.SiteUrl ?? "",
            ["url"] = SiteHost(data.SiteUrl) ?? "",
            ["has_page_image"] = data.PageImage is not null,
            ["has_background_image"] = data.BackgroundImage is not null,
            ["has_logo"] = data.Logo is not null,
            ["has_description"] = data.Description.Length > 0,
            ["has_url"] = o.ShowUrl && SiteHost(data.SiteUrl) is not null,
        };

        var page = new ScriptObject();
        foreach (var (key, value) in data.FrontMatter) page[key] = value;
        vars["page"] = page;

        vars.Import("iif", new Func<object?, object?, object?, object?>((c, a, b) => Truthy(c) ? a : b));
        vars.Import("bottom", new Func<string, double>(id => bounds.TryGetValue(id, out var r) ? r.Bottom : 0));
        vars.Import("right", new Func<string, double>(id => bounds.TryGetValue(id, out var r) ? r.Right : 0));
        vars.Import("top", new Func<string, double>(id => bounds.TryGetValue(id, out var r) ? r.Top : 0));
        vars.Import("drawn", new Func<string, bool>(bounds.ContainsKey));

        var context = new TemplateContext();
        context.PushGlobal(vars);
        return context;
    }

    // ------------------------------------------------------------------ layers

    private RectangleF? DrawRect(IImageProcessingContext ctx, IReadOnlyDictionary<string, object?> layer, TemplateContext c)
    {
        var box = Box(layer, c);
        var opacity = Num(layer, "opacity", c, 1);
        var radius = Num(layer, "radius", c, 0);
        var shape = radius > 0
            ? RoundedRect(box, radius)
            : new RectangularPolygon(box.X, box.Y, box.Width, box.Height);

        if (layer.GetValueOrDefault("gradient") is Dictionary<string, object?> g)
        {
            var from = ColorField(g, "from", c) ?? Color.Black;
            var to = ColorField(g, "to", c) ?? Color.Transparent;
            from = from.WithAlpha((float)Num(g, "from_opacity", c, 1));
            to = to.WithAlpha((float)Num(g, "to_opacity", c, 1));
            var (start, end) = (g.GetValueOrDefault("direction") as string ?? "horizontal") switch
            {
                "vertical" => (new PointF(box.X, box.Y), new PointF(box.X, box.Bottom)),
                "diagonal" => (new PointF(box.X, box.Y), new PointF(box.Right, box.Bottom)),
                _ => (new PointF(box.X, box.Y), new PointF(box.Right, box.Y)),
            };
            ctx.Fill(new LinearGradientBrush(start, end, GradientRepetitionMode.None,
                new ColorStop(0, from), new ColorStop(1, to)), shape);
        }
        else
        {
            var color = ColorField(layer, "color", c) ?? Color.Black;
            ctx.Fill(color.WithAlpha((float)opacity), shape);
        }
        return box;
    }

    private RectangleF? DrawImage(IImageProcessingContext ctx, IReadOnlyDictionary<string, object?> layer, TemplateContext c, SocialCardData data)
    {
        var source = layer.GetValueOrDefault("source") as string ?? "";
        var picture = source switch
        {
            "page_image" => data.PageImage,
            "background_image" => data.BackgroundImage,
            "logo" => data.Logo,
            _ => LoadFile(source),
        };
        if (picture is null) return null;

        var box = Box(layer, c);
        var w = Math.Max(1, (int)Math.Round(box.Width));
        var h = Math.Max(1, (int)Math.Round(box.Height));
        var opacity = (float)Num(layer, "opacity", c, 1);
        var circle = ColorField(layer, "circle", c);
        var fit = layer.GetValueOrDefault("fit") as string ?? "cover";

        if (circle is { } fill)
        {
            ctx.Fill(fill, new EllipsePolygon(box.X + box.Width / 2, box.Y + box.Height / 2, Math.Min(box.Width, box.Height) / 2));
            w = (int)(w * 0.78f);
            h = (int)(h * 0.78f);
            fit = "contain";
        }

        using var scaled = picture.CloneAs<Rgba32>();
        scaled.Mutate(p => p.Resize(new ResizeOptions
        {
            Size = new Size(w, h),
            Mode = fit == "contain" ? ResizeMode.Max : ResizeMode.Crop,
        }));

        var radius = Num(layer, "radius", c, 0);
        if (radius > 0)
            scaled.Mutate(p => p.SetGraphicsOptions(new GraphicsOptions { AlphaCompositionMode = PixelAlphaCompositionMode.DestIn })
                .Fill(Color.Black, RoundedRect(new RectangleF(0, 0, scaled.Width, scaled.Height), radius)));

        var x = box.X + (box.Width - scaled.Width) / 2;
        var y = box.Y + (box.Height - scaled.Height) / 2;
        ctx.DrawImage(scaled, new Point((int)Math.Round(x), (int)Math.Round(y)), opacity);
        return box;
    }

    private RectangleF? DrawText(IImageProcessingContext ctx, IReadOnlyDictionary<string, object?> layer, TemplateContext c)
    {
        var content = Render(layer.GetValueOrDefault("content") as string ?? "", c).Trim();
        if (content.Length == 0) return null;

        var x = (float)Num(layer, "x", c, 0);
        var y = (float)Num(layer, "y", c, 0);
        var width = (float)Num(layer, "width", c, options.Width - x);
        var maxHeight = Num(layer, "max_height", c, double.MaxValue);
        var size = (float)Num(layer, "size", c, 32);
        var minSize = (float)Math.Min(size, Num(layer, "min_size", c, size));
        var maxLines = (int)Num(layer, "max_lines", c, 1);
        var lineHeight = (float)Num(layer, "line_height", c, 1.2);
        var style = (layer.GetValueOrDefault("weight") as string ?? "regular") == "bold" ? FontStyle.Bold : FontStyle.Regular;
        var color = (ColorField(layer, "color", c) ?? Color.White).WithAlpha((float)Num(layer, "opacity", c, 1));
        var align = (layer.GetValueOrDefault("align") as string) switch
        {
            "center" => HorizontalAlignment.Center,
            "right" => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Left,
        };

        RichTextOptions? text = null;
        var fitted = content;
        for (var s = size; s >= minSize; s -= 2)
        {
            text = TextOptions(s);
            if (TextMeasurer.CountLines(content, text) <= maxLines && BlockHeight(content, text) <= maxHeight)
                break;
            text = null;
        }
        if (text is null)
        {
            text = TextOptions(minSize);
            fitted = FitLines(content, text, maxLines);
        }

        var height = BlockHeight(fitted, text);
        if ((layer.GetValueOrDefault("anchor") as string) == "bottom") y -= height;

        text.Origin = new PointF(align switch
        {
            HorizontalAlignment.Center => x + width / 2,
            HorizontalAlignment.Right => x + width,
            _ => x,
        }, y);
        ctx.DrawText(text, fitted, color);

        var measured = TextMeasurer.MeasureSize(fitted, text).Width;
        var left = align switch
        {
            HorizontalAlignment.Center => x + (width - measured) / 2,
            HorizontalAlignment.Right => x + width - measured,
            _ => x,
        };
        return new RectangleF(left, y, measured, height);

        RichTextOptions TextOptions(float s) => new(family.CreateFont(s, style))
        {
            WrappingLength = width,
            LineSpacing = lineHeight,
            HorizontalAlignment = align,
            TextAlignment = align switch
            {
                HorizontalAlignment.Center => TextAlignment.Center,
                HorizontalAlignment.Right => TextAlignment.End,
                _ => TextAlignment.Start,
            },
        };
    }

    // ------------------------------------------------------------------ values

    private RectangleF Box(IReadOnlyDictionary<string, object?> layer, TemplateContext c)
    {
        var x = Num(layer, "x", c, 0);
        var y = Num(layer, "y", c, 0);
        var size = layer.ContainsKey("size") ? Num(layer, "size", c, 0) : (double?)null;
        var w = Num(layer, "width", c, size ?? options.Width - x);
        var h = Num(layer, "height", c, size ?? options.Height - y);
        return new RectangleF((float)x, (float)y, (float)Math.Max(0, w), (float)Math.Max(0, h));
    }

    private static double Num(IReadOnlyDictionary<string, object?> layer, string key, TemplateContext c, double fallback)
    {
        if (!layer.TryGetValue(key, out var raw) || raw is null) return fallback;
        if (raw is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var literal))
            return literal;
        var value = Eval(raw, c);
        return value switch
        {
            null => fallback,
            IConvertible conv => conv.ToDouble(CultureInfo.InvariantCulture),
            _ => throw new FormatException($"'{key}' is not a number"),
        };
    }

    private static Color? ColorField(IReadOnlyDictionary<string, object?> layer, string key, TemplateContext c)
    {
        if (layer.GetValueOrDefault(key) is not string raw || raw.Trim().Length == 0) return null;
        var text = raw.Trim();
        if (!Color.TryParse(text, out _) && MaterialColors.ByName(text) is null)
            text = Eval(text, c)?.ToString() ?? "";
        if (text is "none" or "transparent" or "") return null;
        if (Color.TryParse(text, out var parsed)) return parsed;
        return MaterialColors.ByName(text) ?? throw new FormatException($"'{key}': '{raw}' is not a color");
    }

    private static object? Eval(object? raw, TemplateContext c)
    {
        if (raw is not string expr) return raw;
        var template = Expressions.GetOrAdd(expr, e =>
        {
            var t = Template.Parse(e, lexerOptions: new LexerOptions { Mode = ScriptMode.ScriptOnly });
            if (t.HasErrors) throw new FormatException($"'{e}': {string.Join("; ", t.Messages)}");
            return t;
        });
        return template.Evaluate(c);
    }

    private static string Render(string text, TemplateContext c)
    {
        var template = Templates.GetOrAdd(text, t =>
        {
            var parsed = Template.Parse(t);
            if (parsed.HasErrors) throw new FormatException($"'{t}': {string.Join("; ", parsed.Messages)}");
            return parsed;
        });
        return template.Render(c);
    }

    private static bool Truthy(object? value) => value switch
    {
        null => false,
        bool b => b,
        string s => s.Length > 0 && s != "false",
        IConvertible n => n.ToDouble(CultureInfo.InvariantCulture) != 0,
        _ => true,
    };

    private Image? LoadFile(string path)
    {
        if (path.Length == 0) return null;
        return _files.GetOrAdd(path, p =>
        {
            var full = Path.IsPathRooted(p) ? p : Path.Combine(projectRoot, p);
            try
            {
                return Image.Load(full);
            }
            catch (Exception ex) when (ex is IOException or UnknownImageFormatException or InvalidImageContentException or NotSupportedException)
            {
                Warn("image", $"could not load '{p}' ({ex.Message})");
                return null;
            }
        });
    }

    private void Warn(string where, string message)
    {
        if (_warned.TryAdd(where + message, true))
            log.LogWarning("social: {Where}: {Message}", where, message);
    }

    // ------------------------------------------------------------------ helpers

    private static SixLabors.ImageSharp.Drawing.IPath RoundedRect(RectangleF r, double radius)
    {
        var rad = (float)Math.Min(radius, Math.Min(r.Width, r.Height) / 2);
        var builder = new SixLabors.ImageSharp.Drawing.PathBuilder();
        builder.AddArc(new PointF(r.Left + rad, r.Top + rad), rad, rad, 0, 180, 90);
        builder.AddArc(new PointF(r.Right - rad, r.Top + rad), rad, rad, 0, 270, 90);
        builder.AddArc(new PointF(r.Right - rad, r.Bottom - rad), rad, rad, 0, 0, 90);
        builder.AddArc(new PointF(r.Left + rad, r.Bottom - rad), rad, rad, 0, 90, 90);
        builder.CloseFigure();
        return builder.Build();
    }

    /// <summary>Height of the wrapped text as line boxes, so spacing does not depend on which glyphs it holds.</summary>
    internal static float BlockHeight(string text, TextOptions options) =>
        TextMeasurer.CountLines(text, options) * options.Font.Size * options.LineSpacing * 1.2f;

    /// <summary>Cuts <paramref name="text"/> at a word boundary so it wraps to at most
    /// <paramref name="maxLines"/> lines, adding an ellipsis when cut.</summary>
    internal static string FitLines(string text, TextOptions options, int maxLines)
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

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max].TrimEnd() + "…";

    internal static string? SiteHost(string? siteUrl) =>
        Uri.TryCreate(siteUrl, UriKind.Absolute, out var uri) && uri.Host.Length > 0
            ? (uri.AbsolutePath.Trim('/') is { Length: > 0 } path ? $"{uri.Host}/{path}" : uri.Host)
            : null;

    private static string Hex(Color color) => "#" + color.ToHex()[..6].ToLowerInvariant();

    private static Color Mix(Color a, Color b, float amount)
    {
        var x = a.ToPixel<Rgba32>();
        var y = b.ToPixel<Rgba32>();
        byte Lerp(byte p, byte q) => (byte)Math.Round(p + (q - p) * amount);
        return Color.FromRgba(Lerp(x.R, y.R), Lerp(x.G, y.G), Lerp(x.B, y.B), x.A);
    }
}

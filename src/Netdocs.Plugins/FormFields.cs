using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Netdocs.Plugins;

/// <summary>A form control a fenced-block plugin renders.</summary>
internal enum FieldControl { Number, Range, Select, Radio, Text, TextArea, Checkbox, Password }

internal sealed record FormOption(string Value, string Label);

/// <summary>One input of a <c>calc</c> or <c>template</c> form.</summary>
internal sealed record FormField(string Name, string Label, FieldControl Control)
{
    public string Default { get; init; } = "";
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }
    /// <summary>Emit <c>step="any"</c> when no step is set, so decimals are valid.</summary>
    public bool AnyStep { get; init; }
    public IReadOnlyList<FormOption> Options { get; init; } = [];
    public bool Required { get; init; }
    public int? MinLength { get; init; }
    public int? MaxLength { get; init; }
    public string? Pattern { get; init; }
    public string? Help { get; init; }
    public string? Placeholder { get; init; }
    /// <summary>Expression that decides whether the field shows (template forms).</summary>
    public string? ShowIf { get; init; }
    /// <summary>Length of the random value the Generate button fills in (password fields).</summary>
    public int? Generate { get; init; }
}

/// <summary>Class prefix and data attributes a plugin's form uses.</summary>
internal sealed record FieldStyle(string Prefix, string VarAttribute, string? MirrorAttribute);

/// <summary>
/// Reading and rendering of form inputs, shared by <see cref="CalculatorPlugin"/> and
/// <see cref="TemplatePlugin"/>.
/// </summary>
internal static partial class FormFields
{
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex Identifier();

    public static bool IsIdentifier(string? name) => name is not null && Identifier().IsMatch(name);

    public static string? Str(IReadOnlyDictionary<string, object?> map, string key) =>
        map.TryGetValue(key, out var v) && v is not null ? ScalarString(v) : null;

    public static double? Dbl(IReadOnlyDictionary<string, object?> map, string key)
    {
        if (!map.TryGetValue(key, out var v) || v is null) return null;
        return double.TryParse(ScalarString(v), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    public static int? Int(IReadOnlyDictionary<string, object?> map, string key) =>
        Dbl(map, key) is { } d && d >= 0 && d <= int.MaxValue ? (int)d : null;

    public static bool Bool(IReadOnlyDictionary<string, object?> map, string key) =>
        map.TryGetValue(key, out var v) && v is true or "true" or "yes";

    public static string ScalarString(object v) => v switch
    {
        double d => d.ToString(CultureInfo.InvariantCulture),
        float f => f.ToString(CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        IFormattable fmt => fmt.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? "",
    };

    public static string Num(double d) => d.ToString(CultureInfo.InvariantCulture);

    public static string Esc(string? s) => System.Net.WebUtility.HtmlEncode(s ?? "");

    /// <summary>Reads <c>options</c>: strings, or maps with <c>value</c> and <c>label</c>.</summary>
    public static List<FormOption> ReadOptions(IReadOnlyDictionary<string, object?> map)
    {
        var opts = new List<FormOption>();
        if (!map.TryGetValue("options", out var raw) || raw is not IEnumerable<object?> items || raw is string) return opts;
        foreach (var item in items)
        {
            switch (item)
            {
                case IReadOnlyDictionary<string, object?> om:
                    var v = Str(om, "value") ?? Str(om, "label");
                    if (v is null) break;
                    opts.Add(new FormOption(v, Str(om, "label") ?? v));
                    break;
                case { } scalar:
                    var s = ScalarString(scalar);
                    opts.Add(new FormOption(s, s));
                    break;
            }
        }
        return opts;
    }

    /// <summary>Writes a labelled field: the control, an optional help line and, for template
    /// forms, an empty error slot the script fills.</summary>
    public static void Render(StringBuilder sb, FormField f, string id, FieldStyle style, bool errorSlot = false)
    {
        var p = style.Prefix;
        sb.Append("<div class=\"").Append(p).Append("__field");
        if (f.Control == FieldControl.Checkbox) sb.Append(' ').Append(p).Append("__field--check");
        sb.Append('"');
        if (!string.IsNullOrEmpty(f.ShowIf)) sb.Append(" data-tpl-show=\"").Append(Esc(f.ShowIf)).Append('"');
        sb.Append('>');

        if (f.Control == FieldControl.Radio)
        {
            sb.Append("<span class=\"").Append(p).Append("__label\" id=\"").Append(id).Append("-label\">").Append(Esc(f.Label)).Append("</span>");
            sb.Append("<div class=\"").Append(p).Append("__radios\" role=\"radiogroup\" aria-labelledby=\"").Append(id).Append("-label\">");
            var i = 0;
            foreach (var opt in f.Options)
            {
                var optId = id + "-" + i++;
                sb.Append("<label for=\"").Append(optId).Append("\"><input id=\"").Append(optId).Append("\" type=\"radio\" name=\"").Append(id).Append('"');
                sb.Append(' ').Append(style.VarAttribute).Append("=\"").Append(Esc(f.Name)).Append('"');
                sb.Append(" value=\"").Append(Esc(opt.Value)).Append('"');
                if (opt.Value == f.Default) sb.Append(" checked");
                sb.Append("> ").Append(Esc(opt.Label)).Append("</label>");
            }
            sb.Append("</div>");
        }
        else if (f.Control == FieldControl.Checkbox)
        {
            sb.Append("<label for=\"").Append(id).Append("\"><input id=\"").Append(id).Append("\" type=\"checkbox\"");
            sb.Append(' ').Append(style.VarAttribute).Append("=\"").Append(Esc(f.Name)).Append('"');
            if (f.Default is "true" or "yes" or "1") sb.Append(" checked");
            sb.Append("> ").Append(Esc(f.Label)).Append("</label>");
        }
        else
        {
            sb.Append("<label for=\"").Append(id).Append("\">").Append(Esc(f.Label));
            if (f.Required && errorSlot) sb.Append("<span class=\"").Append(p).Append("__required\" aria-hidden=\"true\"> *</span>");
            sb.Append("</label>");
            switch (f.Control)
            {
                case FieldControl.Select:
                    sb.Append("<select id=\"").Append(id).Append("\" ").Append(style.VarAttribute).Append("=\"").Append(Esc(f.Name)).Append('"');
                    if (f.Required) sb.Append(" required");
                    sb.Append('>');
                    foreach (var opt in f.Options)
                    {
                        sb.Append("<option value=\"").Append(Esc(opt.Value)).Append('"');
                        if (opt.Value == f.Default) sb.Append(" selected");
                        sb.Append('>').Append(Esc(opt.Label)).Append("</option>");
                    }
                    sb.Append("</select>");
                    break;
                case FieldControl.TextArea:
                    sb.Append("<textarea id=\"").Append(id).Append("\" ").Append(style.VarAttribute).Append("=\"").Append(Esc(f.Name)).Append("\" rows=\"4\"");
                    TextAttributes(sb, f);
                    sb.Append('>').Append(Esc(f.Default)).Append("</textarea>");
                    break;
                case FieldControl.Password:
                    sb.Append("<div class=\"").Append(p).Append("__secret\"><input id=\"").Append(id).Append("\" type=\"password\" autocomplete=\"new-password\"");
                    sb.Append(' ').Append(style.VarAttribute).Append("=\"").Append(Esc(f.Name)).Append('"');
                    TextAttributes(sb, f);
                    sb.Append(" value=\"").Append(Esc(f.Default)).Append("\">");
                    sb.Append("<button type=\"button\" class=\"").Append(p).Append("__small\" data-tpl-reveal title=\"Show or hide the value\">Show</button>");
                    if (f.Generate is { } length)
                        sb.Append("<button type=\"button\" class=\"").Append(p).Append("__small\" data-tpl-generate=\"").Append(length).Append("\" title=\"Fill in a random value\">Generate</button>");
                    sb.Append("</div>");
                    break;
                default:
                    var type = f.Control switch { FieldControl.Range => "range", FieldControl.Number => "number", _ => "text" };
                    sb.Append("<input id=\"").Append(id).Append("\" type=\"").Append(type).Append('"');
                    sb.Append(' ').Append(style.VarAttribute).Append("=\"").Append(Esc(f.Name)).Append('"');
                    if (f.Min is not null) sb.Append(" min=\"").Append(Num(f.Min.Value)).Append('"');
                    if (f.Max is not null) sb.Append(" max=\"").Append(Num(f.Max.Value)).Append('"');
                    if (f.Step is not null) sb.Append(" step=\"").Append(Num(f.Step.Value)).Append('"');
                    else if (f.AnyStep) sb.Append(" step=\"any\"");
                    if (f.Control == FieldControl.Text) TextAttributes(sb, f);
                    else if (f.Required) sb.Append(" required");
                    sb.Append(" value=\"").Append(Esc(f.Default)).Append("\">");
                    if (f.Control == FieldControl.Range && style.MirrorAttribute is not null)
                        sb.Append("<output class=\"").Append(p).Append("__range\" ").Append(style.MirrorAttribute).Append("=\"").Append(Esc(f.Name)).Append("\"></output>");
                    break;
            }
        }

        if (!string.IsNullOrEmpty(f.Help))
            sb.Append("<small class=\"").Append(p).Append("__help\">").Append(Esc(f.Help)).Append("</small>");
        if (errorSlot)
            sb.Append("<small class=\"").Append(p).Append("__error\" aria-live=\"polite\"></small>");
        sb.Append("</div>");
    }

    private static void TextAttributes(StringBuilder sb, FormField f)
    {
        if (f.Required) sb.Append(" required");
        if (f.MinLength is not null) sb.Append(" minlength=\"").Append(f.MinLength.Value).Append('"');
        if (f.MaxLength is not null) sb.Append(" maxlength=\"").Append(f.MaxLength.Value).Append('"');
        // Checked by the script, not the browser's `pattern` (which uses the `v` flag and rejects
        // classes such as [\w-_]).
        if (!string.IsNullOrEmpty(f.Pattern)) sb.Append(" data-pattern=\"").Append(Esc(f.Pattern)).Append('"');
        if (!string.IsNullOrEmpty(f.Placeholder)) sb.Append(" placeholder=\"").Append(Esc(f.Placeholder)).Append('"');
        sb.Append(" spellcheck=\"false\"");
    }
}

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Netdocs.Abstractions;
using Netdocs.Core.Configuration;

namespace Netdocs.Plugins;

/// <summary>
/// Turns a fenced <c>```template</c> block written in YAML into a form that renders a text
/// document (a Kubernetes manifest, a compose file, a script) from the form's values with
/// Nunjucks, in the browser. The output has copy, download and share-link buttons.
/// <para>
/// Inputs are rendered here with the same field code as <see cref="CalculatorPlugin"/>. The
/// templates and input types go to the page script as base64 JSON, so later preprocessors
/// (<c>macros</c> also expands <c>{{ }}</c>) do not touch them.
/// </para>
/// </summary>
public sealed partial class TemplatePlugin : IPlugin, IMarkdownPreprocessor, ICmsExtension
{
    private ILogger? _log;

    public string Name => "template";

    // Same slot as calculator and timeline: after snippets (10), before macros (25).
    public int Order => 15;

    internal const string NunjucksUrl = "https://cdn.jsdelivr.net/npm/nunjucks@3.2.4/browser/nunjucks.min.js";
    internal const string JsYamlUrl = "https://cdn.jsdelivr.net/npm/js-yaml@4.1.0/dist/js-yaml.mjs";

    private static readonly FieldStyle Style = new("nd-template", "data-tpl-var", "data-tpl-mirror");
    private static readonly FieldStyle RowStyle = new("nd-template", "data-tpl-field", "data-tpl-mirror");

    private static readonly string[] ScalarTypes = ["string", "text", "password", "int", "number", "bool", "select"];

    public void Configure(IPluginContext ctx)
    {
        _log = ctx.Logger;
        ctx.AddInlineScript(Resource("template.js")
            .Replace("%NUNJUCKS_URL%", NunjucksUrl, StringComparison.Ordinal)
            .Replace("%JSYAML_URL%", JsYamlUrl, StringComparison.Ordinal));
    }

    public Task<string> ProcessAsync(Page page, string markdown, SiteContext site, CancellationToken ct) =>
        Task.FromResult(FencedBlocks.Rewrite(markdown, "template", (body, index) => RenderBlock(body, page, site, index)));

    public CmsExtensionInfo GetCmsInfo() => new()
    {
        Label = "Template generator",
        Icon = "📄",
        Summary = "Forms that generate text files (manifests, configs, scripts) from ```template blocks.",
        DocsUrl = "https://xtremeownage.github.io/Netdocs/plugins/template/",
        Fences = ["template"],
        Blocks = [new CmsBlockTemplate("template", "Template generator (template plugin)", StarterBlock) { Group = "Code" }],
        EditorScript = Resource("template-editor.js"),
    };

    internal const string StarterBlock = """
        ```template
        title: Deployment
        inputs:
          - name: name
            label: Name
            type: string
            required: true
            maxlen: 63
            regex: "[a-z0-9]([-a-z0-9]*[a-z0-9])?"
            default: web
          - name: replicas
            label: Replicas
            type: int
            min: 1
            max: 10
            default: 2
        output:
          filename: "{{ name }}.yaml"
          language: yaml
        template: |
          apiVersion: apps/v1
          kind: Deployment
          metadata:
            name: {{ name }}
          spec:
            replicas: {{ replicas }}
        ```
        """;

    // --- Definition ----------------------------------------------------------------------------

    internal sealed record InputDef(FormField Field, string Type)
    {
        /// <summary>Row fields of a <c>group</c>, or the single item field of a <c>list</c>.</summary>
        public IReadOnlyList<InputDef> Fields { get; init; } = [];
        public object? RowDefaults { get; init; }
        public int? MinItems { get; init; }
        public int? MaxItems { get; init; }
        public string? AddLabel { get; init; }
    }

    internal sealed record OutputDef(string Filename, string Language, string Template, bool Validate);

    private string RenderBlock(string body, Page page, SiteContext site, int blockIndex)
    {
        object? tree;
        try
        {
            tree = YamlTree.Parse(body);
        }
        catch (Exception ex)
        {
            _log?.LogWarning("template: could not parse template block in {Page}: {Message}", page.RelativePath, ex.Message);
            return ErrorBox("Invalid template definition (YAML parse error).");
        }
        if (tree is not IReadOnlyDictionary<string, object?> map)
            return ErrorBox("A template block must be a YAML mapping with `inputs` and `template`.");

        var problems = new List<string>();
        var templateDir = Path.GetDirectoryName(Path.GetFullPath(page.SourcePath)) ?? Path.GetFullPath(site.Config.AbsoluteDocsDir);
        if (FormFields.Str(map, "definition_file") is { Length: > 0 } definitionFile)
        {
            var merged = LoadDefinition(definitionFile, map, templateDir, problems, site, out var definitionDir);
            if (merged is null) return Fail(problems, page);
            // Templates named in the definition file resolve next to it, unless the block sets its own.
            if (!map.ContainsKey("template") && !map.ContainsKey("template_file") && !map.ContainsKey("outputs"))
                templateDir = definitionDir;
            map = merged;
        }
        var inputs = ReadInputs(map, problems, page);
        var outputs = ReadOutputs(map, problems, page, site, templateDir);
        var vars = ReadVars(map, inputs, problems);
        var presets = ReadPresets(map, inputs, problems);
        if (outputs.Count == 0 && problems.Count == 0)
            problems.Add("A template block needs `template`, `template_file` or `outputs`.");
        if (problems.Count > 0) return Fail(problems, page);

        var title = FormFields.Str(map, "title");
        var id = FencedBlocks.ElementId("ndt", page.RelativePath, blockIndex, "form");
        var config = new
        {
            id = FormFields.Str(map, "id"),
            title,
            inputs = inputs.Select(ClientInput),
            vars = vars.Select(v => new { name = v.Name, template = v.Template }),
            presets = presets.Select(p => new { name = p.Name, values = p.Values }),
            zipName = FormFields.Str(map, "zip_name"),
            outputs = outputs.Select(o => new { filename = o.Filename, language = o.Language, template = o.Template, validate = o.Validate }),
        };
        var json = JsonSerializer.Serialize(config);

        var sb = new StringBuilder();
        var extraClass = string.Join(' ', (FormFields.Str(map, "class") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(c => CssClass().IsMatch(c)));
        sb.Append("<form class=\"nd-template").Append(extraClass.Length > 0 ? " " + extraClass : "").Append("\" id=\"").Append(id).Append("\" novalidate onsubmit=\"return false\" data-nd-template=\"")
            .Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(json))).Append("\">");
        if (!string.IsNullOrEmpty(title))
            sb.Append("<div class=\"nd-template__title\">").Append(FormFields.Esc(title)).Append("</div>");
        if (FormFields.Str(map, "description") is { Length: > 0 } description)
            sb.Append("<p class=\"nd-template__description\">").Append(FormFields.Esc(description)).Append("</p>");

        if (presets.Count > 0)
        {
            var presetId = FencedBlocks.ElementId("ndt", page.RelativePath, blockIndex, "__preset");
            sb.Append("<div class=\"nd-template__presets\"><label for=\"").Append(presetId).Append("\">Preset</label><select id=\"").Append(presetId).Append("\" data-tpl-preset>")
                .Append("<option value=\"\">Choose a preset…</option>");
            for (var i = 0; i < presets.Count; i++)
                sb.Append("<option value=\"").Append(i).Append("\">").Append(FormFields.Esc(presets[i].Name)).Append("</option>");
            sb.Append("</select></div>");
        }

        sb.Append("<div class=\"nd-template__inputs\">");
        foreach (var input in inputs)
        {
            var fieldId = FencedBlocks.ElementId("ndt", page.RelativePath, blockIndex, input.Field.Name);
            if (input.Type is "group" or "list") RenderGroup(sb, input, fieldId);
            else FormFields.Render(sb, input.Field, fieldId, Style, errorSlot: true);
        }
        sb.Append("</div>");

        sb.Append("<div class=\"nd-template__output\">");
        if (outputs.Count > 1)
        {
            sb.Append("<div class=\"nd-template__tabs\" role=\"tablist\">");
            for (var i = 0; i < outputs.Count; i++)
                sb.Append("<button type=\"button\" role=\"tab\" class=\"nd-template__tab\" data-tpl-tab=\"").Append(i).Append("\" aria-selected=\"")
                    .Append(i == 0 ? "true" : "false").Append("\"></button>");
            sb.Append("</div>");
        }
        sb.Append("<div class=\"nd-template__bar\"><code class=\"nd-template__filename\"></code><span class=\"nd-template__actions\">")
            .Append("<button type=\"button\" class=\"md-button nd-template__btn\" data-tpl-copy title=\"Copy to clipboard\">Copy</button>")
            .Append("<button type=\"button\" class=\"md-button nd-template__btn\" data-tpl-download title=\"Download this file\">Download</button>")
            .Append(outputs.Count > 1 ? "<button type=\"button\" class=\"md-button nd-template__btn\" data-tpl-zip title=\"Download every file as a zip\">Download all</button>" : "")
            .Append("<button type=\"button\" class=\"md-button nd-template__btn\" data-tpl-reroll hidden title=\"Make new random values\">New random values</button>")
            .Append("<button type=\"button\" class=\"md-button nd-template__btn\" data-tpl-link title=\"Copy a link to this form with the current values\">Copy link</button>")
            .Append("</span></div>");
        sb.Append("<div class=\"nd-template__status\" aria-live=\"polite\"></div>");
        sb.Append("<pre class=\"nd-template__pre\"><code class=\"nd-template__code\">Loading…</code></pre>");
        sb.Append("</div>");
        sb.Append("</form>");
        return sb.ToString();
    }

    private static object ClientInput(InputDef i) => new
    {
        name = i.Field.Name,
        type = i.Type,
        showIf = i.Field.ShowIf,
        fields = i.Fields.Count == 0 ? null : i.Fields.Select(f => new { name = f.Field.Name, type = f.Type, showIf = f.Field.ShowIf }),
        rows = i.RowDefaults,
        minItems = i.MinItems,
        maxItems = i.MaxItems,
    };

    private static void RenderGroup(StringBuilder sb, InputDef input, string id)
    {
        sb.Append("<fieldset class=\"nd-template__group\" data-tpl-group=\"").Append(FormFields.Esc(input.Field.Name)).Append("\" id=\"").Append(id).Append('"');
        if (!string.IsNullOrEmpty(input.Field.ShowIf)) sb.Append(" data-tpl-show=\"").Append(FormFields.Esc(input.Field.ShowIf)).Append('"');
        sb.Append('>');
        sb.Append("<legend>").Append(FormFields.Esc(input.Field.Label));
        if (input.MinItems > 0) sb.Append("<span class=\"nd-template__required\" aria-hidden=\"true\"> *</span>");
        sb.Append("</legend>");
        sb.Append("<div class=\"nd-template__rows\"></div>");
        sb.Append("<template><div class=\"nd-template__row\">");
        foreach (var f in input.Fields)
            FormFields.Render(sb, f.Field, id + "-__row__-" + f.Field.Name, RowStyle, errorSlot: true);
        sb.Append("<button type=\"button\" class=\"nd-template__remove\" data-tpl-remove title=\"Remove this row\" aria-label=\"Remove this row\">✕</button>");
        sb.Append("</div></template>");
        sb.Append("<button type=\"button\" class=\"md-button nd-template__btn nd-template__add\" data-tpl-add>")
            .Append(FormFields.Esc(input.AddLabel ?? "+ Add")).Append("</button>");
        if (!string.IsNullOrEmpty(input.Field.Help))
            sb.Append("<small class=\"nd-template__help\">").Append(FormFields.Esc(input.Field.Help)).Append("</small>");
        sb.Append("<small class=\"nd-template__error\" aria-live=\"polite\"></small>");
        sb.Append("</fieldset>");
    }

    private List<InputDef> ReadInputs(IReadOnlyDictionary<string, object?> map, List<string> problems, Page page)
    {
        var list = new List<InputDef>();
        if (!map.TryGetValue("inputs", out var raw) || raw is null) return list;
        if (raw is not IEnumerable<object?> items || raw is string)
        {
            problems.Add("`inputs` must be a list.");
            return list;
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item is not IReadOnlyDictionary<string, object?> im) continue;
            var input = ReadInput(im, problems, page, nested: false);
            if (input is null) continue;
            if (!names.Add(input.Field.Name))
            {
                problems.Add($"Input `{input.Field.Name}` is listed twice.");
                continue;
            }
            list.Add(input);
        }
        return list;
    }

    private InputDef? ReadInput(IReadOnlyDictionary<string, object?> im, List<string> problems, Page page, bool nested)
    {
        var name = FormFields.Str(im, "name");
        if (!FormFields.IsIdentifier(name))
        {
            problems.Add($"Input name `{name}` must be letters, digits and underscores, starting with a letter.");
            return null;
        }
        var options = FormFields.ReadOptions(im);
        var type = (FormFields.Str(im, "type") ?? (options.Count > 0 ? "select" : "string")).ToLowerInvariant();
        if (type == "integer") type = "int";
        if (type == "boolean") type = "bool";
        var allowed = nested ? ScalarTypes : [.. ScalarTypes, "list", "group"];
        if (!allowed.Contains(type))
        {
            problems.Add(nested
                ? $"Field `{name}` has type `{type}`. Row fields can be {string.Join(", ", ScalarTypes)}."
                : $"Input `{name}` has unknown type `{type}`. Use {string.Join(", ", allowed)}.");
            return null;
        }
        var widget = FormFields.Str(im, "widget")?.ToLowerInvariant();
        if (type == "select" && options.Count == 0)
        {
            problems.Add($"Input `{name}` is a select with no `options`.");
            return null;
        }

        var pattern = FormFields.Str(im, "regex") ?? FormFields.Str(im, "pattern");
        if (pattern is not null)
        {
            try { _ = new Regex(pattern); }
            catch (ArgumentException ex) { _log?.LogWarning("template: input '{Name}' regex may be invalid in {Page}: {Message}", name, page.RelativePath, ex.Message); }
        }

        var control = type switch
        {
            "text" => FieldControl.TextArea,
            "string" => widget == "textarea" ? FieldControl.TextArea : FieldControl.Text,
            "password" => FieldControl.Password,
            "int" or "number" => widget == "range" ? FieldControl.Range : FieldControl.Number,
            "bool" => FieldControl.Checkbox,
            "select" => widget == "radio" ? FieldControl.Radio : FieldControl.Select,
            _ => FieldControl.Text,
        };
        var label = FormFields.Str(im, "label") is { Length: > 0 } l ? l : name!;
        string defaultValue;
        if (im.TryGetValue("default", out var d) && d is not null && (d is string || d is not System.Collections.IEnumerable))
            defaultValue = FormFields.ScalarString(d);
        else if (type == "select")
            defaultValue = options[0].Value;
        else if (control == FieldControl.Range)
            defaultValue = FormFields.Num(FormFields.Dbl(im, "min") ?? 0);
        else
            defaultValue = "";

        var field = new FormField(name!, label, control)
        {
            Default = defaultValue,
            Min = FormFields.Dbl(im, "min"),
            Max = FormFields.Dbl(im, "max"),
            Step = FormFields.Dbl(im, "step") ?? (type == "int" ? 1 : null),
            AnyStep = type == "number",
            Options = options,
            Required = FormFields.Bool(im, "required"),
            MinLength = FormFields.Int(im, "minlen") ?? FormFields.Int(im, "minlength"),
            MaxLength = FormFields.Int(im, "maxlen") ?? FormFields.Int(im, "maxlength"),
            Pattern = pattern,
            Help = FormFields.Str(im, "help"),
            Placeholder = FormFields.Str(im, "placeholder"),
            ShowIf = FormFields.Str(im, "show_if"),
            Generate = type == "password" && im.TryGetValue("generate", out var g) && g is not null and not false
                ? (g is true or "true" ? 24 : Math.Clamp(FormFields.Int(im, "generate") ?? 24, 4, 256))
                : null,
        };

        if (type is "group" or "list")
        {
            List<InputDef> fields;
            if (type == "list")
            {
                // A list is a group with one field, `value`, that takes this input's own settings.
                var itemType = (FormFields.Str(im, "item_type") ?? "string").ToLowerInvariant();
                var item = new Dictionary<string, object?>(im, StringComparer.OrdinalIgnoreCase) { ["name"] = "value", ["type"] = itemType, ["label"] = FormFields.Str(im, "item_label") ?? "Value" };
                item.Remove("default");
                item.Remove("help");
                item.Remove("show_if");
                var parsed = ReadInput(item, problems, page, nested: true);
                if (parsed is null) return null;
                fields = [parsed];
            }
            else
            {
                fields = [];
                if (im.TryGetValue("fields", out var rawFields) && rawFields is IEnumerable<object?> fieldItems && rawFields is not string)
                {
                    foreach (var fi in fieldItems.OfType<IReadOnlyDictionary<string, object?>>())
                        if (ReadInput(fi, problems, page, nested: true) is { } f) fields.Add(f);
                }
                if (fields.Count == 0)
                {
                    problems.Add($"Group `{name}` needs `fields`.");
                    return null;
                }
            }
            var rows = im.TryGetValue("default", out var rd) && rd is IEnumerable<object?> rowList && rd is not string ? rowList.ToList() : null;
            return new InputDef(field with { Control = FieldControl.Text }, type)
            {
                Fields = fields,
                RowDefaults = rows,
                MinItems = FormFields.Int(im, "min_items") ?? (field.Required ? 1 : null),
                MaxItems = FormFields.Int(im, "max_items"),
                AddLabel = FormFields.Str(im, "add_label"),
            };
        }
        return new InputDef(field, type);
    }

    private List<OutputDef> ReadOutputs(IReadOnlyDictionary<string, object?> map, List<string> problems, Page page, SiteContext site, string templateDir)
    {
        var list = new List<OutputDef>();
        var title = FormFields.Str(map, "title");
        if (map.TryGetValue("outputs", out var raw) && raw is IEnumerable<object?> items && raw is not string)
        {
            var i = 0;
            foreach (var om in items.OfType<IReadOnlyDictionary<string, object?>>())
            {
                i++;
                var text = ReadTemplate(om, problems, site, templateDir);
                if (text is null) { problems.Add($"Output {i} needs `template` or `template_file`."); continue; }
                list.Add(Output(om, text, title, i));
            }
            return list;
        }
        if (!map.ContainsKey("template") && !map.ContainsKey("template_file")) return list;
        var single = ReadTemplate(map, problems, site, templateDir);
        if (single is null) return list;
        var output = map.TryGetValue("output", out var o) && o is IReadOnlyDictionary<string, object?> om2 ? om2 : new Dictionary<string, object?>();
        list.Add(Output(output, single, title, 1));
        return list;
    }

    private static OutputDef Output(IReadOnlyDictionary<string, object?> om, string template, string? title, int index)
    {
        var language = (FormFields.Str(om, "language") ?? "text").ToLowerInvariant();
        var filename = FormFields.Str(om, "filename") ?? FormFields.Str(om, "name") ?? DefaultFilename(title, language, index);
        var validate = !om.ContainsKey("validate") || FormFields.Bool(om, "validate");
        return new OutputDef(filename, language, template, validate);
    }

    private static string? ReadTemplate(IReadOnlyDictionary<string, object?> map, List<string> problems, SiteContext site, string baseDir)
    {
        if (FormFields.Str(map, "template") is { } inline) return inline;
        if (FormFields.Str(map, "template_file") is not { Length: > 0 } file) return null;
        var path = ResolveFile(file, "template_file", baseDir, problems, site);
        return path is null ? null : File.ReadAllText(path).Replace("\r\n", "\n");
    }

    /// <summary>Resolves a path relative to <paramref name="baseDir"/>, or to the docs folder when it
    /// starts with <c>/</c>. Refuses paths outside the project.</summary>
    private static string? ResolveFile(string file, string key, string baseDir, List<string> problems, SiteContext site)
    {
        var docsDir = Path.GetFullPath(site.Config.AbsoluteDocsDir);
        var path = Path.GetFullPath(Path.Combine(file.StartsWith('/') ? docsDir : baseDir, file.TrimStart('/')));
        var root = Path.GetFullPath(site.Config.ProjectRoot is { Length: > 0 } pr ? pr : docsDir);
        if (!path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            problems.Add($"{key} `{file}` is outside the project.");
            return null;
        }
        if (!File.Exists(path))
        {
            problems.Add($"{key} `{file}` was not found.");
            return null;
        }
        return path;
    }

    /// <summary>Reads a <c>definition_file</c> and lays the block's own keys over it.</summary>
    private static Dictionary<string, object?>? LoadDefinition(string file, IReadOnlyDictionary<string, object?> block, string baseDir,
        List<string> problems, SiteContext site, out string definitionDir)
    {
        definitionDir = baseDir;
        var path = ResolveFile(file, "definition_file", baseDir, problems, site);
        if (path is null) return null;
        object? tree;
        try { tree = YamlTree.Parse(File.ReadAllText(path)); }
        catch (Exception ex)
        {
            problems.Add($"definition_file `{file}` is not valid YAML: {ex.Message}");
            return null;
        }
        if (tree is not IReadOnlyDictionary<string, object?> definition)
        {
            problems.Add($"definition_file `{file}` must be a YAML mapping.");
            return null;
        }
        definitionDir = Path.GetDirectoryName(path)!;
        var merged = new Dictionary<string, object?>(definition, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in block)
            if (!key.Equals("definition_file", StringComparison.OrdinalIgnoreCase)) merged[key] = value;
        // A block that sets its own outputs replaces the file's single template, and the reverse.
        if (block.ContainsKey("outputs")) { merged.Remove("template"); merged.Remove("template_file"); merged.Remove("output"); }
        if (block.ContainsKey("template") || block.ContainsKey("template_file")) merged.Remove("outputs");
        if (block.ContainsKey("template")) merged.Remove("template_file");
        if (block.ContainsKey("template_file")) merged.Remove("template");
        return merged;
    }

    internal sealed record VarDef(string Name, string Template);

    private static List<VarDef> ReadVars(IReadOnlyDictionary<string, object?> map, List<InputDef> inputs, List<string> problems)
    {
        var list = new List<VarDef>();
        if (!map.TryGetValue("vars", out var raw) || raw is null) return list;
        if (raw is not IReadOnlyDictionary<string, object?> vars)
        {
            problems.Add("`vars` must be a mapping of names to templates.");
            return list;
        }
        foreach (var (name, value) in vars)
        {
            if (!FormFields.IsIdentifier(name)) { problems.Add($"Var name `{name}` must be letters, digits and underscores."); continue; }
            if (inputs.Any(i => i.Field.Name == name)) { problems.Add($"Var `{name}` has the same name as an input."); continue; }
            list.Add(new VarDef(name, value is null ? "" : FormFields.ScalarString(value)));
        }
        return list;
    }

    internal sealed record PresetDef(string Name, IReadOnlyDictionary<string, object?> Values);

    private static List<PresetDef> ReadPresets(IReadOnlyDictionary<string, object?> map, List<InputDef> inputs, List<string> problems)
    {
        var list = new List<PresetDef>();
        if (!map.TryGetValue("presets", out var raw) || raw is null) return list;
        if (raw is not IEnumerable<object?> items || raw is string)
        {
            problems.Add("`presets` must be a list.");
            return list;
        }
        foreach (var pm in items.OfType<IReadOnlyDictionary<string, object?>>())
        {
            var name = FormFields.Str(pm, "name");
            if (string.IsNullOrWhiteSpace(name)) { problems.Add("Each preset needs a `name`."); continue; }
            if (!pm.TryGetValue("values", out var v) || v is not IReadOnlyDictionary<string, object?> values)
            {
                problems.Add($"Preset `{name}` needs `values`.");
                continue;
            }
            var unknown = values.Keys.Where(k => !inputs.Any(i => i.Field.Name == k)).ToList();
            if (unknown.Count > 0) { problems.Add($"Preset `{name}` sets unknown input `{string.Join("`, `", unknown)}`."); continue; }
            list.Add(new PresetDef(name, values));
        }
        return list;
    }

    private static readonly Dictionary<string, string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["yaml"] = "yaml",
        ["yml"] = "yaml",
        ["json"] = "json",
        ["bash"] = "sh",
        ["sh"] = "sh",
        ["shell"] = "sh",
        ["powershell"] = "ps1",
        ["ps1"] = "ps1",
        ["python"] = "py",
        ["py"] = "py",
        ["toml"] = "toml",
        ["ini"] = "ini",
        ["xml"] = "xml",
        ["hcl"] = "tf",
        ["terraform"] = "tf",
        ["nginx"] = "conf",
        ["markdown"] = "md",
        ["md"] = "md",
        ["sql"] = "sql",
        ["csharp"] = "cs",
        ["javascript"] = "js",
        ["typescript"] = "ts",
        ["properties"] = "properties",
    };

    internal static string DefaultFilename(string? title, string language, int index)
    {
        if (language.Equals("dockerfile", StringComparison.OrdinalIgnoreCase)) return "Dockerfile";
        var stem = Slug().Replace((title ?? "").ToLowerInvariant(), "-").Trim('-');
        if (stem.Length == 0) stem = "output";
        if (index > 1) stem += "-" + index;
        return stem + "." + (Extensions.TryGetValue(language, out var ext) ? ext : "txt");
    }

    [GeneratedRegex("^-?[A-Za-z_][A-Za-z0-9_-]*$")]
    private static partial Regex CssClass();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex Slug();

    private string Fail(List<string> problems, Page page)
    {
        foreach (var p in problems)
            _log?.LogWarning("template: {Problem} ({Page})", p, page.RelativePath);
        return ErrorBox(string.Join(" ", problems));
    }

    private static string ErrorBox(string message) =>
        "<div class=\"nd-template nd-template--error\">" + FormFields.Esc(message) + "</div>";

    private static string Resource(string name)
    {
        using var stream = typeof(TemplatePlugin).Assembly.GetManifestResourceStream("Netdocs.Plugins.Assets." + name)
            ?? throw new InvalidOperationException($"Missing resource {name}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

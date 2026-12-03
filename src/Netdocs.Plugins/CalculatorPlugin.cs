using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Netdocs.Abstractions;
using Netdocs.Core.Configuration;

namespace Netdocs.Plugins;

/// <summary>
/// Turns a fenced <c>```calc</c> block written in YAML into an interactive, client-side
/// calculator: labelled input fields plus live-computed outputs, all authored in Markdown.
/// <para>
/// The block declares <c>inputs</c> (numbers, ranges or selects) and <c>outputs</c>
/// (a <c>label</c> plus an <c>expr</c> referencing the input names). A small vanilla-JS
/// evaluator recomputes every output whenever an input changes — no server, no build-time
/// math. Expressions are sanitised to a safe character set and evaluated with the inputs as
/// named variables (the JS <c>Math</c> object is available).
/// </para>
/// Runs as a Markdown preprocessor (order 15) and replaces each fence with a raw-HTML form
/// that Markdig passes through untouched.
/// </summary>
public sealed class CalculatorPlugin : IPlugin, IMarkdownPreprocessor
{
    private ILogger? _log;

    public string Name => "calculator";

    // After snippets (10) so an included snippet can carry a calc block; before table-reader (20).
    public int Order => 15;

    // Characters allowed in an output expression. Deliberately excludes ';', quotes, brackets
    // and backslashes so a stray expression can't inject arbitrary JS into the generated function.
    private static readonly Regex UnsafeExprChars = new(@"[^0-9a-zA-Z_.\+\-\*/%()<>=!?:,&|\s]", RegexOptions.Compiled);

    public void Configure(IPluginContext ctx)
    {
        _log = ctx.Logger;
        // Register the evaluator once for the whole site rather than injecting it into page
        // content. It subscribes to Material's `document$` so it re-binds forms on instant
        // navigation, and it never leaks into a page's rendered markdown/examples.
        ctx.AddInlineScript(EvaluatorJs);
    }

    public Task<string> ProcessAsync(Page page, string markdown, SiteContext site, CancellationToken ct) =>
        Task.FromResult(FencedBlocks.Rewrite(markdown, "calc", (body, index) => RenderBlock(body, page, index)));

    private string RenderBlock(string body, Page page, int blockIndex)
    {
        object? tree;
        try
        {
            tree = YamlTree.Parse(body);
        }
        catch (Exception ex)
        {
            _log?.LogWarning("calculator: could not parse calc block in {Page}: {Message}", page.RelativePath, ex.Message);
            return ErrorBox("Invalid calculator definition (YAML parse error).");
        }

        if (tree is not IReadOnlyDictionary<string, object?> map)
            return ErrorBox("A calc block must be a YAML mapping with `inputs` and `outputs`.");

        var title = Str(map, "title");
        var inputs = ReadInputs(map);
        var outputs = ReadOutputs(map);

        if (inputs.Count == 0 || outputs.Count == 0)
            return ErrorBox("A calc block needs at least one input and one output.");

        var sb = new StringBuilder();
        sb.Append("<form class=\"nd-calc\" onsubmit=\"return false\">");
        if (!string.IsNullOrEmpty(title))
            sb.Append("<div class=\"nd-calc__title\">").Append(Esc(title)).Append("</div>");

        sb.Append("<div class=\"nd-calc__inputs\">");
        foreach (var input in inputs)
            FormFields.Render(sb, input, FencedBlocks.ElementId("ndc", page.RelativePath, blockIndex, input.Name), Style);
        sb.Append("</div>");

        sb.Append("<div class=\"nd-calc__outputs\">");
        foreach (var output in outputs)
        {
            sb.Append("<div class=\"nd-calc__result\">");
            sb.Append("<span class=\"nd-calc__label\">").Append(Esc(output.Label)).Append("</span>");
            sb.Append("<span class=\"nd-calc__value\" data-calc-expr=\"").Append(Esc(output.Expr)).Append('"');
            if (!string.IsNullOrEmpty(output.Format))
                sb.Append(" data-calc-format=\"").Append(Esc(output.Format!)).Append('"');
            sb.Append("></span>");
            sb.Append("</div>");
        }
        sb.Append("</div>");
        sb.Append("</form>");

        return sb.ToString();
    }

    private static readonly FieldStyle Style = new("nd-calc", "data-calc-var", "data-calc-mirror");

    private sealed record OutputDef(string Label, string Expr, string? Format);

    private List<FormField> ReadInputs(IReadOnlyDictionary<string, object?> map)
    {
        var list = new List<FormField>();
        if (!map.TryGetValue("inputs", out var raw) || raw is not IEnumerable<object?> items) return list;

        foreach (var item in items)
        {
            if (item is not IReadOnlyDictionary<string, object?> im) continue;
            var name = Str(im, "name");
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (!FormFields.IsIdentifier(name))
            {
                _log?.LogWarning("calculator: input name '{Name}' is not a valid identifier; skipping", name);
                continue;
            }

            var options = FormFields.ReadOptions(im);
            var control = Str(im, "type") switch
            {
                "range" => FieldControl.Range,
                "select" => FieldControl.Select,
                _ => options.Count > 0 ? FieldControl.Select : FieldControl.Number,
            };

            list.Add(new FormField(name, Str(im, "label") is { Length: > 0 } l ? l : name, control)
            {
                Default = Str(im, "default") ?? (options.Count > 0 ? options[0].Value : "0"),
                Min = Dbl(im, "min"),
                Max = Dbl(im, "max"),
                Step = Dbl(im, "step"),
                Options = options,
                Help = Str(im, "help"),
            });
        }
        return list;
    }

    private List<OutputDef> ReadOutputs(IReadOnlyDictionary<string, object?> map)
    {
        var list = new List<OutputDef>();
        if (!map.TryGetValue("outputs", out var raw) || raw is not IEnumerable<object?> items) return list;

        foreach (var item in items)
        {
            if (item is not IReadOnlyDictionary<string, object?> om) continue;
            var expr = Str(om, "expr");
            if (string.IsNullOrWhiteSpace(expr)) continue;
            if (UnsafeExprChars.IsMatch(expr))
            {
                _log?.LogWarning("calculator: output expression '{Expr}' contains unsupported characters; skipping", expr);
                continue;
            }
            var label = Str(om, "label") is { Length: > 0 } l ? l : "Result";
            list.Add(new OutputDef(label, expr!.Trim(), Str(om, "format")));
        }
        return list;
    }

    private static string ErrorBox(string message) =>
        "<div class=\"nd-calc nd-calc--error\">" + Esc(message) + "</div>";

    private static string? Str(IReadOnlyDictionary<string, object?> map, string key) => FormFields.Str(map, key);

    private static double? Dbl(IReadOnlyDictionary<string, object?> map, string key) => FormFields.Dbl(map, key);

    private static string Esc(string? s) => FormFields.Esc(s);

    // Vanilla-JS evaluator, registered once for the whole site via AddInlineScript. Collects each
    // form's inputs into a scope, builds a Function from the sanitised expression with the input
    // names as parameters, and recomputes on input. Binds on Material's `document$` so instant
    // navigation keeps working; falls back to DOMContentLoaded when Material isn't present.
    private const string EvaluatorJs = """
(function () {
  function fmt(value, spec) {
    if (!isFinite(value)) return "—";
    if (!spec) return (Number.isInteger(value) ? value : value.toFixed(2)).toString();
    return spec.replace(/0(?:\.0+)?/, function (tok) {
      var dot = tok.indexOf(".");
      var dec = dot < 0 ? 0 : tok.length - dot - 1;
      return value.toFixed(dec);
    });
  }
  function bind(form) {
    if (form.__ndCalcBound) return;
    form.__ndCalcBound = true;
    var inputs = Array.prototype.slice.call(form.querySelectorAll("[data-calc-var]"));
    var outputs = Array.prototype.slice.call(form.querySelectorAll("[data-calc-expr]"));
    var mirrors = Array.prototype.slice.call(form.querySelectorAll("[data-calc-mirror]"));
    function compute() {
      var names = inputs.map(function (i) { return i.getAttribute("data-calc-var"); });
      var values = inputs.map(function (i) { var n = parseFloat(i.value); return isNaN(n) ? 0 : n; });
      mirrors.forEach(function (mo) {
        var idx = names.indexOf(mo.getAttribute("data-calc-mirror"));
        if (idx >= 0) mo.textContent = values[idx];
      });
      outputs.forEach(function (out) {
        var expr = out.getAttribute("data-calc-expr");
        try {
          var fn = Function.apply(null, names.concat(["return (" + expr + ")"]));
          out.textContent = fmt(fn.apply(null, values), out.getAttribute("data-calc-format"));
        } catch (e) {
          out.textContent = "—";
        }
      });
    }
    inputs.forEach(function (i) { i.addEventListener("input", compute); i.addEventListener("change", compute); });
    compute();
  }
  function bindAll() { document.querySelectorAll("form.nd-calc").forEach(bind); }
  if (window.document$ && typeof window.document$.subscribe === "function") {
    window.document$.subscribe(bindAll);
  } else if (document.readyState !== "loading") {
    bindAll();
  } else {
    document.addEventListener("DOMContentLoaded", bindAll);
  }
})();
""";
}

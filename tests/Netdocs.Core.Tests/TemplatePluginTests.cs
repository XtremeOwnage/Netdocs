using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Netdocs.Abstractions;
using Netdocs.Plugins;
using Xunit;

namespace Netdocs.Core.Tests;

public class TemplatePluginTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "nd-tpl-" + Guid.NewGuid().ToString("N"));

    public TemplatePluginTests() => Directory.CreateDirectory(Path.Combine(_root, "docs", "k8s"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* temp */ }
    }

    private sealed class FakeContext : IPluginContext
    {
        public SiteConfig Config { get; } = new();
        public BuildOptions Options { get; } = new();
        public ILogger Logger { get; } = NullLogger.Instance;
        public IServiceCollection Services { get; } = new ServiceCollection();
        public IReadOnlyDictionary<string, object?> PluginOptions { get; } = new Dictionary<string, object?>();
        public List<string> InlineScripts { get; } = [];
        public void AddStylesheet(string href) { }
        public void AddScript(string src, bool defer = true) { }
        public void AddInlineScript(string javascript) => InlineScripts.Add(javascript);
        public void AddAsset(string sourcePath, string destRelative) { }
    }

    private string Run(string markdown, string page = "index.md")
    {
        var plugin = new TemplatePlugin();
        plugin.Configure(new FakeContext());
        var config = new SiteConfig { ProjectRoot = _root, DocsDir = "docs" };
        var site = new SiteContext { Config = config, Options = new BuildOptions(), LoggerFactory = NullLoggerFactory.Instance };
        var p = new Page { SourcePath = Path.Combine(_root, "docs", page), RelativePath = page, RawMarkdown = markdown };
        return plugin.ProcessAsync(p, markdown, site, CancellationToken.None).GetAwaiter().GetResult();
    }

    private static JsonElement Config(string html)
    {
        var b64 = Regex.Match(html, "data-nd-template=\"([^\"]+)\"").Groups[1].Value;
        return JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(b64))).RootElement;
    }

    private const string Basic = """
        ```template
        title: Deployment
        inputs:
          - name: name
            type: string
            required: true
            maxlen: 80
            regex: "[\\w-_]+"
            help: Letters and dashes.
            default: web
          - name: replicas
            type: int
            min: 1
            default: 2
          - name: expose
            type: bool
            default: true
          - name: tier
            type: select
            widget: radio
            options: [frontend, backend]
        output:
          filename: "{{ name }}.yaml"
          language: yaml
        template: |
          name: {{ name }}
          replicas: {{ replicas }}
        ```
        """;

    [Fact]
    public void Fence_becomes_form_with_fields()
    {
        var html = Run(Basic);
        Assert.Contains("<form class=\"nd-template\"", html);
        Assert.Contains("<div class=\"nd-template__title\">Deployment</div>", html);
        Assert.Contains("data-tpl-var=\"name\"", html);
        Assert.Contains(" required", html);
        Assert.Contains("maxlength=\"80\"", html);
        Assert.Contains("data-pattern=\"[\\w-_]+\"", html);
        Assert.DoesNotContain(" pattern=", html);
        Assert.Contains("type=\"number\"", html);
        Assert.Contains("step=\"1\"", html);
        Assert.Contains("type=\"checkbox\" data-tpl-var=\"expose\" checked", html);
        Assert.Contains("type=\"radio\"", html);
        Assert.Contains("value=\"frontend\" checked", html);
        Assert.Contains("Letters and dashes.", html);
        Assert.DoesNotContain("```template", html);
    }

    [Fact]
    public void Template_is_base64_so_later_preprocessors_do_not_see_it()
    {
        var html = Run(Basic);
        Assert.DoesNotContain("{{", html);
        var config = Config(html);
        var output = config.GetProperty("outputs")[0];
        Assert.Equal("{{ name }}.yaml", output.GetProperty("filename").GetString());
        Assert.Equal("yaml", output.GetProperty("language").GetString());
        Assert.Contains("replicas: {{ replicas }}", output.GetProperty("template").GetString());
        Assert.Equal("int", config.GetProperty("inputs")[1].GetProperty("type").GetString());
    }

    [Fact]
    public void Runtime_script_is_registered_once()
    {
        var ctx = new FakeContext();
        new TemplatePlugin().Configure(ctx);
        var js = Assert.Single(ctx.InlineScripts);
        Assert.Contains("nunjucks@3.2.4", js);
        Assert.DoesNotContain("%NUNJUCKS_URL%", js);
        Assert.DoesNotContain("<script", Run(Basic));
    }

    [Fact]
    public void Group_renders_row_template_and_defaults()
    {
        var html = Run("""
            ```template
            inputs:
              - name: env
                type: group
                add_label: + Add variable
                fields:
                  - name: key
                    required: true
                  - name: value
                default:
                  - key: A
                    value: "1"
              - name: hosts
                type: list
                required: true
            template: "{% for e in env %}{{ e.key }}{% endfor %}"
            ```
            """);
        Assert.Contains("data-tpl-group=\"env\"", html);
        Assert.Contains("<template><div class=\"nd-template__row\">", html);
        Assert.Contains("data-tpl-field=\"key\"", html);
        Assert.Contains("-__row__-key", html);
        Assert.Contains("+ Add variable", html);
        var inputs = Config(html).GetProperty("inputs");
        Assert.Equal("A", inputs[0].GetProperty("rows")[0].GetProperty("key").GetString());
        Assert.Equal("list", inputs[1].GetProperty("type").GetString());
        Assert.Equal(1, inputs[1].GetProperty("minItems").GetInt32());
        Assert.Equal("value", inputs[1].GetProperty("fields")[0].GetProperty("name").GetString());
    }

    [Fact]
    public void Multiple_outputs_render_tabs()
    {
        var html = Run("""
            ```template
            title: App
            outputs:
              - language: yaml
                template: "a: 1"
              - filename: run.sh
                language: bash
                template: "echo hi"
            ```
            """);
        Assert.Equal(2, Regex.Matches(html, "data-tpl-tab=").Count);
        var outputs = Config(html).GetProperty("outputs");
        Assert.Equal("app.yaml", outputs[0].GetProperty("filename").GetString());
        Assert.Equal("run.sh", outputs[1].GetProperty("filename").GetString());
    }

    [Fact]
    public void Template_file_is_read_relative_to_the_page()
    {
        File.WriteAllText(Path.Combine(_root, "docs", "k8s", "svc.njk"), "kind: Service\nname: {{ name }}\n");
        var html = Run("""
            ```template
            inputs:
              - name: name
            template_file: k8s/svc.njk
            ```
            """);
        Assert.Contains("kind: Service", Config(html).GetProperty("outputs")[0].GetProperty("template").GetString());

        var fromRoot = Run("""
            ```template
            template_file: /k8s/svc.njk
            ```
            """, "sub/page.md");
        Assert.DoesNotContain("nd-template--error", fromRoot);
    }

    [Theory]
    [InlineData("template_file: missing.njk", "was not found")]
    [InlineData("template_file: ../../outside.njk", "outside the project")]
    [InlineData("inputs:\n  - name: 1bad\ntemplate: x", "must be letters")]
    [InlineData("inputs:\n  - name: a\n    type: weird\ntemplate: x", "unknown type")]
    [InlineData("inputs:\n  - name: a\n    type: select\ntemplate: x", "no `options`")]
    [InlineData("inputs:\n  - name: a\n  - name: a\ntemplate: x", "listed twice")]
    [InlineData("inputs:\n  - name: g\n    type: group\ntemplate: x", "needs `fields`")]
    [InlineData("title: nothing", "needs `template`")]
    [InlineData("- not a map", "must be a YAML mapping")]
    public void Bad_definitions_show_an_error(string body, string message)
    {
        var html = Run("```template\n" + body + "\n```");
        Assert.Contains("nd-template--error", html);
        Assert.Contains(System.Net.WebUtility.HtmlEncode(message), html);
    }

    [Fact]
    public void Nested_example_fence_is_left_alone()
    {
        var md = "````markdown\n" + Basic + "\n````";
        Assert.Equal(md, Run(md));
    }

    [Fact]
    public void Cms_info_has_fence_block_and_editor()
    {
        var info = new TemplatePlugin().GetCmsInfo();
        Assert.Equal(["template"], info.Fences);
        Assert.StartsWith("```template", Assert.Single(info.Blocks).Markdown);
        Assert.Contains("registerBlockEditor", info.EditorScript);
    }

    [Fact]
    public void Starter_block_renders_without_errors() =>
        Assert.DoesNotContain("nd-template--error", Run(TemplatePlugin.StarterBlock));

    [Theory]
    [InlineData("My App", "yaml", 1, "my-app.yaml")]
    [InlineData(null, "bash", 2, "output-2.sh")]
    [InlineData("x", "dockerfile", 1, "Dockerfile")]
    [InlineData("x", "unknown", 1, "x.txt")]
    public void Default_filenames(string? title, string language, int index, string expected) =>
        Assert.Equal(expected, TemplatePlugin.DefaultFilename(title, language, index));
}

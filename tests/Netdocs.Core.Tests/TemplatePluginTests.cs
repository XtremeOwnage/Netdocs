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
    [Fact]
    public void Show_if_is_rendered_and_sent_to_the_script()
    {
        var html = Run("""
            ```template
            inputs:
              - name: expose
                type: bool
              - name: port
                type: int
                show_if: expose
              - name: ports
                type: group
                show_if: expose
                fields:
                  - name: protocol
                    options: [TCP, UDP]
                  - name: app
                    show_if: protocol == "TCP"
            template: "{{ port }}"
            ```
            """);
        Assert.Contains("data-tpl-show=\"expose\"", html);
        Assert.Contains("data-tpl-show=\"protocol == &quot;TCP&quot;\"", html);
        var inputs = Config(html).GetProperty("inputs");
        Assert.Equal("expose", inputs[1].GetProperty("showIf").GetString());
        Assert.Equal("protocol == \"TCP\"", inputs[2].GetProperty("fields")[1].GetProperty("showIf").GetString());
    }

    [Fact]
    public void Vars_and_presets_go_to_the_script()
    {
        var html = Run("""
            ```template
            title: App
            zip_name: "{{ name }}.zip"
            inputs:
              - name: name
                default: web
              - name: replicas
                type: int
            vars:
              full: "{{ name }}-app"
              upper: "{{ full | upper }}"
            presets:
              - name: Small
                values: { replicas: 1 }
              - name: Large
                values: { name: big, replicas: 5 }
            template: "{{ full }}"
            ```
            """);
        Assert.DoesNotContain("nd-template--error", html);
        var config = Config(html);
        var vars = config.GetProperty("vars");
        Assert.Equal("full", vars[0].GetProperty("name").GetString());
        Assert.Equal("{{ full | upper }}", vars[1].GetProperty("template").GetString());
        Assert.Equal(5, config.GetProperty("presets")[1].GetProperty("values").GetProperty("replicas").GetInt32());
        Assert.Equal("{{ name }}.zip", config.GetProperty("zipName").GetString());
        Assert.Contains("data-tpl-preset", html);
        Assert.Contains(">Large</option>", html);
    }

    [Theory]
    [InlineData("vars: [a]", "`vars` must be a mapping")]
    [InlineData("vars: { name: x }", "same name as an input")]
    [InlineData("vars: { 1x: y }", "Var name `1x`")]
    [InlineData("presets: [{ values: { name: a } }]", "needs a `name`")]
    [InlineData("presets: [{ name: P }]", "Preset `P` needs `values`")]
    [InlineData("presets: [{ name: P, values: { nope: 1 } }]", "unknown input `nope`")]
    public void Invalid_vars_and_presets_are_reported(string yaml, string message)
    {
        var html = Run("```template\ninputs:\n  - name: name\n" + yaml + "\ntemplate: x\n```");
        Assert.Contains("nd-template--error", html);
        Assert.Contains(message, System.Net.WebUtility.HtmlDecode(html));
    }

    [Fact]
    public void Password_field_has_reveal_and_generate_buttons()
    {
        var html = Run("""
            ```template
            inputs:
              - name: secret
                type: password
                generate: 32
              - name: other
                type: password
            template: "{{ secret }}"
            ```
            """);
        Assert.Contains("type=\"password\"", html);
        Assert.Contains("autocomplete=\"new-password\"", html);
        Assert.Contains("data-tpl-generate=\"32\"", html);
        Assert.Equal(2, Regex.Matches(html, "data-tpl-reveal").Count);
        Assert.Single(Regex.Matches(html, "data-tpl-generate"));
        Assert.Equal("password", Config(html).GetProperty("inputs")[0].GetProperty("type").GetString());
    }

    [Fact]
    public void Download_all_shows_only_with_several_outputs()
    {
        Assert.DoesNotContain("data-tpl-zip", Run(Basic));
        var html = Run("""
            ```template
            outputs:
              - template: a
              - template: b
            ```
            """);
        Assert.Contains("data-tpl-zip", html);
    }

    [Fact]
    public void Definition_file_is_merged_under_the_block()
    {
        Directory.CreateDirectory(Path.Combine(_root, "docs", "gen"));
        File.WriteAllText(Path.Combine(_root, "docs", "gen", "app.yaml"), """
            title: From file
            inputs:
              - name: name
                default: web
            output:
              filename: app.yaml
              language: yaml
            template_file: app.njk
            """);
        File.WriteAllText(Path.Combine(_root, "docs", "gen", "app.njk"), "name: {{ name }}\n");
        var html = Run("```template\ndefinition_file: /gen/app.yaml\ntitle: Override\n```", "k8s/page.md");
        Assert.DoesNotContain("nd-template--error", html);
        Assert.Contains(">Override</div>", html);
        var config = Config(html);
        Assert.Equal("name: {{ name }}\n", config.GetProperty("outputs")[0].GetProperty("template").GetString());
        Assert.Equal("app.yaml", config.GetProperty("outputs")[0].GetProperty("filename").GetString());

        // The block's own template replaces the file's.
        var own = Config(Run("```template\ndefinition_file: ../gen/app.yaml\ntemplate: own\n```", "k8s/page.md"));
        Assert.Equal("own", own.GetProperty("outputs")[0].GetProperty("template").GetString());
    }

    [Theory]
    [InlineData("definition_file: missing.yaml", "was not found")]
    [InlineData("definition_file: ../../../etc/passwd", "outside the project")]
    public void Bad_definition_file_is_reported(string yaml, string message)
    {
        var html = Run("```template\n" + yaml + "\n```");
        Assert.Contains("nd-template--error", html);
        Assert.Contains(message, html);
    }

    [Fact]
    public void Class_field_adds_valid_classes_to_the_form()
    {
        var html = Run("```template\nclass: wide compact bad\"x\ntemplate: x\n```");
        Assert.Contains("<form class=\"nd-template wide compact\"", html);
        Assert.DoesNotContain("bad", html);
    }
}

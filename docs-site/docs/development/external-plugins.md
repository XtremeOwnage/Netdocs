# External plugins

Netdocs ships with a set of built-in plugins, but you can extend a build with your
own plugins compiled into a .NET assembly and dropped next to your site — no rebuild
of Netdocs required.

## How loading works

At the start of every `build` and `serve`, Netdocs looks for a `plugins/` directory in
your project root (the folder that contains `appsettings.json`) and loads every
`*.dll` it finds there:

```
my-site/
├── appsettings.json
├── docs/
└── plugins/
    └── MyPlugin.dll        ← discovered automatically
```

Each assembly is loaded into its own isolated
[`AssemblyLoadContext`](https://learn.microsoft.com/dotnet/core/dependency-loading/understanding-assemblyloadcontext),
so a plugin can bring its own dependencies without clashing with the host. The shared
`Netdocs.Abstractions` contract assembly is always resolved from the host, which keeps
plugin types compatible with the engine's interfaces.

Discovering an assembly only makes its plugins **available**. As with any plugin, you
still enable it by name in configuration:

```json
{
  "Netdocs": {
    "plugins": [
      { "name": "my-plugin", "options": { "greeting": "hello" } }
    ]
  }
}
```

The `name` must match the plugin's `Name` property. Built-in plugins take precedence:
an external plugin that reuses a built-in name is ignored with a warning.

## Writing a plugin

Reference `Netdocs.Abstractions` and implement `IPlugin`. Opt into build stages by
also implementing any of the hook interfaces:

| Interface | Purpose |
| --- | --- |
| `IPlugin` | Required. `Configure` registers assets, scripts, and services. |
| `IMarkdownPreprocessor` | Transform raw Markdown before parsing (ordered via `Order`). |
| `IMarkdigContributor` | Add Markdig extensions to the shared pipeline. |
| `IContentGenerator` | Emit virtual pages (listings, archives, tag pages). |
| `IBuildHook` | Run at build start, per rendered page, and at build completion. |
| `INavigationFilter` | Include or prune discovered pages. |

A minimal plugin:

```csharp
using Netdocs.Abstractions;

namespace MyPlugin;

public sealed class GreetingPlugin : IPlugin
{
    public string Name => "my-plugin";

    public void Configure(IPluginContext ctx)
    {
        var greeting = ctx.PluginOptions.TryGetValue("greeting", out var g) ? g?.ToString() : "hi";
        ctx.AddInlineScript($"console.log({System.Text.Json.JsonSerializer.Serialize(greeting)});");
    }
}
```

Build it against the same target framework as Netdocs and copy the resulting DLL into
your site's `plugins/` folder. Set `<Private>false</Private>` /
`<ExcludeAssets>runtime</ExcludeAssets>` on the `Netdocs.Abstractions` reference so you
don't ship a duplicate copy of the contract assembly.

## CMS integration

Implement `ICmsExtension` to describe the plugin to the local CMS (`netdocs serve`). The CMS
reads it without calling `Configure`, so the plugin shows on the Plugins screen even before the
site enables it.

| Property | Purpose |
| --- | --- |
| `Label`, `Icon`, `Summary`, `DocsUrl` | Plugins screen entry. |
| `Options` | Options edited as a form. Types: `bool`, `int`, `string`, `select`, `list`, `color`. Other options stay editable as JSON. |
| `Fences` | Fence info words the plugin handles. |
| `Blocks` | Insert menu entries. The markdown is inserted as written. |
| `EditorScript` | ES module source the in-page editor imports. |
| `EditorStylesheet` | CSS added to the page in edit mode. |

```csharp
public sealed class GreetingPlugin : IPlugin, IMarkdownPreprocessor, ICmsExtension
{
    public string Name => "my-plugin";
    public int Order => 30;

    public void Configure(IPluginContext ctx) { }

    public Task<string> ProcessAsync(Page page, string markdown, SiteContext site, CancellationToken ct) =>
        Task.FromResult(markdown);

    public CmsExtensionInfo GetCmsInfo() => new()
    {
        Label = "Greeting",
        Icon = "👋",
        Summary = "Renders ```greeting blocks.",
        Options = [new CmsOption("greeting", "Greeting text") { Default = "hi" }],
        Fences = ["greeting"],
        Blocks = [new CmsBlockTemplate("greeting", "Greeting", "```greeting\nname: World\n```")],
        EditorScript = ReadResource("editor.js"),
    };

    private static string ReadResource(string name)
    {
        using var stream = typeof(GreetingPlugin).Assembly.GetManifestResourceStream(name)!;
        return new StreamReader(stream).ReadToEnd();
    }
}
```

Embed the script with `<EmbeddedResource Include="editor.js" LogicalName="editor.js" />`.

### Editor scripts

The script's default export is called with the editor API, which is also available as
`window.netdocsCms`. `registerBlockEditor` takes the fence info words and an `open` function.
`open` gets the block and returns `false` to fall back to the markdown editor.

```js
export default function (cms) {
  const { el, field, input } = cms.ui;
  cms.registerBlockEditor({
    fences: ['greeting'],
    open(ctx) {
      let data;
      try { data = cms.yaml.parse(ctx.code) ?? {}; } catch { return false; }
      const name = input(data.name ?? '', 'Name');
      ctx.openPanel('Greeting', el('div', {}, field('Name', name)), {
        live: () => ctx.apply(cms.yaml.stringify({ ...data, name: name.value })),
      });
    },
  });
}
```

| Member | Purpose |
| --- | --- |
| `version` | API version, currently `1`. |
| `registerBlockEditor({ fences, open })` | Opens `open(ctx)` for blocks with these fence info words. |
| `ctx.lang`, `ctx.options`, `ctx.code`, `ctx.source`, `ctx.pagePath` | The block and the page. |
| `ctx.apply(code)` | Replaces the content between the fences and redraws the block. |
| `ctx.applySource(markdown)` | Replaces the whole block. |
| `ctx.openPanel(title, body, { actions, live })` | Opens the side panel. `live` runs after each change and on close. |
| `ctx.toSource()` | Opens the block in the markdown editor. |
| `ui.el`, `ui.button`, `ui.field`, `ui.input`, `ui.textarea`, `ui.select`, `ui.checkbox`, `ui.rowList` | Form helpers with the editor's styling. |
| `yaml.parse(text)`, `yaml.stringify(value)` | YAML read and write (js-yaml). Comments are not kept. |
| `admin` | Admin app URL, for links such as `` `${cms.admin}#/plugins?name=my-plugin` ``. |

The CMS serves the script at `/__cms/ext/<plugin name>.js`. Script errors are logged to the
browser console and the block opens in the markdown editor.

## Troubleshooting

- **Plugin not loaded** — confirm the DLL is directly inside `plugins/` and that the
  plugin is listed under `plugins` in `appsettings.json`.
- **Type load errors** — run with `--verbose`; Netdocs logs the assembly and reason
  when it skips a DLL or type.
- **Name clash** — rename your plugin's `Name`; built-in names always win.

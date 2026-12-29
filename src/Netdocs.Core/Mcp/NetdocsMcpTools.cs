using System.Text.Json;
using System.Text.Json.Nodes;
using Netdocs.Abstractions;
using Netdocs.Core.Cms;

namespace Netdocs.Core.Mcp;

/// <summary>
/// The Netdocs MCP tools: site capabilities and docs, page reads and edits, rendering, link checks,
/// nav, taxonomy, media and plugin settings. All file access goes through the CMS services, so it
/// is limited to the site's project folder. Git operations are not exposed.
/// </summary>
public sealed class NetdocsMcpTools : IMcpToolProvider
{
    private readonly CmsSite _site;
    private readonly ScratchBuilder _builder;
    private readonly bool _ownsBuilds;
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private volatile bool _stale = true;

    /// <param name="site">The CMS services for the site.</param>
    /// <param name="builder">Runs builds for <c>check_site</c>.</param>
    /// <param name="readOnly">Leave out every tool that writes files.</param>
    /// <param name="ownsBuilds">True when nothing else rebuilds the site after a change (the stdio
    /// command); the tools then build on first use and after writes. False under <c>netdocs serve</c>.</param>
    public NetdocsMcpTools(CmsSite site, ScratchBuilder builder, bool readOnly, bool ownsBuilds)
    {
        _site = site;
        _builder = builder;
        _ownsBuilds = ownsBuilds;
        var tools = new List<McpTool>(ReadTools());
        if (!readOnly) tools.AddRange(WriteTools());
        Tools = tools;
        Instructions = $"""
            Netdocs site '{site.Workspace.Config.SiteName}'. Pages are markdown files under the docs folder; paths are docs-relative (e.g. "guide/setup.md").
            Use Netdocs' built-in features instead of raw HTML, template overrides or hand-built menus, and turn on a plugin or theme feature rather than imitating it.
            First steps: get_site (settings, enabled and available plugins), get_nav, list_blocks. Set the menu with set_nav; enable plugins with save_plugin and theme options with update_settings. read_docs has the full syntax reference.
            read_page returns a hash; pass it to update_page so a change made elsewhere is not overwritten. create_page and update_page return review findings for the page: fix them.
            CSS: write_stylesheet with site_wide true for styles on every page (extraCss), or with page for one page (guide/setup.css next to guide/setup.md). Several pages can share a file through extra_css front matter. No inline styles or <style> blocks.
            Use move_page to rename or move pages (links and nav follow). Use render_page to preview, review_page / review_site to find hand-built HTML, and check_site at the end for broken links, anchors and remaining findings.
            Converting an existing site: the convert_site prompt or read_docs cms/ai-authoring. Git operations are not available.

            Where to find details, most efficient first:
            {FeatureMap.Sources}
            Feature map:
            {FeatureMap.Table}
            """;
        Prompts =
        [
            new McpPrompt("convert_site", "Convert a site to Netdocs",
                "Steps for moving an existing site (HTML, another generator, a folder of documents) onto this Netdocs site using built-in features.",
                [new McpPromptArgument("source", "Where the existing site is: a URL, folder or description.", false)],
                a => ConvertPrompt(a.GetValueOrDefault("source"))),
            new McpPrompt("author_page", "Write a Netdocs page",
                "Steps for writing or rewriting one page with built-in blocks.",
                [new McpPromptArgument("path", "Docs-relative path of the page.", true), new McpPromptArgument("topic", "What the page is about.", false)],
                a => AuthorPrompt(a.GetValueOrDefault("path") ?? "page.md", a.GetValueOrDefault("topic"))),
        ];
    }

    public string Instructions { get; }
    public IReadOnlyList<McpTool> Tools { get; }
    public IReadOnlyList<McpPrompt> Prompts { get; }

    // --- Read tools ---------------------------------------------------------------------------

    private IEnumerable<McpTool> ReadTools()
    {
        yield return Tool("get_site", "Site overview",
            "Site name, folders, config file, theme settings, enabled markdown extensions, configured plugins, plugins that are available but not enabled (with when to use each), and the theme features and palette colors Netdocs supports. Call this before editing.",
            Schema(), true, false, (_, _) => Task.FromResult<object?>(new
            {
                siteName = _site.Workspace.Config.SiteName,
                projectRoot = _site.Workspace.ProjectRoot,
                docsDir = _site.Workspace.DocsDir,
                configFile = _site.Workspace.ConfigPath,
                settings = _site.Templates.ReadSettings(),
                markdownExtensions = _site.Workspace.Config.MarkdownExtensions.Keys.Order(StringComparer.Ordinal),
                plugins = _site.Plugins.List().Select(p => new { p.Name, p.Enabled, useWhen = FeatureMap.PluginUseWhen.GetValueOrDefault(p.Name) }),
                availablePlugins = AvailablePlugins(),
                themeFeatures = TemplateService.KnownFeatures,
                paletteColors = TemplateService.Colors,
                settingKeys = TemplateService.SiteKeys,
            }));

        yield return Tool("list_plugins", "List plugins",
            "Plugins configured for the site (with options) and the other plugins Netdocs ships. 'docs' names the read_docs topic for each plugin.",
            Schema(), true, false, (_, _) => Task.FromResult<object?>(ListPlugins()));

        yield return Tool("list_blocks", "List markdown blocks",
            "Markdown snippets for the blocks the visual editor inserts (text, media, admonitions, tabs, grids, code, diagrams, math) plus blocks contributed by plugins. Use these forms instead of raw HTML.",
            Schema(), true, false, async (_, ct) =>
            {
                await EnsureBuiltAsync(refresh: false, ct);
                var extensions = _site.RendererOrNull?.Extensions ?? [];
                return new
                {
                    admonitionTypes = BlockCatalog.AdmonitionTypes,
                    blocks = BlockCatalog.Blocks,
                    pluginBlocks = extensions.SelectMany(e => e.Info.Blocks.Select(b => new { plugin = e.Name, b.Id, b.Group, b.Label, b.Markdown })),
                    pluginFences = extensions.Where(e => e.Info.Fences.Count > 0).Select(e => new { plugin = e.Name, fences = e.Info.Fences }),
                };
            });

        yield return Tool("search_icons", "Search icons",
            "Searches the bundled icon sets (Material, Octicons, FontAwesome, Simple Icons). Returns shortcodes such as :material-rocket-launch: for use in markdown and nav icons.",
            Schema(("query", Str("Words to match, e.g. 'rocket' or 'arrow right'."), true),
                   ("limit", Int("Maximum results (default 30, at most 200)."), false),
                   ("include_svg", Bool("Include the SVG markup (default false)."), false)),
            true, false, (a, _) =>
            {
                var limit = Math.Clamp(OptInt(a, "limit") ?? 30, 1, 200);
                var svg = OptBool(a, "include_svg") ?? false;
                var hits = IconCatalog.Search(ReqStr(a, "query"), limit);
                return Task.FromResult<object?>(hits.Select(i => new { i.Name, shortcode = ":" + i.Shortcode + ":", svg = svg ? i.Svg : null }));
            });

        yield return Tool("read_docs", "Read Netdocs docs",
            "The Netdocs documentation (every page of the docs site: setup, reference, plugins, CMS, development). Without a topic, lists the topics. Topics look like 'reference/markdown-extensions', 'reference/admonitions-and-tabs', 'reference/grids' or 'plugins/blog'.",
            Schema(("topic", Str("Topic to read. Omit to list topics."), false)),
            true, false, (a, _) =>
            {
                var topic = OptStr(a, "topic");
                if (string.IsNullOrWhiteSpace(topic)) return Task.FromResult<object?>(new { topics = DocsCatalog.Topics });
                return Task.FromResult<object?>(DocsCatalog.Read(topic)
                    ?? throw new McpArgumentException($"No docs topic '{topic}'. Call read_docs without a topic for the list."));
            });

        yield return Tool("list_pages", "List pages",
            "Every markdown page: path, title, URL, tags, categories, date, draft flag and whether it is in the nav.",
            Schema(("query", Str("Only pages whose path or title contains this text."), false)),
            true, false, async (a, ct) =>
            {
                await EnsureBuiltAsync(refresh: false, ct);
                var q = OptStr(a, "query");
                var pages = _site.Content.List();
                return string.IsNullOrWhiteSpace(q) ? pages
                    : pages.Where(p => p.Path.Contains(q, StringComparison.OrdinalIgnoreCase) || p.Title.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
            });

        yield return Tool("read_page", "Read page",
            "A page's front matter, body, raw text and hash. Give a docs-relative path, or a site URL such as 'blog/my-post/'.",
            Schema(("path", Str("Docs-relative path of the page."), false), ("url", Str("Site-relative URL of the page."), false)),
            true, false, async (a, ct) =>
            {
                await EnsureBuiltAsync(refresh: false, ct);
                return _site.Content.Read(PagePath(a));
            });

        yield return Tool("find_references", "Find references",
            "Pages that link to a page or media file.",
            Schema(("path", Str("Docs-relative path of the page or file."), true)),
            true, false, (a, _) => Task.FromResult<object?>(_site.Content.ReferencesTo(ReqStr(a, "path"))));

        yield return Tool("render_page", "Render page",
            "Renders a page with the site's markdown pipeline and plugins and returns the article HTML, plus relative links and images in the markdown that point at missing files. Pass body and/or front_matter to preview unsaved content.",
            Schema(("path", Str("Docs-relative path. Need not exist when body is given."), true),
                   ("body", Str("Markdown body to render instead of the saved one."), false),
                   ("front_matter", Obj("Front matter to render with instead of the saved one."), false)),
            true, false, async (a, ct) =>
            {
                await EnsureBuiltAsync(refresh: true, ct);
                var path = ReqStr(a, "path");
                var body = OptStr(a, "body");
                var fm = OptPlain(a, "front_matter");
                if (body is null || fm is null)
                {
                    var doc = _site.Content.Read(path);
                    path = doc.Path;
                    body ??= doc.Body;
                    fm ??= doc.FrontMatter.ToDictionary();
                }
                var html = await _site.Renderer.RenderAsync(path, fm, body, ct);
                return new { path, html, brokenLinks = BrokenLinks(path, body) };
            });

        yield return Tool("check_site", "Check site",
            "Builds the whole site into a temporary folder (the site's output folder is not touched) with link and anchor validation on, and returns the warnings, errors and review_site findings. 'ok' is true only when all are empty. Slower than render_page.",
            Schema(("orphan_pages", Bool("Also report pages not reachable from the nav (default false)."), false),
                   ("unused_images", Bool("Also report images no page references (default false)."), false)),
            true, false, async (a, ct) =>
            {
                var validation = new ValidationConfig
                {
                    Links = true,
                    Anchors = true,
                    OrphanPages = OptBool(a, "orphan_pages") ?? false,
                    UnusedImages = OptBool(a, "unused_images") ?? false,
                };
                var result = await _builder.BuildAsync(validation, ct);
                if (_ownsBuilds && result.Site is not null)
                {
                    _site.OnBuilt(result.Config, result.Site);
                    _stale = false;
                }
                var problems = result.Messages.Where(m => !m.Message.StartsWith("Validation found", StringComparison.Ordinal)).ToList();
                var review = ReviewAll();
                return new
                {
                    ok = result.Site is not null && problems.Count == 0 && review.Count == 0,
                    pages = result.Site?.Pages.Count ?? 0,
                    seconds = Math.Round(result.Elapsed.TotalSeconds, 1),
                    errors = problems.Where(m => m.Level == "error").Select(m => m.Message),
                    warnings = problems.Where(m => m.Level == "warning").Select(m => m.Message),
                    review,
                };
            });

        yield return Tool("review_page", "Review page",
            "Finds hand-built HTML and structures in a page that have a Netdocs built-in (admonitions, collapsibles, tabs, grids, cards, buttons, icons, tables, Mermaid) and grid markup the visual editor cannot parse. Each finding names the fix. Pass body to review unsaved content.",
            Schema(("path", Str("Docs-relative path."), true), ("body", Str("Markdown to review instead of the saved page."), false)),
            true, false, (a, _) =>
            {
                var path = ReqStr(a, "path");
                if (OptStr(a, "body") is { } body) return Task.FromResult<object?>(ContentReview.ReviewPage(path, body));
                var doc = _site.Content.Read(path);
                return Task.FromResult<object?>(ContentReview.ReviewPage(doc.Path, doc.Body, doc.FrontMatter));
            });

        yield return Tool("review_site", "Review site",
            "Reviews every page (as review_page) plus the site: nav not set or missing pages, overridden main/base templates, hand-built menus in extra, and plugins the content needs but that are off. Fast; no build.",
            Schema(), true, false, (_, _) => Task.FromResult<object?>(ReviewAll()));

        yield return Tool("list_stylesheets", "List stylesheets",
            "Stylesheets in the docs folder and where each loads: siteWide (listed in extraCss, every page), page (the page whose own stylesheet it is: guide/setup.css loads only on guide/setup.md) and pages (pages that list it in extra_css front matter). Also returns the extraCss list, which can include remote URLs.",
            Schema(), true, false, (_, _) => Task.FromResult<object?>(new { siteWide = _site.Stylesheets.SiteWide(), files = _site.Stylesheets.List() }));

        yield return Tool("read_stylesheet", "Read stylesheet",
            "A stylesheet's text and hash. Give 'path' (docs-relative .css file) or 'page' (a markdown page: returns that page's own stylesheet, which may not exist yet).",
            Schema(("path", Str("Docs-relative .css path."), false), ("page", Str("Docs-relative page path, for the page's own stylesheet."), false)),
            true, false, (a, _) => Task.FromResult<object?>(_site.Stylesheets.Read(StylesheetPath(a))));

        yield return Tool("get_nav", "Get navigation",
            "The nav tree from appsettings.json. Each entry has 'path' (a page) or 'title' with 'children' (a section); entries may carry 'icon'. Empty means the nav is built from the folder structure.",
            Schema(), true, false, (_, _) => Task.FromResult<object?>(new { nav = _site.Nav.Read() }));

        yield return Tool("list_media", "List media",
            "Non-markdown files under the docs folder: path, kind, size, image dimensions and how many pages reference each.",
            Schema(("query", Str("Only files whose path contains this text."), false)),
            true, false, (a, _) =>
            {
                var q = OptStr(a, "query");
                var items = _site.Media.List();
                return Task.FromResult<object?>(string.IsNullOrWhiteSpace(q) ? items : items.Where(m => m.Path.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList());
            });

        yield return Tool("list_terms", "List tags or categories",
            "Tags or categories in use, with the pages using each, plus near-duplicate and single-use terms.",
            Schema(("field", Enum("Which field.", TaxonomyService.Fields), true)),
            true, false, (a, _) =>
            {
                var field = ReqStr(a, "field");
                var (similar, single) = _site.Taxonomy.Report(field);
                return Task.FromResult<object?>(new { field, terms = _site.Taxonomy.List(field), similar, singleUse = single.Select(s => s.Name) });
            });
    }

    // --- Write tools --------------------------------------------------------------------------

    private IEnumerable<McpTool> WriteTools()
    {
        yield return Tool("create_page", "Create page",
            "Creates a markdown page. Fails if the file exists. Returns the page and review findings (hand-built HTML that has a built-in); fix them.",
            Schema(("path", Str("Docs-relative path, e.g. 'guide/new-page.md'."), true),
                   ("title", Str("Page title. Written to front matter and as the first heading when no body is given."), false),
                   ("front_matter", Obj("Front matter keys."), false),
                   ("body", Str("Markdown body."), false),
                   ("add_to_nav", Bool("Append the page to the nav when the site has an explicit nav (default false)."), false)),
            false, false, Write((a, _) => WithReview(_site.Content.Create(ReqStr(a, "path"), OptStr(a, "title"), OptPlain(a, "front_matter"), OptStr(a, "body"), OptBool(a, "add_to_nav") ?? false))));

        yield return Tool("update_page", "Update page",
            "Saves a page. Give 'raw' to replace the whole file, or 'front_matter' and/or 'body' (each replaces that part; omitted parts are kept). Unchanged front matter keeps its formatting and comments. Returns the page and review findings; fix them.",
            Schema(("path", Str("Docs-relative path."), true),
                   ("hash", Str("Hash from read_page. The save is refused if the file changed since."), false),
                   ("front_matter", Obj("Complete front matter to write."), false),
                   ("body", Str("Markdown body."), false),
                   ("raw", Str("Whole file text, front matter included."), false)),
            false, false, Write((a, _) =>
            {
                var path = ReqStr(a, "path");
                var hash = OptStr(a, "hash");
                if (OptStr(a, "raw") is { } raw)
                {
                    if (a.ContainsKey("body") || a.ContainsKey("front_matter")) throw new McpArgumentException("Give either 'raw' or 'front_matter'/'body', not both.");
                    return WithReview(_site.Content.SaveRaw(path, hash, raw));
                }
                var fm = OptPlain(a, "front_matter");
                var body = OptStr(a, "body");
                if (fm is null && body is null) throw new McpArgumentException("Nothing to save: give 'raw', 'front_matter' or 'body'.");
                return WithReview(_site.Content.Save(path, hash, fm, body));
            }));

        yield return Tool("move_page", "Move page",
            "Moves or renames a page. Relative links to it in other pages, its own relative links and the nav are updated.",
            Schema(("from", Str("Current docs-relative path."), true), ("to", Str("New docs-relative path."), true)),
            false, false, Write((a, _) => _site.Content.Move(ReqStr(a, "from"), ReqStr(a, "to"))));

        yield return Tool("delete_page", "Delete page",
            "Deletes a page and removes it from the nav. Links to it are not changed; call find_references first.",
            Schema(("path", Str("Docs-relative path."), true)),
            false, true, Write((a, _) => { _site.Content.Delete(ReqStr(a, "path")); return new { ok = true }; }));

        yield return Tool("set_nav", "Set navigation",
            "Replaces the nav in appsettings.json. Same shape as get_nav returns. An empty array removes the nav so it is built from folders.",
            Schema(("nav", new JsonObject { ["type"] = "array", ["description"] = "Nav entries.", ["items"] = new JsonObject { ["type"] = "object" } }, true)),
            false, false, Write((a, _) =>
            {
                if (a["nav"] is not JsonArray nav) throw new McpArgumentException("'nav' must be an array.");
                _site.Nav.Write((JsonArray)nav.DeepClone());
                return new { nav = _site.Nav.Read() };
            }));

        yield return Tool("rename_terms", "Rename or merge tags",
            "Renames tags or categories on every page. Several 'from' terms merge into 'to'.",
            Schema(("field", Enum("Which field.", TaxonomyService.Fields), true),
                   ("from", StrArray("Terms to rename."), true),
                   ("to", Str("New term."), true)),
            false, false, Write((a, _) => new { changed = _site.Taxonomy.Rename(ReqStr(a, "field"), ReqList(a, "from"), ReqStr(a, "to")) }));

        yield return Tool("delete_terms", "Delete tags",
            "Removes tags or categories from every page.",
            Schema(("field", Enum("Which field.", TaxonomyService.Fields), true), ("names", StrArray("Terms to remove."), true)),
            false, true, Write((a, _) => new { changed = _site.Taxonomy.Delete(ReqStr(a, "field"), ReqList(a, "names")) }));

        yield return Tool("assign_terms", "Assign tags",
            "Adds and removes tags or categories on the given pages.",
            Schema(("field", Enum("Which field.", TaxonomyService.Fields), true),
                   ("pages", StrArray("Docs-relative page paths."), true),
                   ("add", StrArray("Terms to add."), false),
                   ("remove", StrArray("Terms to remove."), false)),
            false, false, Write((a, _) => new { changed = _site.Taxonomy.Assign(ReqStr(a, "field"), ReqList(a, "pages"), OptList(a, "add"), OptList(a, "remove")) }));

        yield return Tool("convert_images_to_webp", "Convert images to WebP",
            "Converts PNG/JPEG/GIF/BMP/TIFF images to WebP, deletes the originals and updates every page that references them.",
            Schema(("paths", StrArray("Docs-relative image paths."), true),
                   ("quality", Int("WebP quality 1-100 (default 80)."), false),
                   ("max_width", Int("Downscale wider images to this width."), false)),
            false, true, Write(async (a, ct) => (object)await _site.Media.ConvertToWebpAsync(ReqList(a, "paths"), Math.Clamp(OptInt(a, "quality") ?? 80, 1, 100), OptInt(a, "max_width"), ct)));

        yield return Tool("resize_image", "Resize image",
            "Downscales an image in place to a maximum width.",
            Schema(("path", Str("Docs-relative image path."), true), ("max_width", Int("Maximum width in pixels."), true)),
            false, true, Write(async (a, ct) => (object)new { size = await _site.Media.ResizeAsync(ReqStr(a, "path"), OptInt(a, "max_width") ?? throw new McpArgumentException("'max_width' is required."), ct) }));

        yield return Tool("move_media", "Move media file",
            "Moves or renames a media file and updates every page that references it.",
            Schema(("from", Str("Current docs-relative path."), true), ("to", Str("New docs-relative path."), true)),
            false, false, Write((a, _) => new { updatedPages = _site.Media.Move(ReqStr(a, "from"), ReqStr(a, "to")) }));

        yield return Tool("write_stylesheet", "Write stylesheet",
            "Creates or replaces a .css file in the docs folder. Give 'path', or 'page' to write that page's own stylesheet (guide/setup.md -> guide/setup.css, loaded only on that page). Set site_wide true to add the file to extraCss so it loads on every page, false to remove it. Pass the hash from read_stylesheet when replacing a file. Page stylesheets load after site-wide ones.",
            Schema(("path", Str("Docs-relative .css path, e.g. 'assets/css/site.css'."), false),
                   ("page", Str("Docs-relative page path, for the page's own stylesheet."), false),
                   ("text", Str("Complete CSS text."), true),
                   ("hash", Str("Hash from read_stylesheet. Omit for a new file."), false),
                   ("site_wide", Bool("Add to (true) or remove from (false) extraCss. Omit to leave it."), false)),
            false, false, Write((a, _) => _site.Stylesheets.Save(StylesheetPath(a), OptStr(a, "hash"), ReqStr(a, "text"), OptBool(a, "site_wide"))));

        yield return Tool("delete_stylesheet", "Delete stylesheet",
            "Deletes a .css file from the docs folder and removes it from extraCss. extra_css front matter that lists it is not changed; list_stylesheets shows which pages do.",
            Schema(("path", Str("Docs-relative .css path."), false), ("page", Str("Docs-relative page path, for the page's own stylesheet."), false)),
            false, true, Write((a, _) => { _site.Stylesheets.Delete(StylesheetPath(a)); return new { ok = true }; }));

        yield return Tool("save_plugin", "Configure plugin",
            "Enables or disables a plugin and sets its options in appsettings.json. Adds the plugin when it is not configured. Omit 'options' to keep the current options.",
            Schema(("name", Str("Plugin name, e.g. 'blog'."), true),
                   ("enabled", Bool("On or off (default true)."), false),
                   ("options", Obj("Complete options object for the plugin."), false)),
            false, false, Write((a, _) =>
            {
                var name = ReqStr(a, "name");
                var options = a["options"] is JsonObject o ? (JsonObject)o.DeepClone()
                    : _site.Plugins.List().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Options;
                return _site.Plugins.Save(name, OptBool(a, "enabled") ?? true, options);
            }));

        yield return Tool("update_settings", "Update site settings",
            "Changes site settings and theme settings in appsettings.json. Only the given keys change; null removes a key. Site keys are listed by get_site (settingKeys); theme keys go in 'theme' (e.g. palette, features, font, logo, icon).",
            Schema(("settings", Obj("Keys to change, e.g. {\"siteName\": \"Docs\", \"theme\": {\"features\": [\"navigation.tabs\"]}}."), true)),
            false, false, Write((a, _) =>
            {
                if (a["settings"] is not JsonObject changes) throw new McpArgumentException("'settings' must be an object.");
                var merged = _site.Templates.ReadSettings();
                foreach (var (key, value) in changes)
                {
                    if (key.Equals("theme", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!TemplateService.SiteKeys.Contains(key, StringComparer.Ordinal))
                        throw new McpArgumentException($"'{key}' is not a site setting. Known keys: {string.Join(", ", TemplateService.SiteKeys)}, theme.");
                    merged[key] = value?.DeepClone();
                }
                if (changes["theme"] is JsonObject theme)
                {
                    var current = merged["theme"] as JsonObject ?? [];
                    foreach (var (key, value) in theme) current[key] = value?.DeepClone();
                    merged["theme"] = current.DeepClone();
                }
                _site.Templates.SaveSettings(merged);
                return _site.Templates.ReadSettings();
            }));
    }

    // --- Helpers ------------------------------------------------------------------------------

    /// <summary>In the stdio command, builds the site on first use and (with <paramref name="refresh"/>)
    /// again after a write, so URLs and the renderer's link map are current.</summary>
    private async Task EnsureBuiltAsync(bool refresh, CancellationToken ct)
    {
        if (!_ownsBuilds) return;
        if (_site.HasBuilt && !(refresh && _stale)) return;
        await _refresh.WaitAsync(ct);
        try
        {
            if (_site.HasBuilt && !(refresh && _stale)) return;
            var result = await _builder.BuildAsync(null, ct);
            _site.OnBuilt(result.Config, result.Site);
            if (result.Site is null)
                throw new InvalidOperationException("The site failed to build: " + string.Join("; ", result.Messages.Where(m => m.Level == "error").Select(m => m.Message)));
            _stale = false;
        }
        finally
        {
            _refresh.Release();
        }
    }

    private Func<JsonObject, CancellationToken, Task<object?>> Write(Func<JsonObject, CancellationToken, object?> handler) =>
        (a, ct) =>
        {
            var result = handler(a, ct);
            _stale = true;
            return Task.FromResult(result);
        };

    private Func<JsonObject, CancellationToken, Task<object?>> Write(Func<JsonObject, CancellationToken, Task<object>> handler) =>
        async (a, ct) =>
        {
            var result = await handler(a, ct);
            _stale = true;
            return result;
        };

    private static object WithReview(PageDocument page) => new { page, review = ContentReview.ReviewPage(page.Path, page.Body, page.FrontMatter) };

    private List<ReviewFinding> ReviewAll()
    {
        var findings = new List<ReviewFinding>(ContentReview.ReviewSite(_site));
        foreach (var path in _site.Content.AllPagePaths().Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var doc = _site.Content.Read(path);
                findings.AddRange(ContentReview.ReviewPage(doc.Path, doc.Body, doc.FrontMatter));
            }
            catch (CmsException) { /* unreadable page: skipped */ }
        }
        return findings;
    }

    private object AvailablePlugins()
    {
        var configured = _site.Plugins.List();
        return _site.Registry.Entries.GroupBy(e => e.Value)
            .Select(g => g.Select(e => e.Key).OrderBy(n => n.Contains('/') || n.Contains('.')).ThenBy(n => n.Length).First())
            .Where(name => !configured.Any(c => c.Enabled && c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            .Order(StringComparer.Ordinal)
            .Select(name => new { name, useWhen = FeatureMap.PluginUseWhen.GetValueOrDefault(name), docs = DocsTopicFor(name) });
    }

    private static string ConvertPrompt(string? source) => $"""
        Convert {(string.IsNullOrWhiteSpace(source) ? "the existing site" : source)} into this Netdocs site using built-in features, not raw HTML or template overrides.

        1. Inventory: call get_site, get_nav, list_plugins and list_blocks. Read read_docs cms/ai-authoring.
        2. Map the source: list its pages, menu structure and each recurring element (callouts, FAQs, tabs, columns, cards, buttons, galleries, tables, diagrams, posts, tags). Match each to the feature map below. Note anything with no built-in and ask before working around it.
        3. Configure first: set_nav for the menu and page order; save_plugin for needed plugins (blog, tags, search, redirects, glightbox, social...); update_settings for name, logo, palette, fonts and theme features. Put remaining look-and-feel in a site-wide stylesheet (write_stylesheet with site_wide true), not template overrides; styles for one page go in that page's own stylesheet (write_stylesheet with page).
        4. Pages: create_page / update_page in markdown with list_blocks syntax. Fix every review finding these return. Use search_icons for icons. Convert images with convert_images_to_webp.
        5. Check: review_site, then check_site, until both report nothing.

        {FeatureMap.Table}
        """;

    private static string AuthorPrompt(string path, string? topic) => $"""
        Write the Netdocs page {path}{(string.IsNullOrWhiteSpace(topic) ? "" : " about " + topic)}.

        1. Call list_blocks and get_site. Use those blocks (admonitions, tabs, grids, cards, buttons, icon shortcodes, Mermaid, code titles) instead of HTML.
        2. Save with create_page or update_page, then fix every review finding in the response.
        3. Add the page to the nav with set_nav if it should be in the menu.
        4. Preview with render_page and fix any broken links it lists.

        {FeatureMap.Table}
        """;

    private string StylesheetPath(JsonObject a)
    {
        if (OptStr(a, "path") is { Length: > 0 } path) return path;
        if (OptStr(a, "page") is { Length: > 0 } page) return _site.Stylesheets.PageStylesheetPath(page);
        throw new McpArgumentException("Give 'path' or 'page'.");
    }

    private string PagePath(JsonObject a)
    {
        if (OptStr(a, "path") is { Length: > 0 } path) return path;
        if (OptStr(a, "url") is { Length: > 0 } url)
        {
            var trimmed = url.Trim();
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var abs)) trimmed = abs.AbsolutePath;
            return _site.SourceForUrl(Uri.UnescapeDataString(trimmed)) ?? throw new CmsNotFoundException($"No source page for URL '{url}'.");
        }
        throw new McpArgumentException("Give 'path' or 'url'.");
    }

    /// <summary>Relative link and image targets in <paramref name="body"/> that do not exist under the docs folder.</summary>
    private List<object> BrokenLinks(string path, string body)
    {
        var result = new List<object>();
        foreach (var target in MarkdownLinkRewriter.Targets(body).Distinct(StringComparer.Ordinal))
        {
            var resolved = MarkdownLinkRewriter.Resolve(path, target);
            if (resolved is null)
            {
                result.Add(new { target, problem = "points outside the docs folder" });
                continue;
            }
            if (resolved.Length == 0) continue;
            var full = Path.Combine(_site.Workspace.DocsDir, resolved.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(full) || Directory.Exists(full)) continue;
            result.Add(new { target, resolved, problem = "file not found" });
        }
        return result;
    }

    private object ListPlugins()
    {
        var configured = _site.Plugins.List();
        var names = _site.Registry.Entries.GroupBy(e => e.Value).Select(g => g.Select(e => e.Key).OrderBy(n => n.Contains('/')).ThenBy(n => n.Length).ToList()).ToList();
        var extensions = _site.RendererOrNull?.Extensions ?? [];
        return new
        {
            configured = configured.Select(p => new
            {
                p.Name,
                p.Enabled,
                p.Options,
                known = _site.Registry.Contains(p.Name),
                docs = DocsTopicFor(p.Name),
            }),
            available = names
                .Where(n => !n.Any(name => configured.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))))
                .Select(n => new { name = n[0], aliases = n.Skip(1), docs = n.Select(DocsTopicFor).FirstOrDefault(d => d is not null) })
                .OrderBy(p => p.name, StringComparer.Ordinal),
            cmsExtensions = extensions.Select(e => new
            {
                e.Name,
                e.Info.Label,
                e.Info.Summary,
                e.Info.DocsUrl,
                options = e.Info.Options.Select(o => new { o.Key, o.Label, o.Type, o.Default, o.Hint, o.Choices }),
                e.Info.Fences,
            }),
        };
    }

    private static string? DocsTopicFor(string pluginName)
    {
        var name = pluginName.Contains('/') ? pluginName[(pluginName.LastIndexOf('/') + 1)..] : pluginName;
        name = name.Replace("-plugin", "", StringComparison.OrdinalIgnoreCase);
        var topic = "plugins/" + name.ToLowerInvariant();
        return DocsCatalog.Topics.Any(t => t.Topic == topic) ? topic : null;
    }

    // --- Schema and argument helpers -----------------------------------------------------------

    private static McpTool Tool(string name, string title, string description, JsonObject schema, bool readOnly, bool destructive,
        Func<JsonObject, CancellationToken, Task<object?>> handler) => new(name, title, description, schema, readOnly, destructive, handler);

    private static JsonObject Schema(params (string Name, JsonObject Schema, bool Required)[] properties)
    {
        var props = new JsonObject();
        var required = new JsonArray();
        foreach (var (name, schema, isRequired) in properties)
        {
            props[name] = schema;
            if (isRequired) required.Add(name);
        }
        var result = new JsonObject { ["type"] = "object", ["properties"] = props, ["additionalProperties"] = false };
        if (required.Count > 0) result["required"] = required;
        return result;
    }

    private static JsonObject Str(string description) => new() { ["type"] = "string", ["description"] = description };
    private static JsonObject Int(string description) => new() { ["type"] = "integer", ["description"] = description };
    private static JsonObject Bool(string description) => new() { ["type"] = "boolean", ["description"] = description };
    private static JsonObject Obj(string description) => new() { ["type"] = "object", ["description"] = description };
    private static JsonObject StrArray(string description) => new() { ["type"] = "array", ["description"] = description, ["items"] = new JsonObject { ["type"] = "string" } };
    private static JsonObject Enum(string description, IEnumerable<string> values) =>
        new() { ["type"] = "string", ["description"] = description, ["enum"] = new JsonArray([.. values.Select(v => (JsonNode)v)]) };

    private static string? OptStr(JsonObject a, string name) => a[name] switch
    {
        null => null,
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        _ => throw new McpArgumentException($"'{name}' must be a string."),
    };

    private static string ReqStr(JsonObject a, string name) =>
        OptStr(a, name) is { Length: > 0 } s ? s : throw new McpArgumentException($"'{name}' is required.");

    private static bool? OptBool(JsonObject a, string name) => a[name] switch
    {
        null => null,
        JsonValue v when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False => v.GetValue<bool>(),
        _ => throw new McpArgumentException($"'{name}' must be true or false."),
    };

    private static int? OptInt(JsonObject a, string name) => a[name] switch
    {
        null => null,
        JsonValue v when v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<int>(out var i) => i,
        JsonValue v when v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<double>(out var d) && d == Math.Floor(d) => (int)d,
        _ => throw new McpArgumentException($"'{name}' must be an integer."),
    };

    private static List<string> OptList(JsonObject a, string name) => a[name] switch
    {
        null => [],
        JsonArray arr => [.. arr.Select(n => n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : throw new McpArgumentException($"'{name}' must be an array of strings."))],
        _ => throw new McpArgumentException($"'{name}' must be an array of strings."),
    };

    private static List<string> ReqList(JsonObject a, string name) =>
        OptList(a, name) is { Count: > 0 } list ? list : throw new McpArgumentException($"'{name}' is required.");

    private static Dictionary<string, object?>? OptPlain(JsonObject a, string name)
    {
        var node = a[name];
        if (node is null) return null;
        if (node is not JsonObject) throw new McpArgumentException($"'{name}' must be an object.");
        return (Dictionary<string, object?>)Plain(JsonSerializer.SerializeToElement(node))!;
    }

    private static object? Plain(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().ToDictionary(p => p.Name, p => Plain(p.Value)),
        JsonValueKind.Array => e.EnumerateArray().Select(Plain).ToList(),
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.TryGetInt64(out var l) ? l : e.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };
}

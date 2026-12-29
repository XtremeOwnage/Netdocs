using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Netdocs.Abstractions;
using Netdocs.Core.Cms;
using Netdocs.Core.Configuration;
using Netdocs.Core.Mcp;
using Netdocs.Core.Plugins;
using Netdocs.Plugins;
using Xunit;

namespace Netdocs.Core.Tests;

public sealed partial class McpTests : IDisposable
{
    private readonly string _root;
    private readonly string _configPath;

    public McpTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ndmcp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "docs", "guide"));
        _configPath = Path.Combine(_root, "appsettings.json");
        File.WriteAllText(_configPath, """
            {
              "Netdocs": {
                "siteName": "Test site",
                "theme": { "name": "material", "features": ["navigation.tabs", "search.suggest"] },
                "nav": [ { "path": "index.md" }, { "title": "Guide", "children": [ { "path": "guide/setup.md" } ] } ]
              }
            }
            """);
        File.WriteAllText(Path.Combine(_root, "docs", "index.md"), "---\ntitle: Home\n---\n\n# Home\n\nSee [setup](guide/setup.md).\n");
        File.WriteAllText(Path.Combine(_root, "docs", "guide", "setup.md"), "# Setup\n\nBack [home](../index.md).\n");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private static PluginRegistry Registry() => new PluginRegistry().Register<SearchPlugin>("search").Register<TagsPlugin>("tags");

    private McpServer Server(bool readOnly = false, bool ownsBuilds = true)
    {
        var config = JsonConfigLoader.Load(_configPath);
        var options = new BuildOptions { IsServe = true, IncludeDrafts = true };
        var site = new CmsSite(_configPath, config, options, Registry(), NullLoggerFactory.Instance);
        var builder = new ScratchBuilder(_configPath, options, Registry, NullLoggerFactory.Instance, useRenderCache: false);
        return new McpServer(new NetdocsMcpTools(site, builder, readOnly, ownsBuilds), NullLoggerFactory.Instance);
    }

    private static async Task<JsonObject> Send(McpServer server, string method, JsonObject? parameters = null, int id = 1)
    {
        var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
        if (parameters is not null) request["params"] = parameters;
        return (JsonObject)(await server.HandleAsync(request.ToJsonString()))!;
    }

    private static async Task<(JsonNode? Value, string Text, bool IsError)> Call(McpServer server, string tool, JsonObject? args = null)
    {
        var response = await Send(server, "tools/call", new JsonObject { ["name"] = tool, ["arguments"] = args ?? [] });
        var result = response["result"]!;
        var text = result["content"]![0]!["text"]!.GetValue<string>();
        var isError = result["isError"]!.GetValue<bool>();
        JsonNode? value = null;
        if (!isError) try { value = JsonNode.Parse(text); } catch (System.Text.Json.JsonException) { }
        return (value, text, isError);
    }

    [Fact]
    public async Task Initialize_echoes_a_supported_version_and_falls_back_to_the_latest()
    {
        var server = Server();
        var known = await Send(server, "initialize", new JsonObject { ["protocolVersion"] = "2025-06-18" });
        Assert.Equal("2025-06-18", known["result"]!["protocolVersion"]!.GetValue<string>());
        Assert.Equal("netdocs", known["result"]!["serverInfo"]!["name"]!.GetValue<string>());
        Assert.NotNull(known["result"]!["capabilities"]!["tools"]);

        var unknown = await Send(server, "initialize", new JsonObject { ["protocolVersion"] = "1999-01-01" });
        Assert.Equal(McpServer.SupportedVersions[0], unknown["result"]!["protocolVersion"]!.GetValue<string>());
    }

    [Fact]
    public async Task Notifications_get_no_reply_and_errors_use_jsonrpc_codes()
    {
        var server = Server();
        Assert.Null(await server.HandleAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
        Assert.Equal(-32601, (await Send(server, "nope"))["error"]!["code"]!.GetValue<int>());
        Assert.Equal(-32700, (await server.HandleAsync("{not json"))!["error"]!["code"]!.GetValue<int>());
        var unknownTool = await Send(server, "tools/call", new JsonObject { ["name"] = "missing" });
        Assert.Equal(-32602, unknownTool["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task Batches_return_one_reply_per_request()
    {
        var reply = await Server().HandleAsync("""
            [{"jsonrpc":"2.0","id":1,"method":"ping"},{"jsonrpc":"2.0","method":"notifications/initialized"},{"jsonrpc":"2.0","id":2,"method":"ping"}]
            """);
        Assert.Equal(2, Assert.IsType<JsonArray>(reply).Count);
    }

    [Fact]
    public async Task Read_only_mode_lists_no_write_tools()
    {
        var all = (await Send(Server(), "tools/list"))["result"]!["tools"]!.AsArray();
        var readOnly = (await Send(Server(readOnly: true), "tools/list"))["result"]!["tools"]!.AsArray();
        Assert.Contains(all, t => t!["name"]!.GetValue<string>() == "update_page");
        Assert.DoesNotContain(readOnly, t => t!["name"]!.GetValue<string>() == "update_page");
        Assert.All(readOnly, t => Assert.True(t!["annotations"]!["readOnlyHint"]!.GetValue<bool>()));
        Assert.All(all, t => Assert.Equal("object", t!["inputSchema"]!["type"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Stdio_transport_reads_and_writes_one_message_per_line()
    {
        var input = new StringReader("""
            {"jsonrpc":"2.0","id":1,"method":"ping"}

            {"jsonrpc":"2.0","method":"notifications/initialized"}
            {"jsonrpc":"2.0","id":2,"method":"tools/list"}
            """);
        var output = new StringWriter();
        await McpStdio.RunAsync(Server(), input, output);
        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Equal(2, JsonNode.Parse(lines[1])!["id"]!.GetValue<int>());
    }

    [Fact]
    public async Task Pages_are_read_by_path_or_url_and_saves_check_the_hash()
    {
        var server = Server();
        var (page, _, _) = await Call(server, "read_page", new JsonObject { ["url"] = "guide/setup/" });
        Assert.Equal("guide/setup.md", page!["path"]!.GetValue<string>());
        var hash = page["hash"]!.GetValue<string>();

        var stale = await Call(server, "update_page", new JsonObject { ["path"] = "guide/setup.md", ["hash"] = "0000", ["body"] = "x" });
        Assert.True(stale.IsError);

        var saved = await Call(server, "update_page", new JsonObject { ["path"] = "guide/setup.md", ["hash"] = hash, ["body"] = "# Setup\n\nChanged.\n" });
        Assert.False(saved.IsError, saved.Text);
        Assert.Contains("Changed.", File.ReadAllText(Path.Combine(_root, "docs", "guide", "setup.md")));

        var missingArgs = await Call(server, "update_page", new JsonObject { ["path"] = "guide/setup.md" });
        Assert.True(missingArgs.IsError);
    }

    [Fact]
    public async Task Render_reports_links_to_missing_files()
    {
        var (result, text, isError) = await Call(Server(), "render_page", new JsonObject
        {
            ["path"] = "guide/new.md",
            ["body"] = "!!! note\n\n    Hi\n\n[ok](setup.md) [gone](missing.md) ![img](../img/none.png)\n",
            ["front_matter"] = new JsonObject(),
        });
        Assert.False(isError, text);
        Assert.Contains("admonition note", result!["html"]!.GetValue<string>());
        var broken = result["brokenLinks"]!.AsArray().Select(b => b!["target"]!.GetValue<string>()).ToList();
        Assert.Equal(["missing.md", "../img/none.png"], broken);
    }

    [Fact]
    public async Task Move_page_updates_links_and_nav()
    {
        var server = Server();
        var (moved, text, isError) = await Call(server, "move_page", new JsonObject { ["from"] = "guide/setup.md", ["to"] = "start/install.md" });
        Assert.False(isError, text);
        Assert.Equal(1, moved!["updatedPages"]!.GetValue<int>());
        Assert.Contains("(start/install.md)", File.ReadAllText(Path.Combine(_root, "docs", "index.md")));
        Assert.Contains("start/install.md", File.ReadAllText(_configPath));
    }

    [Fact]
    public async Task Update_settings_changes_only_the_given_keys()
    {
        var (_, text, isError) = await Call(Server(), "update_settings", new JsonObject
        {
            ["settings"] = new JsonObject { ["siteName"] = "Renamed", ["theme"] = new JsonObject { ["logo"] = "img/logo.png" } },
        });
        Assert.False(isError, text);
        var config = JsonConfigLoader.Load(_configPath);
        Assert.Equal("Renamed", config.SiteName);
        Assert.Contains("navigation.tabs", File.ReadAllText(_configPath));
        Assert.Contains("img/logo.png", File.ReadAllText(_configPath));

        var bad = await Call(Server(), "update_settings", new JsonObject { ["settings"] = new JsonObject { ["nope"] = 1 } });
        Assert.True(bad.IsError);
    }

    [Fact]
    public async Task Check_site_reports_broken_links_without_touching_the_output_folder()
    {
        File.AppendAllText(Path.Combine(_root, "docs", "index.md"), "\n[broken](nowhere.md)\n");
        var (result, text, isError) = await Call(Server(), "check_site");
        Assert.False(isError, text);
        Assert.False(result!["ok"]!.GetValue<bool>());
        Assert.Contains(result["warnings"]!.AsArray(), w => w!.GetValue<string>().Contains("nowhere.md"));
        Assert.False(Directory.Exists(Path.Combine(_root, "site")));
    }

    [Fact]
    public async Task Capability_tools_return_blocks_docs_and_icons()
    {
        var server = Server();
        var blocks = (await Call(server, "list_blocks")).Value!;
        Assert.Contains(blocks["blocks"]!.AsArray(), b => b!["id"]!.GetValue<string>() == "tabs");

        var topics = (await Call(server, "read_docs")).Value!["topics"]!.AsArray();
        Assert.Contains(topics, t => t!["topic"]!.GetValue<string>() == "reference/markdown-extensions");
        Assert.Contains(topics, t => t!["topic"]!.GetValue<string>() == "setup/migrating-from-mkdocs");
        Assert.Contains(topics, t => t!["topic"]!.GetValue<string>() == "index");
        var doc = await Call(server, "read_docs", new JsonObject { ["topic"] = "reference/markdown-extensions" });
        Assert.Contains("# Markdown extensions", doc.Text);
        Assert.True((await Call(server, "read_docs", new JsonObject { ["topic"] = "nope" })).IsError);

        var icons = (await Call(server, "search_icons", new JsonObject { ["query"] = "rocket", ["limit"] = 2 })).Value!.AsArray();
        Assert.Equal(2, icons.Count);
        Assert.StartsWith(":", icons[0]!["shortcode"]!.GetValue<string>());

        var plugins = (await Call(server, "list_plugins")).Value!;
        Assert.Contains(plugins["available"]!.AsArray(), p => p!["name"]!.GetValue<string>() == "tags" && p["docs"]!.GetValue<string>() == "plugins/tags");
    }

    [Fact]
    public void Block_catalog_matches_the_editor_insert_templates()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Netdocs.slnx"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        var ts = File.ReadAllText(Path.Combine(dir, "src", "Netdocs.Cms.Ui", "src", "shared", "markdown.ts"));
        var start = ts.IndexOf("export const insertTemplates", StringComparison.Ordinal);
        var end = ts.IndexOf("];", start, StringComparison.Ordinal);
        var ids = TemplateId().Matches(ts[start..end]).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(ids, BlockCatalog.Blocks.Select(b => b.Id).ToList());
    }

    [Fact]
    public void Agent_files_are_created_once_and_existing_files_are_kept()
    {
        var first = AgentFiles.Write(_root, "appsettings.json", force: false);
        Assert.All(first, r => Assert.Equal("created", r.Action));
        var mcp = JsonNode.Parse(File.ReadAllText(Path.Combine(_root, ".mcp.json")))!;
        Assert.Equal("mcp", mcp["mcpServers"]!["netdocs"]!["args"]![0]!.GetValue<string>());
        Assert.Contains("${workspaceFolder}/appsettings.json", File.ReadAllText(Path.Combine(_root, ".vscode", "mcp.json")));
        Assert.NotNull(JsonNode.Parse(File.ReadAllText(Path.Combine(_root, ".cursor", "mcp.json")))!["mcpServers"]!["netdocs"]);
        var agents = File.ReadAllText(Path.Combine(_root, "AGENTS.md"));
        Assert.Contains("list_blocks", agents);
        Assert.Contains("| Collapsible / FAQ |", agents);
        Assert.Contains("raw.githubusercontent.com/XtremeOwnage/Netdocs/main/docs-site/docs/", agents);
        Assert.Equal("@AGENTS.md\n", File.ReadAllText(Path.Combine(_root, "CLAUDE.md")));

        var second = AgentFiles.Write(_root, "appsettings.json", force: false);
        Assert.All(second, r => Assert.StartsWith("kept", r.Action));
        Assert.Single(Regex.Matches(File.ReadAllText(Path.Combine(_root, "AGENTS.md")), AgentFiles.Marker));

        var agentsPath = Path.Combine(_root, "AGENTS.md");
        File.WriteAllText(agentsPath, "# Mine\n\n" + AgentFiles.Marker + "\nold section\n" + AgentFiles.EndMarker + "\n\n## Kept\n");
        var forced = AgentFiles.Write(_root, "appsettings.json", force: true);
        Assert.Equal("updated Netdocs section", forced.Single(r => r.Path == agentsPath).Action);
        var updated = File.ReadAllText(agentsPath);
        Assert.StartsWith("# Mine\n\n" + AgentFiles.Marker, updated);
        Assert.DoesNotContain("old section", updated);
        Assert.EndsWith(AgentFiles.EndMarker + "\n\n## Kept\n", updated);
    }

    [Fact]
    public void Agent_files_merge_into_existing_files()
    {
        File.WriteAllText(Path.Combine(_root, ".mcp.json"), "{\n  // mine\n  \"mcpServers\": { \"other\": { \"command\": \"x\" } }\n}\n");
        File.WriteAllText(Path.Combine(_root, "AGENTS.md"), "# My rules\n\nBe brief.\n");
        File.WriteAllText(Path.Combine(_root, "CLAUDE.md"), "Project notes.\n");

        var results = AgentFiles.Write(_root, "site.json", force: false);
        Assert.Equal("added netdocs server", results[0].Action);
        var mcp = File.ReadAllText(Path.Combine(_root, ".mcp.json"));
        Assert.Contains("// mine", mcp);
        Assert.Contains("\"other\"", mcp);
        Assert.Equal("site.json", JsonSpanEditor.Get(mcp, "mcpServers", "netdocs", "args")![2]!.GetValue<string>());
        var agents = File.ReadAllText(Path.Combine(_root, "AGENTS.md"));
        Assert.StartsWith("# My rules\n\nBe brief.\n\n" + AgentFiles.Marker, agents);
        Assert.Equal("Project notes.\n\n@AGENTS.md\n", File.ReadAllText(Path.Combine(_root, "CLAUDE.md")));
    }

    [Fact]
    public void Review_flags_hand_built_html_and_editor_breaking_grids()
    {
        var body = """
            # Page

            <details><summary>Q</summary>A</details>

            <div class="note">Careful</div>

            <div class="grid cards ch-cards" markdown>
            - one
            </div>

            <style>.hero { color: red; }</style>

            ```html
            <table><tr><td>in a code block</td></tr></table>
            ```
            """;
        var rules = ContentReview.ReviewPage("p.md", body).Select(f => f.Rule).ToList();
        Assert.Contains("html-details", rules);
        Assert.Contains("html-callout", rules);
        Assert.Contains("grid-class", rules);
        Assert.Contains("wrapper-blank-lines", rules);
        Assert.Contains("html-style", rules);
        Assert.DoesNotContain("html-table", rules);
        Assert.DoesNotContain("no-title", rules);

        var clean = "# Page\n\n!!! note\n\n    Hi\n\n<div class=\"grid cards\" markdown>\n\n- one\n\n</div>\n";
        Assert.Empty(ContentReview.ReviewPage("p.md", clean));

        var html = string.Join("\n", Enumerable.Range(0, 10).Select(i => $"<p>Line {i}</p>"));
        Assert.Equal("mostly-html", ContentReview.ReviewPage("p.md", html)[0].Rule);
    }

    [Fact]
    public async Task Saves_return_review_findings_and_review_site_checks_the_nav()
    {
        var server = Server();
        var (saved, text, isError) = await Call(server, "create_page", new JsonObject { ["path"] = "extra.md", ["title"] = "Extra", ["body"] = "# Extra\n\n<table><tr><td>x</td></tr></table>\n" });
        Assert.False(isError, text);
        Assert.Equal("extra.md", saved!["page"]!["path"]!.GetValue<string>());
        Assert.Contains(saved["review"]!.AsArray(), f => f!["rule"]!.GetValue<string>() == "html-table");

        Directory.CreateDirectory(Path.Combine(_root, "overrides", "partials"));
        File.WriteAllText(Path.Combine(_root, "overrides", "partials", "tabs.html"), "<nav></nav>");
        var config = File.ReadAllText(_configPath).Replace("\"name\": \"material\",", "\"name\": \"material\", \"customDir\": \"overrides\",");
        File.WriteAllText(_configPath, config);
        server = Server();
        var site = (await Call(server, "review_site")).Value!.AsArray();
        Assert.Contains(site, f => f!["rule"]!.GetValue<string>() == "override-nav");
        Assert.Contains(site, f => f!["rule"]!.GetValue<string>() == "not-in-nav");
        Assert.Contains(site, f => f!["rule"]!.GetValue<string>() == "plugin-search");

        var info = (await Call(server, "get_site")).Value!;
        Assert.Contains(info["availablePlugins"]!.AsArray(), p => p!["name"]!.GetValue<string>() == "tags" && p["useWhen"] is not null);
    }

    [Fact]
    public async Task Prompts_are_listed_and_rendered()
    {
        var server = Server();
        var init = await Send(server, "initialize", new JsonObject());
        Assert.NotNull(init["result"]!["capabilities"]!["prompts"]);
        Assert.Contains("Feature map", init["result"]!["instructions"]!.GetValue<string>());
        var list = (await Send(server, "prompts/list"))["result"]!["prompts"]!.AsArray();
        Assert.Contains(list, p => p!["name"]!.GetValue<string>() == "convert_site");
        var got = await Send(server, "prompts/get", new JsonObject { ["name"] = "convert_site", ["arguments"] = new JsonObject { ["source"] = "https://example.com" } });
        Assert.Contains("https://example.com", got["result"]!["messages"]![0]!["content"]!["text"]!.GetValue<string>());
        var missing = await Send(server, "prompts/get", new JsonObject { ["name"] = "author_page" });
        Assert.Equal(-32602, missing["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task Stylesheet_tools_write_site_wide_and_page_css()
    {
        var server = Server();
        var site = await Call(server, "write_stylesheet", new JsonObject { ["path"] = "assets/css/site.css", ["text"] = "body{margin:0}", ["site_wide"] = true });
        Assert.False(site.IsError, site.Text);
        Assert.Equal(["assets/css/site.css"], JsonConfigLoader.Load(_configPath).ExtraCss);

        var page = await Call(server, "write_stylesheet", new JsonObject { ["page"] = "guide/setup.md", ["text"] = "h1{color:red}" });
        Assert.False(page.IsError, page.Text);
        Assert.Equal("guide/setup.css", page.Value!["path"]!.GetValue<string>());
        Assert.Equal("guide/setup.md", page.Value!["page"]!.GetValue<string>());

        var stale = await Call(server, "write_stylesheet", new JsonObject { ["page"] = "guide/setup.md", ["text"] = "h1{}", ["hash"] = "0000" });
        Assert.True(stale.IsError);

        var read = await Call(server, "read_stylesheet", new JsonObject { ["page"] = "guide/setup.md" });
        Assert.Equal("h1{color:red}", read.Value!["text"]!.GetValue<string>());

        File.WriteAllText(Path.Combine(_root, "docs", "index.md"), "---\ntitle: Home\nextra_css: [assets/css/site.css]\n---\n# Home\n");
        var list = await Call(server, "list_stylesheets");
        var files = list.Value!["files"]!.AsArray();
        var siteFile = files.Single(f => f!["path"]!.GetValue<string>() == "assets/css/site.css")!;
        Assert.True(siteFile["siteWide"]!.GetValue<bool>());
        Assert.Equal("index.md", siteFile["pages"]![0]!.GetValue<string>());

        Assert.True((await Call(server, "write_stylesheet", new JsonObject { ["path"] = "notes.txt", ["text"] = "" })).IsError);
        Assert.True((await Call(server, "write_stylesheet", new JsonObject { ["path"] = "../out.css", ["text"] = "" })).IsError);

        Assert.False((await Call(server, "delete_stylesheet", new JsonObject { ["path"] = "assets/css/site.css" })).IsError);
        Assert.Empty(JsonConfigLoader.Load(_configPath).ExtraCss);
        Assert.False(File.Exists(Path.Combine(_root, "docs", "assets", "css", "site.css")));
    }

    [Fact]
    public void Mcp_settings_default_on_and_can_be_turned_off()
    {
        var defaults = JsonConfigLoader.Load(_configPath).Mcp;
        Assert.True(defaults.Enabled);
        Assert.False(defaults.ReadOnly);
        File.WriteAllText(_configPath, File.ReadAllText(_configPath).Replace("\"siteName\": \"Test site\",", "\"siteName\": \"Test site\", \"mcp\": { \"enabled\": false, \"readOnly\": true },"));
        var off = JsonConfigLoader.Load(_configPath).Mcp;
        Assert.False(off.Enabled);
        Assert.True(off.ReadOnly);
    }

    [GeneratedRegex(@"\{ id: '([^']+)'")]
    private static partial Regex TemplateId();
}

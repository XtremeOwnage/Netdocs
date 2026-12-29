using System.Text.Json.Nodes;
using Netdocs.Core.Cms;

namespace Netdocs.Core.Mcp;

/// <summary>A file <see cref="AgentFiles.Write"/> looked at, and what it did.</summary>
public sealed record AgentFileResult(string Path, string Action);

/// <summary>
/// Writes the files AI clients read to find the Netdocs MCP server and site conventions:
/// <c>.mcp.json</c>, <c>.cursor/mcp.json</c>, <c>.vscode/mcp.json</c>, <c>AGENTS.md</c> and <c>CLAUDE.md</c>.
/// Existing files are kept: the server entry is added to a JSON file that lacks it, and the
/// Netdocs section is appended to markdown files that lack it.
/// </summary>
public static class AgentFiles
{
    public const string ServerName = "netdocs";
    public const string Marker = "<!-- netdocs:agents -->";

    /// <param name="projectRoot">Folder that holds the site's config file.</param>
    /// <param name="configFileName">The config file name, e.g. <c>appsettings.json</c>.</param>
    /// <param name="force">Replace an existing <c>netdocs</c> server entry.</param>
    public static IReadOnlyList<AgentFileResult> Write(string projectRoot, string configFileName, bool force)
    {
        projectRoot = Path.GetFullPath(projectRoot);
        var results = new List<AgentFileResult>
        {
            WriteServer(Path.Combine(projectRoot, ".mcp.json"), "mcpServers", new JsonObject
            {
                ["command"] = "netdocs",
                ["args"] = new JsonArray("mcp", "--config", configFileName),
            }, force),
            WriteServer(Path.Combine(projectRoot, ".cursor", "mcp.json"), "mcpServers", new JsonObject
            {
                ["command"] = "netdocs",
                ["args"] = new JsonArray("mcp", "--config", "${workspaceFolder}/" + configFileName),
            }, force),
            WriteServer(Path.Combine(projectRoot, ".vscode", "mcp.json"), "servers", new JsonObject
            {
                ["type"] = "stdio",
                ["command"] = "netdocs",
                ["args"] = new JsonArray("mcp", "--config", "${workspaceFolder}/" + configFileName),
            }, force),
            WriteMarkdown(Path.Combine(projectRoot, "AGENTS.md"), AgentsSection(configFileName), m => m.Contains(Marker, StringComparison.Ordinal)),
            WriteMarkdown(Path.Combine(projectRoot, "CLAUDE.md"), "@AGENTS.md\n", m => m.Contains("AGENTS.md", StringComparison.Ordinal)),
        };
        return results;
    }

    private static AgentFileResult WriteServer(string path, string section, JsonObject entry, bool force)
    {
        if (!File.Exists(path))
        {
            var json = new JsonObject { [section] = new JsonObject { [ServerName] = entry } };
            CmsWorkspace.WriteText(path, json.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n");
            return new AgentFileResult(path, "created");
        }
        var text = File.ReadAllText(path);
        JsonNode? existing;
        try
        {
            existing = JsonSpanEditor.Get(text, section, ServerName);
        }
        catch (System.Text.Json.JsonException)
        {
            return new AgentFileResult(path, "skipped (not valid JSON)");
        }
        if (existing is not null && !force) return new AgentFileResult(path, "kept (already has a netdocs server)");
        CmsWorkspace.WriteText(path, JsonSpanEditor.Set(text, entry, section, ServerName));
        return new AgentFileResult(path, existing is null ? "added netdocs server" : "replaced netdocs server");
    }

    private static AgentFileResult WriteMarkdown(string path, string content, Func<string, bool> hasIt)
    {
        if (!File.Exists(path))
        {
            CmsWorkspace.WriteText(path, content);
            return new AgentFileResult(path, "created");
        }
        var text = File.ReadAllText(path);
        if (hasIt(text)) return new AgentFileResult(path, "kept (already set up)");
        var separator = text.Length == 0 || text.EndsWith("\n\n", StringComparison.Ordinal) ? "" : text.EndsWith('\n') ? "\n" : "\n\n";
        CmsWorkspace.WriteText(path, text + separator + content);
        return new AgentFileResult(path, "appended");
    }

    private static string AgentsSection(string configFileName) => $"""
        {Marker}
        # Netdocs site

        This folder is a [Netdocs](https://github.com/XtremeOwnage/Netdocs) documentation site (Material for MkDocs style). Config: `{configFileName}` (JSONC; keep comments). Pages are markdown under `docsDir` (default `docs/`).

        Use the built-in features below instead of HTML, custom templates or hand-built menus. Turn on a plugin or theme feature rather than imitating it.

        ## First steps

        1. Use the `netdocs` MCP server when available (registered in `.mcp.json`, `.cursor/mcp.json`, `.vscode/mcp.json`; command `netdocs mcp`).
        2. Before editing: `get_site` (settings, enabled and available plugins), `get_nav`, `list_blocks`.
        3. Set the menu with `set_nav`. Enable plugins with `save_plugin` and theme options with `update_settings`.
        4. Write pages in markdown with the blocks from `list_blocks`. `read_docs` has the full syntax reference.
        5. Move pages with `move_page` (links and nav follow). Check each page with `review_page`; `update_page` also returns review findings.
        6. Finish with `check_site`: no broken links and no review findings left.

        Converting an existing site: `read_docs` topic `cms/ai-authoring`, or the `convert_site` prompt.
        Without the MCP server: `netdocs build --strict`, `netdocs serve` (http://localhost:8000).

        ## Feature map

        {FeatureMap.Table}
        """;
}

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

        This folder is a [Netdocs](https://github.com/XtremeOwnage/Netdocs) documentation site. Config: `{configFileName}`.
        Pages are markdown under the folder set by `docsDir` (default `docs/`).

        - Use the `netdocs` MCP server (`netdocs mcp`) when it is available. It is registered in `.mcp.json`, `.cursor/mcp.json` and `.vscode/mcp.json`.
        - Before writing markup, call `list_blocks` and `read_docs`. Use the built-in syntax (admonitions, content tabs, grids, cards, icon shortcodes, plugin blocks) instead of raw HTML.
        - Use `search_icons` for icon shortcodes such as `:material-rocket-launch:`.
        - Rename or move pages with `move_page` so links and the nav are updated.
        - Preview with `render_page`. Run `check_site` after changes to find broken links and anchors.
        - Without the MCP server: `netdocs build --strict` builds and fails on warnings; `netdocs serve` previews at http://localhost:8000.
        - Nav, plugins and theme settings live in `{configFileName}` under `Netdocs`. It is JSONC; keep comments.

        """;
}

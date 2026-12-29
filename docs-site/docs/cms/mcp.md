---
title: MCP server
description: Let AI clients read, edit, render and check a Netdocs site over the Model Context Protocol.
---

# MCP server

Netdocs includes a [Model Context Protocol](https://modelcontextprotocol.io/) server, so AI clients
(Claude Code, Claude Desktop, VS Code and others) can work on a site with the same operations the
[CMS](index.md) uses. It runs two ways:

| Mode | Command | Transport |
|---|---|---|
| Standalone | `netdocs mcp` | stdio. The client starts the process. No port or running server. |
| With the dev server | `netdocs serve` | Streamable HTTP at `http://localhost:8000/__mcp`. Works on the site you have open; changes trigger the normal rebuild and live reload. |

Both expose the same tools. Git operations (commit, push, branches) are not exposed.

## Turning it off

```json
"Netdocs": {
  "mcp": {
    "enabled": false,  // refuses netdocs mcp and leaves /__mcp out of netdocs serve
    "readOnly": false  // true: only tools that do not write files
  }
}
```

`netdocs serve --no-mcp` turns the endpoint off for one run, and `--read-only` limits either mode to
read tools.

## Setup

Run this in the site folder (next to `appsettings.json`):

```bash
netdocs mcp init
```

It writes the files AI clients read on their own:

| File | Read by | Contents |
|---|---|---|
| `.mcp.json` | Claude Code and other clients that read a project `.mcp.json` | Registers `netdocs mcp` for the site. |
| `.cursor/mcp.json` | Cursor | The same, in Cursor's project location. |
| `.vscode/mcp.json` | VS Code | The same, in VS Code's format. |
| `AGENTS.md` | Codex, Copilot, Cursor and other agents | First steps and the [feature map](ai-authoring.md#feature-map): which built-in to use for each need instead of HTML, template overrides or hand-built menus. |
| `CLAUDE.md` | Claude Code | `@AGENTS.md`, which loads `AGENTS.md`. |

Existing files are kept. The `netdocs` server entry is added to a JSON file that lacks it, and the
Netdocs section is appended to an `AGENTS.md` or `CLAUDE.md` that lacks it. `--force` replaces an
existing `netdocs` server entry and the Netdocs section of `AGENTS.md` (run it after upgrading
Netdocs). `netdocs new` writes the same files; pass `--no-agent-files` to skip
them.

When the site is in a subfolder of the repository, clients opened at the repository root do not see
these files. Move them to the root and change the config path in the `args`.

To register the server by hand:

=== "Claude Code"

    ```bash
    # stdio
    claude mcp add netdocs -- netdocs mcp --config /path/to/site/appsettings.json

    # or, while netdocs serve is running
    claude mcp add --transport http netdocs http://localhost:8000/__mcp
    ```

=== "JSON config"

    Clients that read an `mcpServers` file (Claude Desktop, `.mcp.json`, `.cursor/mcp.json`):

    ```json
    {
      "mcpServers": {
        "netdocs": {
          "command": "netdocs",
          "args": ["mcp", "--config", "/path/to/site/appsettings.json"]
        }
      }
    }
    ```

=== "VS Code"

    `.vscode/mcp.json`:

    ```json
    {
      "servers": {
        "netdocs": {
          "type": "stdio",
          "command": "netdocs",
          "args": ["mcp", "--config", "${workspaceFolder}/appsettings.json"]
        }
      }
    }
    ```

`netdocs mcp` finds `appsettings.json` in the working directory when `--config` is omitted.
Add `--read-only` to expose only the tools that do not write files.

## Tools

### Capabilities

| Tool | Returns |
|---|---|
| `get_site` | Site name, folders, theme settings, enabled markdown extensions, configured plugins, supported theme features and palette colors. |
| `list_plugins` | Configured plugins with options, the other built-in plugins, and the docs topic for each. |
| `list_blocks` | Markdown for the blocks the visual editor inserts (admonitions, tabs, grids, cards, code, Mermaid, math, timeline) and blocks from plugins. |
| `search_icons` | Icon shortcodes such as `:material-rocket-launch:` from the bundled icon sets. |
| `read_docs` | Every page of the Netdocs docs, bundled with the executable. |

### Review

| Tool | Does |
|---|---|
| `review_page` | Lists hand-built HTML in a page that has a built-in, and grid markup the visual editor cannot parse. Each finding names the fix. |
| `review_site` | Reviews every page, plus the nav, template overrides, hand-built menus, and plugins the content needs. |

`create_page` and `update_page` return the same findings for the saved page. See
[Working with AI agents](ai-authoring.md) for the rules and the feature map.

### Prompts

| Prompt | Does |
|---|---|
| `convert_site` | Steps for moving an existing site onto Netdocs with built-in features. |
| `author_page` | Steps for writing one page with built-in blocks. |

### Pages

| Tool | Does |
|---|---|
| `list_pages` | Lists pages with title, URL, tags, categories, date, draft flag and nav membership. |
| `read_page` | Reads a page by docs path or site URL: front matter, body, raw text and a hash. |
| `find_references` | Lists pages that link to a page or media file. |
| `create_page` | Creates a page, optionally adding it to the nav. |
| `update_page` | Saves front matter and/or body, or the raw file. Pass the hash from `read_page` to refuse a save over a change made elsewhere. |
| `move_page` | Moves or renames a page and updates links to it and the nav. |
| `delete_page` | Deletes a page and removes it from the nav. |

### Stylesheets

| Tool | Does |
|---|---|
| `list_stylesheets` | Lists `.css` files in the docs folder and where each loads: every page (`extraCss`), its own page, or pages that list it in `extra_css`. |
| `read_stylesheet` | Reads a stylesheet by path, or a page's own stylesheet by page path. Returns the text and a hash. |
| `write_stylesheet` | Creates or replaces a stylesheet. `page` writes the page's own stylesheet; `site_wide` adds it to or removes it from `extraCss`. |
| `delete_stylesheet` | Deletes a stylesheet and its `extraCss` entry. |

See [Custom CSS](../reference/custom-css.md).

### Rendering and checks

| Tool | Does |
|---|---|
| `render_page` | Renders saved or unsaved markdown with the site's pipeline and plugins. Returns the HTML and relative links or images that point at missing files. |
| `check_site` | Builds the whole site into a temp folder with link and anchor [validation](../reference/validation.md) on, and returns the warnings, errors and `review_site` findings. Optional orphan-page and unused-image checks. The site's output folder is not touched. |

### Site

| Tool | Does |
|---|---|
| `get_nav`, `set_nav` | Reads or replaces the nav in `appsettings.json`. |
| `list_terms`, `rename_terms`, `delete_terms`, `assign_terms` | Tags and categories: usage, near-duplicates, rename/merge, remove, bulk assign. |
| `list_media`, `move_media` | Media files with sizes and reference counts; moving a file updates the pages that use it. |
| `convert_images_to_webp`, `resize_image` | Converts images to WebP and updates references; downscales an image in place. |
| `save_plugin` | Turns a plugin on or off and sets its options. |
| `update_settings` | Changes site and theme settings. Only the given keys change. |

Edits to `appsettings.json` replace only the changed keys, so comments and layout in the rest of the
file are kept.

## Security

- All paths are limited to the site's project folder.
- `netdocs mcp` only talks to the process that started it.
- The `/__mcp` endpoint listens on localhost only, refuses requests
  whose `Host` or `Origin` is not localhost, and only accepts `application/json`, so web pages open
  in a browser cannot call it.

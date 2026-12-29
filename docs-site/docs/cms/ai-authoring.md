---
title: Working with AI agents
description: How AI agents should build and convert Netdocs sites with built-in features.
---

# Working with AI agents

Netdocs tells AI agents which built-in features to use and reports where they wrote by hand
something Netdocs already has. It does this in three places:

- `AGENTS.md` and the MCP server's startup instructions carry the feature map below and a
  first-steps list. Agents load both without being asked. `netdocs mcp init` and `netdocs new`
  write `AGENTS.md`; see [MCP server](mcp.md#setup).
- `create_page` and `update_page` return review findings for the saved page, and `review_page`,
  `review_site` and `check_site` report them on demand. Each finding names the built-in to use.
- The `convert_site` and `author_page` MCP prompts give a step-by-step workflow.

## Where agents look things up

`AGENTS.md` and the MCP instructions list these, most efficient first:

1. `read_docs`: every page of this site, bundled with the installed version. Works offline.
2. Without the MCP server, or for docs newer than the installed version, the raw markdown on GitHub:
   `https://raw.githubusercontent.com/XtremeOwnage/Netdocs/main/docs-site/docs/<topic>.md`. It is
   plain text and smaller than the rendered pages.
3. The [source](https://github.com/XtremeOwnage/Netdocs): plugins in `src/Netdocs.Plugins`, the
   markdown pipeline in `src/Netdocs.Core/Markdown`, config keys in
   `src/Netdocs.Abstractions/SiteConfig.cs`, theme templates in `src/Netdocs.Theme.Material`.
4. This site, for viewing rendered examples.

Material for MkDocs docs come last, since the config format and plugin set differ.

## Converting an existing site

1. **Inventory.** Call `get_site`, `get_nav`, `list_plugins` and `list_blocks` to see what is set up
   and what can be turned on.
2. **Map.** List the source site's pages, menu and recurring elements (callouts, FAQs, tabs,
   columns, cards, buttons, galleries, tables, diagrams, posts, tags), and match each to the feature
   map. Ask before working around something that has no built-in.
3. **Configure.** Set the menu with `set_nav`. Turn on plugins with `save_plugin` (blog, tags,
   search, redirects, glightbox, social). Set name, logo, palette, fonts and theme features with
   `update_settings`. Put the rest of the look in a site-wide stylesheet (`write_stylesheet` with
   `site_wide: true`), and styles for a single page in that page's own stylesheet
   (`write_stylesheet` with `page`). See [Custom CSS](../reference/custom-css.md).
4. **Pages.** Write markdown with the blocks from `list_blocks`, and fix the review findings each
   save returns. Find icons with `search_icons`, and convert images with `convert_images_to_webp`.
5. **Check.** Run `review_site`, then `check_site`, until both report nothing.

## Feature map

| Need | Use | Not |
|---|---|---|
| Site menu, sections, page order | `nav` in the config (`get_nav` / `set_nav`); theme features `navigation.tabs`, `navigation.sections`, `navigation.indexes` | A hand-built menu, `extra.*` menu keys, template overrides |
| Callout, note, warning | `!!! note "Title"` ([admonitions](../reference/admonitions-and-tabs.md)) | `<div class="note">` |
| Collapsible / FAQ | `??? question "Q"` (closed), `???+` (open) | `<details>` |
| Tabs | `=== "Tab"` blocks | Tab markup, JS |
| Columns, feature boxes, link panels | `<div class="grid" markdown>` / `<div class="grid cards" markdown>` ([grids](../reference/grids.md)) | Extra classes on the wrapper, flex/CSS grid HTML |
| Button | `[Label](page.md){ .md-button .md-button--primary }` | `<a class="btn">`, `<button>` |
| Icon | `:material-name:` shortcodes (`search_icons`) | Inline `<svg>` |
| Image size, caption, zoom | `{ width="400" }`, `^^^` figures, the [glightbox](../plugins/glightbox.md) plugin | `<img style=...>` |
| Table | Pipe tables; [table-reader](../plugins/table-reader.md) for data files | `<table>` |
| Diagram | ` ```mermaid ` blocks ([Mermaid](../reference/mermaid.md)) | Diagram images, `<div class="mermaid">` |
| Code | Fences with `title`, `linenums`, `hl_lines` ([code blocks](../reference/code-blocks.md)) | `<pre>` |
| Posts, tags, feeds, old URLs | [blog](../plugins/blog.md), [tags](../plugins/tags.md), [rss](../plugins/rss.md), [redirects](../plugins/redirects.md) | Hand-made index pages |
| Colors, fonts, logo, dark mode | [Theme settings](../reference/theme.md) | Overriding `main.html` |
| Custom look, every page | A stylesheet in `extraCss` plus `{ .class }` attributes ([Custom CSS](../reference/custom-css.md)) | Inline styles, `<style>` blocks, replacing templates |
| Custom look, one page | `page.css` next to `page.md`; shared by a few pages: `extra_css` front matter | Inline styles, `<style>` blocks |

## Review findings

| Rule | Flags |
|---|---|
| `mostly-html` | 40% or more of a page's content lines are HTML. |
| `html-details`, `html-callout`, `html-tabs`, `html-table`, `html-button`, `html-svg`, `html-mermaid`, `html-text` | HTML that has a built-in equivalent. |
| `inline-style`, `html-style`, `html-script` | Inline styles, `<style>` blocks or scripts in page content. |
| `grid-class` | A grid wrapper whose class is not exactly `grid` or `grid cards`. The visual editor shows it as raw markdown. |
| `grid-markdown` | A grid wrapper without the `markdown` attribute, so its content is not parsed. |
| `wrapper-blank-lines` | A `markdown` wrapper without blank lines inside it, so the editor cannot split its blocks. |
| `no-title` | No `title` and no `#` heading. |
| `nav-unset`, `not-in-nav` | No `nav`, or pages missing from it. |
| `override-main`, `override-base` | `main.html` or `base.html` is overridden. |
| `override-nav` | A header, tabs or nav partial is overridden. |
| `custom-menu` | An `extra.*` key that looks like a menu. |
| `plugin-tags`, `plugin-blog`, `plugin-search` | Content that needs a plugin that is off. |
| `html-pages` | `.html` files in the docs folder. |

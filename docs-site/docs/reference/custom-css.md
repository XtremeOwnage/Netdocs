---
title: Custom CSS
description: Site-wide stylesheets, a stylesheet for one page, and stylesheets shared by a few pages.
icon: language-css-3
---

# Custom CSS

Stylesheets load in this order, so later rules win:

1. The theme.
2. Site-wide stylesheets from `extraCss`, in the order listed.
3. Plugin stylesheets.
4. The page's `extra_css` front matter entries, in the order listed.
5. The page's own stylesheet.

Style content by adding classes with `{ .my-class }` ([attribute lists](markdown-extensions.md))
and targeting them in a stylesheet. Avoid inline `style=` attributes and `<style>` blocks in pages;
the [AI review](../cms/ai-authoring.md#review-findings) flags both.

## Every page

List the file in `extraCss` in `appsettings.json`. Paths are relative to the docs folder; remote
URLs are allowed.

```json
{
  "Netdocs": {
    "extraCss": ["assets/css/site.css", "https://cdn.example.com/font.css"]
  }
}
```

## One page

Put a `.css` file next to the page with the same name. It loads on that page only.

```text
docs/
  guide/
    setup.md
    setup.css    <- loads only on guide/setup/
```

No configuration is needed. `index.md` uses `index.css`. Moving or deleting the page in the CMS
moves or deletes its stylesheet with it.

## A few pages

List a shared file in each page's front matter:

```yaml
---
title: Landing
extra_css:
  - assets/css/landing.css
---
```

- Paths are relative to the docs folder, like `extraCss`.
- Paths that start with `./` or `../` are relative to the page's folder.
- Remote URLs are allowed.
- A single string works as well as a list.

The build warns when a local entry does not exist in the docs folder.

## Editing in the CMS

- **Stylesheets** lists every `.css` file in the docs folder and where it loads. It edits files with
  a live preview, creates and deletes them, and turns **Load on every page** on or off (`extraCss`).
- The page editor's **Page CSS** view edits the page's own stylesheet with a live preview of that
  page. The file is created on the first save.
- **Extra stylesheets** in the page settings edits `extra_css`.

## MCP tools

`list_stylesheets`, `read_stylesheet`, `write_stylesheet` and `delete_stylesheet` do the same from an
AI agent. `write_stylesheet` with `page` writes the page's own stylesheet; with `site_wide: true` it
adds the file to `extraCss`. See [MCP server](../cms/mcp.md#stylesheets).

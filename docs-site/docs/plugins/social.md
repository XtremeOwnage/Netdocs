---
title: social
---

# social

Generates Material-style **Open Graph social cards** for each page using
[ImageSharp](https://github.com/SixLabors/ImageSharp). Cards default to 1200×630 PNG, are
colored from the theme palette, and are referenced via `og:image` / `twitter:image` meta tags.

## Layout

- Header: logo and site name.
- Accent rule, then the page title and description. The title size is reduced to fit
  `title_max_lines`; the description is cut at `description_max_lines`.
- Footer: `site_url` host.
- Page image: drawn behind the text, darkened toward the right, when the page has one.

### Page image

The card uses the page's `cover` front matter, or else the first local image in the page
content. Remote images, SVGs, images under 300×200 pixels and images sized under 200 pixels in
the markup (`{ width=20 }`) are skipped. `cover` is resolved against the page's folder, then
the docs folder.

```yaml
---
cover: images/rack.jpg
---
```

## Behaviour

- Runs on **build and serve**. Cards are cached by file existence, so a serve session
  only generates missing cards once (on the first build); later incremental rebuilds skip
  them. Large sites that don't want that one-time cost on serve can set
  `enabled_on_serve: false`.
- Background/accent colors are derived from the theme `palette` (`primary` / `accent`)
  unless you override them.
- The `og:image` / `twitter:image` meta tags are only emitted when a card will actually
  exist. Without this plugin (or with `cards: false`) a page has no image tags at all,
  unless it sets one itself — see [per-page overrides](#per-page-overrides).

## Options

| Option | Type | Default | Description |
|---|---|---|---|
| `cards` | bool | `true` | Master switch. `false` disables generation and suppresses the image meta tags. |
| `cache` | bool | `true` | Reuse previously generated cards when unchanged. |
| `enabled_on_serve` | bool | `true` | Generate cards during `serve`. Set `false` to skip on serve (build/production still generates). |
| `cards_dir` | string | `assets/social` | Output directory, relative to the site root. |
| `cards_layout` | string | `default` | Layout name, or a path to a `.yml`/`.json` layout file relative to the project root. See [layouts](#layouts). |
| `format` | string | `png` | Image format: `png`, `jpeg`, or `webp`. |
| `quality` | int | `90` | Encoder quality (1–100) for `jpeg` / `webp`. Ignored for `png`. |

### `cards_layout_options`

| Option | Type | Default | Description |
|---|---|---|---|
| `width` | int | `1200` | Card width in pixels. |
| `height` | int | `630` | Card height in pixels. |
| `background_color` | color | `#111214` | Card background. |
| `background_image` | path | – | Full-bleed image drawn behind the text, scaled to cover. Relative to the project root. |
| `background_overlay` | int | `55` | Opacity (0–100) of the background color drawn over a background or page image. |
| `gradient` | bool | `false` | Darken the background toward the bottom-right corner. |
| `color` | color | `#fafafa` | Title color. |
| `description_color` | color | `#8c9196` | Description color. |
| `site_name_color` | color | `#cdcdcd` | Site name color. |
| `url_color` | color | `#6e7378` | URL color. |
| `accent_color` | color | theme `accent` | Color of the rule above the title (or the left bar). |
| `accent_width` | int | `0` | Width of a bar down the left edge. `0` draws a short rule above the title instead. |
| `padding` | int | `68` | Space between the card edge and its content. |
| `title_font_size` | int | `80` | Largest title size in points. Long titles step down to `title_min_font_size`. |
| `title_min_font_size` | int | `44` | Smallest title size. Text that still does not fit is cut with an ellipsis. |
| `title_max_lines` | int | `3` | Maximum title lines. |
| `description_font_size` | int | `28` | Description size in points. |
| `description_max_lines` | int | `2` | Maximum description lines, cut at a word with an ellipsis. |
| `site_name_font_size` | int | `27` | Site name size in points. |
| `page_image` | bool | `true` | Draw the page's image behind the text, darkened. See [page image](#page-image). |
| `show_url` | bool | `true` | Show the `site_url` host and path in the bottom-left corner. |
| `font_family` | string | – | Preferred installed font family (e.g. `Roboto`). |
| `font_path` | path | – | Explicit `.ttf`/`.otf` file, relative to the project root. Wins over `font_family` and needs nothing installed on the machine — the reliable choice for containers and CI. |
| `logo` | path or `false` | theme `logo` | Image drawn before the site name, relative to the project root. Defaults to the theme logo when it is a PNG, JPEG or WebP. `false` hides it. |
| `logo_size` | int | `52` | Logo height (and max width) in pixels. |
| `logo_background` | color or `none` | `#ffffff` | Circle drawn behind the logo, for dark icons on a dark card. `none` draws the logo as-is. |
| `title` | string | page title | Static title for every card. |
| `description` | string | page/site description | Static description for every card. |
| `description_length` | int | `180` | Truncate the description at this many characters. |

**Colors** accept hex (`#101820`), CSS color functions and names understood by ImageSharp,
and the [Material palette names](../reference/theme.md) used elsewhere in the theme
(`indigo`, `blue-grey`, …). An unparseable value falls back to the default rather than
failing the build — likewise, a `logo`, `background_image` or `font_path` that cannot be
read is logged as a warning and skipped.

### Minimal

```json
{ "name": "social" }
```

### Fully configured

```json
{
  "name": "social",
  "options": {
    "cards": true,
    "cache": true,
    "enabled_on_serve": false,
    "cards_dir": "assets/social",
    "format": "jpeg",
    "quality": 85,
    "cards_layout_options": {
      "width": 1200,
      "height": 630,
      "background_color": "#101820",
      "color": "#ffffff",
      "description_color": "#c9ccd1",
      "accent_color": "amber",
      "accent_width": 20,
      "font_path": "docs/assets/fonts/Inter-Regular.ttf",
      "logo": "docs/assets/logo.png",
      "logo_size": 80,
      "description_length": 140
    }
  }
}
```

## Layouts

A card is drawn from a layout file: an ordered list of layers. The built-in layout is
`partials/social/default.yml` in the theme. To change it, copy it to
`<custom_dir>/partials/social/default.yml`. To keep several, save them under other names in
the same folder and set `cards_layout` to the name. `cards_layout` also accepts a file path.
JSON works as well as YAML.

```yaml
layers:
  - type: rect
    color: background

  - type: image
    source: page_image
    when: has_page_image

  - type: rect
    when: has_page_image
    color: background
    opacity: 0.6

  - id: title
    type: text
    content: "{{ title }}"
    x: left
    y: 200
    width: width - left - padding
    size: 80
    min_size: 44
    max_lines: 3
    weight: bold
    color: title_color

  - type: text
    content: "{{ page.category | string.upcase }}"
    x: left
    y: bottom("title") + 20
    size: 24
    color: accent
```

### Layer types

| Type | Fields |
|---|---|
| `rect` | `x`, `y`, `width`, `height`, `color`, `opacity`, `radius`, `gradient` (`from`, `to`, `from_opacity`, `to_opacity`, `direction`: `horizontal`, `vertical`, `diagonal`) |
| `image` | `source` (`page_image`, `background_image`, `logo`, or a path relative to the project root), `x`, `y`, `width`, `height` or `size`, `fit` (`cover`, `contain`), `circle` (color drawn behind the image), `radius`, `opacity` |
| `text` | `content` (Scriban template), `x`, `y`, `width`, `size`, `min_size`, `max_lines`, `max_height`, `line_height`, `weight` (`regular`, `bold`), `color`, `opacity`, `align` (`left`, `center`, `right`), `anchor` (`top`, `bottom`) |

Every layer also takes `id` and `when`. A layer is skipped when `when` is false. `x` and `y`
default to 0; `width` and `height` default to the rest of the card. A text layer steps its size
down from `size` to `min_size` until it fits `max_lines` and `max_height`, then cuts the text
with an ellipsis.

### Expressions

Numbers, colors and `when` accept [Scriban](https://github.com/scriban/scriban) expressions.

| Variables | |
|---|---|
| Card | `width`, `height`, `padding`, `left` (padding plus `accent_width`), `accent_width`, `gradient` |
| Sizes | `title_font_size`, `title_min_font_size`, `title_max_lines`, `description_font_size`, `description_max_lines`, `site_name_font_size`, `logo_size`, `background_overlay` |
| Colors | `background`, `background_dark`, `accent`, `title_color`, `description_color`, `site_name_color`, `url_color`, `logo_background` |
| Text | `title`, `description`, `site_name`, `site_url`, `url` (host and path of `site_url`), `page` (front matter) |
| Flags | `has_page_image`, `has_background_image`, `has_logo`, `has_description`, `has_url` |

Functions: `iif(condition, a, b)`, and `top(id)`, `bottom(id)`, `right(id)` and `drawn(id)` for
layers drawn earlier. The sizes and colors come from `cards_layout_options`, so a layout that uses
them still responds to those options. A layer that fails to evaluate is skipped with a warning.
A layout that fails to parse falls back to the built-in layout.

## Per-page overrides

A page can set its own card text from front matter, using the same shape as Material:

```yaml
---
social:
  cards_layout_options:
    title: A punchier headline
    description: Shown on the card instead of the page description.
---
```

To skip the generated card entirely for one page and point at an existing image, set
`image` (or `og_image`) in front matter. Relative values are resolved against `site_url`;
absolute URLs are used as-is:

```yaml
---
image: assets/img/launch-banner.png
---
```

!!! note
    A usable font is required. If `font_path` is unset and no system font is found — common
    in minimal containers — card generation is skipped with a warning, and the pages fall
    back to having no image meta tags.

## Attribution

Behavior is modeled on the [Material for MkDocs](https://github.com/squidfunk/mkdocs-material) social-cards plugin (MIT). See [Attributions](../about/attributions.md).

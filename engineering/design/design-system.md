# Tuvima design system

> **Status:** Current · **Last updated:** 2026-11-07 · **Spec:** [Look pass v3](../specs/look-pass-v3.md) · **Proof page:** `/design-system/components` (`DesignSystemPreview.razor`) · **Related docs:** [Product overview](../product/overview.md) · [UI consistency standard (public)](https://docs.tuvima.com/products/library/design-system/ui-consistency-standard/) · [Dashboard rules](../../src/MediaEngine.Web/CLAUDE.md)

The look, voice and component rules for the Tuvima Dashboard. Every value below is copied from `src/MediaEngine.Web/wwwroot/tuvima.tokens.css` (tokens named `--tl-*`, plus `--font-*`). The token file wins: if this page and the file disagree, fix this page. `DesignSystemDocDriftTests` fails when a color, type, icon, row or window value here differs from the file, or names a token that does not exist. The proof page shows every token and every state of every shared part.

## Character

**Cinematic, minimalist, dark-only** (`color-scheme: dark`). Neutral near-black surfaces, one purple accent for the app's own controls, and the media's own artwork as the star. No patterns, textures or illustrations. Covers are shown as-is (never filtered, never cropped beyond their poster ratio). Why one look: when the same control looks the same everywhere, people learn the app once, and a restyle is a small edit in one place instead of a hunt through hundreds of files.

## Voice

- Warm, literary, a little reverent. Tuvima **presents** a library the person already owns; it never "creates" one.
- Confident and direct; no hype, **no exclamation marks**, **no emoji**.
- Talk to **you**, never "users". Talk about the product in the third person ("Tuvima reads each one").
- **Sentence case** for body text, menus, labels and messages; **Title Case** for page titles, tabs, section headings and buttons. The wordmark is the only uppercase text.
- Proper nouns: Library, Universe, Series, Work, Edition, Engine, Dashboard, Read, Watch, Listen, View, Collections, **Needs Review**.
- Middle dot `·` separates metadata ("Neil Gaiman · Audiobook · 2019").

## Color roles

Surface tokens are the only backgrounds in the Dashboard. Purple appears only as: selected (nav row, tab underline, chip, menu row), the primary button, a switch that is on, progress, the focus ring and the Like state. Area colors appear only in chips, icon tiles and area labels. Status colors appear only on status. Nothing else is colored. Every color on every screen comes from the tokens (Look v3.1 D7): a guardrail (`LookRatchetGuardrailTests`) fails any component style or shared sheet that types a color in any form (hex, `rgb()` or `hsl()` with typed numbers, a named color, a `var()` fallback) outside a written list of real exceptions: the map, and the subtitle color choices and their literal black outline. A color built from a variable's channels set in code (a cover's artwork colors, an avatar's hue) is not hand-typed; the hero's channel variables carry a typed near-black and off-white default for the moment before the artwork's colors arrive. The readers' stylesheets are locked too, apart from their page themes and highlight colors. Icons ask for a tone (neutral, accent, info, success, warning, danger, an area or a media type), never a color.

### Surfaces

| Role | Token | Value | Used for |
|---|---|---|---|
| Page | `--tl-bg-root` | `#101115` | The page behind everything |
| Navigation and rail | `--tl-bg-shell` | `#14151A` | Top navigation, section rails, the shell |
| Card | `--tl-bg-surface` | `#1A1B21` | Cards, panels, resting surfaces |
| Raised | `--tl-bg-surface-raised` | `#1F2027` | Surfaces one step above a card |
| Hover | `--tl-bg-surface-hover` | `#272830` | Hover wash on cards and rows |
| Menu and elevated | `--tl-bg-surface-elevated` | `#2F3039` | Menus, dropdowns, tooltips, pop-outs |
| Overlay | `--tl-bg-overlay` | `rgba(0, 0, 0, 0.72)` | The scrim behind a Window |

### Text

| Role | Token | Value | Used for |
|---|---|---|---|
| Primary text | `--tl-text-primary` | `#F5F7FB` | Titles, labels, values |
| Secondary text | `--tl-text-secondary` | `#B6C2D6` | Helper lines, menu icons, the default icon tone |
| Muted text | `--tl-text-muted` | `#94A3B8` | Captions, metadata |
| Disabled text | `--tl-text-disabled` | `rgba(148, 163, 184, 0.58)` | Disabled controls |
| Text on accent | `--tl-text-on-accent` | `#FFFFFF` | Text on a purple fill |
| Text on warning | `--tl-text-on-warning` | `#1F1303` | Text on an amber fill |
| Text on Vault gold | `--tl-text-on-collection` | `#17120A` | Text on a gold fill |
| Danger text | `--tl-text-danger` | `#FF6A5F` | Error text and destructive labels |

### Borders

| Role | Token | Value | Used for |
|---|---|---|---|
| Subtle border | `--tl-border-subtle` | `rgba(148, 163, 184, 0.10)` | Hairlines between rows, the rail divider |
| Default border | `--tl-border-default` | `rgba(148, 163, 184, 0.16)` | Fields, cards, menus |
| Strong border | `--tl-border-strong` | `rgba(182, 194, 214, 0.46)` | Outlined buttons |
| Divider | `--tl-divider` | `rgba(148, 163, 184, 0.10)` | Dividers inside a surface |

### Washes and scrims

A short named set replaces every hand-typed black or white alpha (Look v3.1 D7): a white wash lightens a surface for hover fills and hairlines, a black scrim dims what is under it. Pick the nearest step; do not type a new alpha.

| Role | Token | Value | Used for |
|---|---|---|---|
| Wash 1 | `--tl-wash-light-1` | `rgba(255, 255, 255, 0.03)` | Faintest white wash: inset highlights, the quietest hover fill |
| Wash 2 | `--tl-wash-light-2` | `rgba(255, 255, 255, 0.05)` | Row and rail hover fills, soft hairlines |
| Wash 3 | `--tl-wash-light-3` | `rgba(255, 255, 255, 0.08)` | Hover fills on cards and chips, hairlines on artwork |
| Wash 4 | `--tl-wash-light-4` | `rgba(255, 255, 255, 0.12)` | Stronger hairlines and pressed fills |
| Wash 5 | `--tl-wash-light-5` | `rgba(255, 255, 255, 0.18)` | Strongest white wash: outlines over artwork |
| Scrim 1 | `--tl-scrim-dark-1` | `rgba(0, 0, 0, 0.2)` | Lightest black dimming: recessed panels and rails |
| Scrim 2 | `--tl-scrim-dark-2` | `rgba(0, 0, 0, 0.3)` | Light dimming over artwork, soft shadows |
| Scrim 3 | `--tl-scrim-dark-3` | `rgba(0, 0, 0, 0.4)` | Medium dimming, shadows under covers |
| Scrim 4 | `--tl-scrim-dark-4` | `rgba(0, 0, 0, 0.5)` | Wells behind artwork previews |
| Scrim 5 | `--tl-scrim-dark-5` | `rgba(0, 0, 0, 0.6)` | Heavy dimming behind text over artwork |
| Scrim 6 | `--tl-scrim-dark-6` | `rgba(0, 0, 0, 0.7)` | Deepest dimming: footers and bars over artwork |

### Accent and Vault gold

| Role | Token | Value | Used for |
|---|---|---|---|
| Accent | `--tl-accent-primary` | `#8852FC` | Selected, primary button, switch on, progress, Like |
| Accent hover | `--tl-accent-primary-hover` | `#A46FFF` | Hover on the accent; accent text and icons |
| Accent pressed | `--tl-accent-primary-active` | `#7652D6` | Pressed accent |
| Accent soft | `--tl-accent-primary-soft` | `rgba(136, 82, 252, 0.16)` | Selected wash (menu row, chip, rail row) |
| Accent border | `--tl-accent-primary-border` | `rgba(136, 82, 252, 0.42)` | Border of an accent chip |
| Accent glow | `--tl-accent-primary-glow` | `rgba(136, 82, 252, 0.28)` | Focus and hover glow |
| Focus ring | `--tl-focus-ring` | `#A78BFA` | Keyboard focus ring |
| Vault gold | `--tl-accent-collection` | `#D6A84F` | Vault and curated collections |
| Vault gold hover | `--tl-accent-collection-hover` | `#E2B75E` | Hover on gold |
| Vault gold soft | `--tl-accent-collection-soft` | `rgba(214, 168, 79, 0.14)` | Gold wash |

### Menus and dropdowns

Neutral: the elevated surface, the default border, a neutral hover wash, a purple wash only on the selected row, neutral icons. No purple border on a menu.

| Role | Token | Value | Used for |
|---|---|---|---|
| Menu surface | `--tl-menu-surface` | `var(--tl-bg-surface-elevated)` | Menu and dropdown background |
| Menu border | `--tl-menu-border` | `var(--tl-border-default)` | Hairline around a menu |
| Menu divider | `--tl-menu-divider` | `var(--tl-border-subtle)` | Line between menu groups |
| Menu hover | `--tl-menu-item-hover` | `rgba(255, 255, 255, 0.06)` | Neutral 6% white wash on a hovered row |
| Menu selected | `--tl-menu-item-selected` | `var(--tl-accent-primary-soft)` | Purple wash on the selected row |
| Menu icon | `--tl-menu-icon` | `var(--tl-text-secondary)` | Menu icons stay neutral |

### Status

| Role | Token | Value | Used for |
|---|---|---|---|
| Success | `--tl-status-success` | `#22C55E` | Healthy, done, matched |
| Info | `--tl-status-info` | `#38BDF8` | In progress, informational |
| Warning | `--tl-status-warning` | `#F59E0B` | Needs attention, amber reasons |
| Danger | `--tl-status-danger` | `#E5231F` | Failed, destructive |
| Unmatched | `--tl-status-unmatched` | `#FB7185` | Not matched |
| Idle | `--tl-status-idle` | `#7F8DA5` | Off, skipped |
| Success soft | `--tl-status-success-soft` | `rgba(34, 197, 94, 0.14)` | Success wash |
| Info soft | `--tl-status-info-soft` | `rgba(56, 189, 248, 0.14)` | Info wash |
| Warning soft | `--tl-status-warning-soft` | `rgba(245, 158, 11, 0.14)` | Warning wash |
| Danger soft | `--tl-status-danger-soft` | `rgba(229, 35, 31, 0.14)` | Danger wash |

### Areas

| Role | Token | Value | Used for |
|---|---|---|---|
| Watch | `--tl-area-watch` | `#FB7185` | Watch chips, icon tiles, labels |
| Listen | `--tl-area-listen` | `#FBBF24` | Listen chips, icon tiles, labels |
| Read | `--tl-area-read` | `#60A5FA` | Read chips, icon tiles, labels |
| View | `--tl-area-view` | `#2DD4BF` | View chips, icon tiles, labels |
| Vault | `--tl-area-vault` | `#D6A84F` | Vault chips, icon tiles, labels |

**Media-type colors** (chips and badges only, never page chrome): books `--tl-media-books`, audiobooks `--tl-media-audiobooks`, movies `--tl-media-movies`, TV `--tl-media-tv`, music `--tl-media-music`, comics `--tl-media-comics`, games `--tl-media-game`, documents `--tl-media-document`, unknown `--tl-media-unknown`. Provider badges use the provider's own brand color.

## Typography

One interface typeface, **Inter** (variable, SIL OFL 1.1, self-hosted woff2), so the Dashboard looks the same on every device. Tuvima Sans is the wordmark and top navigation only.

| Face | Token | Value | Used for |
|---|---|---|---|
| Inter | `--font-ui` | `"Inter", system-ui, -apple-system, sans-serif` | Every piece of interface text |
| Tuvima Sans | `--font-brand` | `"Tuvima Sans", sans-serif` | The wordmark and top navigation only |
| Merriweather | `--font-reader` | `"Merriweather", Georgia, serif` | The book reader |
| JetBrains Mono | `--tl-font-mono` | `'JetBrains Mono', 'Cascadia Code', Consolas, monospace` | Paths, URLs, identifiers |

`--tl-font-size-lg` is kept only as an alias of the 20 px section step. Sizes are a ladder in pixels (the page root is 14 px, so a rem value would not be the size written here); a page picks a step and never writes its own size. Hand-typed sizes may not appear in component styles.

| Step | Token | Value | Used for |
|---|---|---|---|
| 12 caption | `--tl-font-size-xs` | `12px` | Captions, metadata, the tile text floor |
| 13 secondary | `--tl-font-size-secondary` | `13px` | Helper lines, form labels, tooltips |
| 14 body | `--tl-font-size-body` | `var(--tl-font-size-sm)` | Body copy |
| 16 menu and subheading | `--tl-font-size-md` | `16px` | Pop-up menu rows, subheadings, text typed into a field on a phone |
| 20 section | `--tl-font-size-dialog-title` | `20px` | Section and shelf titles, window titles |
| 24 page title | `--tl-font-size-title` | `24px` | Page titles (28 at 1180 px and wider) |
| 32 hero | `--tl-font-size-hero` | `32px` | Hero titles |

| Weight | Token | Value | Used for |
|---|---|---|---|
| Regular | `--tl-font-weight-regular` | `400` | Body copy |
| Medium | `--tl-font-weight-medium` | `500` | Labels, menu rows, chips |
| Semibold | `--tl-font-weight-semibold` | `600` | Group headings, card and row titles |
| Bold | `--tl-font-weight-bold` | `700` | Page and hero titles only |

Each size has named jobs, and a part picks a job, never a number (look-pass v3.1 D8). Every job has one size token and one weight token. Control text is 14 px on tablet and desktop (buttons, tabs, dropdown values and options, text typed into a field); text typed into a field is 16 px under 600 px so a phone does not zoom the page, through `--tl-field-text-size`. Pop-up menu rows stay at the Menu job (16 px). A check (`LookRatchetGuardrailTests.OffScaleFontSizesOnlyGoDown`) fails any new size written in rem, em, pixels or `clamp()` outside the hero.

| Job | Token | Value | Used for |
|---|---|---|---|
| Hero size | `--tl-type-hero-size` | `32px` | The title in a details hero and the Home hero (the only place a size may scale with the screen) |
| Hero weight | `--tl-type-hero-weight` | `700` | Weight of the hero job |
| Page title size | `--tl-type-page-title-size` | `24px` | The one title of a page (28 at 1180 px and wider) |
| Page title weight | `--tl-type-page-title-weight` | `700` | Weight of the page title job |
| Heading size | `--tl-type-heading-size` | `20px` | Every window title, including the editor's; section and shelf headings |
| Heading weight | `--tl-type-heading-weight` | `600` | Weight of the heading job |
| Subheading size | `--tl-type-subheading-size` | `16px` | Group headings in Settings, card and panel headings, a card's title |
| Subheading weight | `--tl-type-subheading-weight` | `600` | Weight of the subheading job |
| Menu size | `--tl-type-menu-size` | `16px` | Rows in pop-up menus and side menus |
| Menu weight | `--tl-type-menu-weight` | `500` | Weight of the menu job |
| Control size | `--tl-type-control-size` | `14px` | Buttons, tab labels, dropdown values and their options, chips, a row's title in a list or table |
| Control weight | `--tl-type-control-weight` | `500` | Weight of the control job |
| Body size | `--tl-type-body-size` | `14px` | Reading text: descriptions, dialog messages, table cells, text typed into a field |
| Body weight | `--tl-type-body-weight` | `400` | Weight of the body job |
| Secondary size | `--tl-type-secondary-size` | `13px` | Helper and message lines, meta lines (author, year), counts, tooltips |
| Secondary weight | `--tl-type-secondary-weight` | `400` | Weight of the secondary job |
| Label size | `--tl-type-label-size` | `13px` | Field labels |
| Label weight | `--tl-type-label-weight` | `500` | Weight of the label job |
| Caption size | `--tl-type-caption-size` | `12px` | Badges, pills, time stamps, table column headings, small captions |
| Caption weight | `--tl-type-caption-weight` | `400` | Weight of the caption job |
| Overline size | `--tl-type-overline-size` | `12px` | Overlines above a title |
| Overline weight | `--tl-type-overline-weight` | `600` | Weight of the overline job |
| Field text | `--tl-field-text-size` | `var(--tl-type-body-size)` | Text typed into a field and a dropdown's chosen value (16 px under 600 px) |

Buttons and other controls are Medium (`--tl-control-font-weight` is 500); text inputs are Regular (400), the body weight. Line heights 1.2 / 1.3 / 1.5 (`--tl-line-height-title`, `-heading`, `-body`). No uppercase labels; if a page needs an overline it is 12 / 600 with 0.06em spacing.

## Spacing and shape

| Step | Token | Value | Used for |
|---|---|---|---|
| 4 | `--tl-space-1` | `4px` | Gaps and padding |
| 8 | `--tl-space-2` | `8px` | Gaps and padding |
| 12 | `--tl-space-3` | `12px` | Gaps and padding |
| 16 | `--tl-space-4` | `16px` | Gaps and padding |
| 20 | `--tl-space-5` | `20px` | Gaps and padding |
| 24 | `--tl-space-6` | `24px` | Gaps and padding |
| 32 | `--tl-space-8` | `32px` | Gaps and padding |
| 40 | `--tl-space-10` | `40px` | Gaps and padding |

| Name | Token | Value | Used for |
|---|---|---|---|
| Extra small | `--tl-radius-xs` | `4px` | Small insets |
| Small | `--tl-radius-sm` | `6px` | Small controls |
| Medium | `--tl-radius-md` | `8px` | Cards, panels |
| Extra large | `--tl-radius-xl` | `12px` | Windows and large cards |
| Control | `--tl-control-radius` | `10px` | Buttons and fields |
| Label and chip | `--tl-radius-pill` | `3px` | Every chip, pill, badge, tag and count label (square, never round; enforced by `PillShapeGuardrailTests`) |
| Round | `--tl-radius-round` | `999px` | Avatars, switches, progress and seek bars, the player dock only |

Tiles never grow or change shape on hover: the cover gets one 2 px purple outline. Focus is a 3 px ring (`--tl-focus-ring`, `--tl-focus-ring-width`) with a 2 px offset on every interactive element. Motion is 140 / 220 / 360 ms (`--tl-motion-duration-fast`, `-medium`, `-slow`); no bounces, springs or parallax; reduced motion is respected. Shadows appear on floating things only (menus, windows, the hero), not on resting cards.

## Icons

One size ladder with six names; the icon part takes only these and nothing else sizes an icon.

| Size name | Token | Value | Used for |
|---|---|---|---|
| Inline16 | `--tl-icon-size-xs` | `16px` | Inline and in chips |
| Control20 | `--tl-icon-size-sm` | `20px` | Inside 36 px controls |
| Row24 | `--tl-icon-size-md` | `24px` | Inside 44 and 48 px controls, menus, rail rows, list rows |
| Tile32 | `--tl-icon-size-lg` | `32px` | Dialog and card icon tiles |
| Choice48 | `--tl-icon-size-xl` | `48px` | Choice tiles |
| Hero64 | `--tl-icon-size-2xl` | `64px` | Empty states, setup step heroes |

Two placements. **Above text (a choice tile, `AppChoiceTile`):** a square at least 120 px, the icon (48 px) on a soft tinted square (the area color at `--tl-tone-wash` for area tiles, neutral otherwise), the label under it at 14 / 500, an optional second line at 13 / 400 muted, centered. Empty states use a 64 px icon with no tinted square. **Beside text (a row or button):** the icon leads, 24 px in rows and 44 px buttons, 20 px in 36 px buttons, 12 px gap, centered on the first line of text, in `--tl-text-secondary` unless the row is selected or carries a tone. Icons never sit right of their label except a trailing chevron or a "..." in a row.

## Rows and heights

Every row is one flex line with label, helper and control centered on one axis. Row heights come from a ladder, and the controls inside them from the control heights.

| Row | Token | Value | Used for |
|---|---|---|---|
| Compact | `--tl-row-h-compact` | `44px` | Menu, rail and toolbar rows |
| Default | `--tl-row-h-default` | `56px` | Settings and list rows |
| With a picture | `--tl-row-h-media` | `64px` | Rows that carry a picture |
| Label column | `--tl-row-label-column` | `200px` | Left column of a settings or list row |
| Field label gap | `--tl-field-label-gap` | `6px` | Between a form label and its field |
| Small control | `--tl-control-height-sm` | `36px` | Dense desktop rows |
| Standard control | `--tl-control-height-md` | `44px` | Standard, touch-safe controls |
| Large control | `--tl-control-height-lg` | `48px` | Hero and large controls |

A label may wrap only in a settings or list row, and then the control stays centered on the whole row. In a toolbar or button row a label shortens with an ellipsis and the full text goes in a tooltip.

## Windows

Everything that floats over the page is one of four kinds, each one shared part. Hand-built dialog markup is retired.

| Kind | Token | Value | Used for |
|---|---|---|---|
| Window S | `--tl-window-s` | `480px` | A confirmation or a short form |
| Window M | `--tl-window-m` | `640px` | A form or a picker |
| Window L | `--tl-window-l` | `900px` | A workspace such as the editor |
| Window XL | `--tl-window-xl` | `1200px` | The shared file browser (asked for by name) |
| Window corners | `--tl-window-radius` | `12px` | Window corners |
| Sheet corners | `--tl-sheet-radius` | `16px` | Top corners of a Sheet |
| Pop-out Menu | `--tl-popout-menu` | `272px` | A menu |
| Pop-out Panel | `--tl-popout-panel` | `400px` | A tool panel |
| Pop-out corners | `--tl-popout-radius` | `8px` | Pop-out corners |
| Pop-out row | `--tl-popout-row` | `44px` | Row height in a pop-out |
| Viewer close | `--tl-viewer-close` | `44px` | Close button target in a Viewer |

- **Window** (`AppDialogShell`; `Framed` when a page opens it inline): centered, with a scrim. S for a confirmation or short form, M for a form or picker, L for a workspace. One anatomy: 20 / 600 title, an optional one-line description, a close X at 44 px top right, the body, and a footer.
- **Sheet:** the Window on phones. Every Window becomes a Sheet under 600 px: it slides from the bottom, has 16 px top corners and a handle, and keeps the same anatomy.
- **Pop-out** (`AppPopover`): anchored to its control, no scrim, closes on an outside press or Escape. Menu (44 px rows) or Panel (tools such as the player's speed, audio, subtitles and queue, and the library folders pop-over), on the elevated surface. On phones a Pop-out becomes a Sheet.
- **Viewer** (`AppViewer`): full screen, for the reader, photo and document viewers and search. It has its own close X at 44 px.
- **Details window:** the details overlay floats over the page at 90% of the window, at most 1440 px wide, with at least a 32 px margin and 16 px corners (`--tl-window-details-*`, Look v3.1 D5). On phones it is a Sheet.

**Footer order, left to right (as in the Look v3 mock, Shy 2026-11-07):** an optional quiet extra action (such as Reset, marked `app-footer-start`) alone at the far left; then, together on the right, a destructive button (outlined red), then Cancel or Discard, then the one primary button last. Cancel and Discard never sit apart from the primary. Buttons sit in one row at one height and never stack on desktop; on phones they stack full width, primary first. A destructive confirmation is marked by the screen that asks (`AppDialogOptions.DestructiveConfirm`), never guessed from the label.

## Buttons

- **Three levels:** primary (filled purple, one per region), secondary (outlined with `--tl-border-strong`), quiet (text only), plus outlined red for a destructive entry and filled red for a confirmed destructive action. Heights 36 / 44 / 48.
- **Icon button (`AppIconButton`), one part, five looks:** Outlined (the default, on surfaces; drawn bare with no border, only a hover fill, because icon-only buttons never carry a border), Text (no border, no fill), Filled (primary and the Like state), OverArtwork (a soft dark scrim for use on covers and heroes) and Soft. Sizes 36 / 44 / 48 with icons 20 / 24 / 24. An icon-only button needs a tooltip and an accessible name.
- **Round icon buttons:** `AppIconButton` reads the `--app-icon-button-radius` hook for its corner radius. Only the book and page readers set it (to `50%`, on their shell) for round buttons; nothing else should.
- **Hero button:** one wide solid light (white, dark text) Play, Watch, Resume, Read or Listen button, tall, with a large label and icon, and a thin progress bar under Resume. Companions (My List, Like, Edit, More, and Open for a folder of videos) are the Text icon button at 48 px with a short label under it where there is room. It is light on purpose so it reads over any artwork.

| Part | Token | Value | Used for |
|---|---|---|---|
| Small icon | `--tl-icon-button-icon-sm` | `20px` | Icon inside a 36 px icon button |
| Large icon | `--tl-icon-button-icon-lg` | `24px` | Icon inside a 44 or 48 px icon button |
| Scrim | `--tl-scrim-soft` | `rgba(16, 17, 21, 0.55)` | Soft dark scrim behind an icon over artwork |
| Hero button fill | `--tl-hero-action-bg` | `#F5F7FB` | The hero's one main button |
| Hero button hover | `--tl-hero-action-bg-hover` | `#E3E6EC` | Hover on the hero button |
| Hero button text | `--tl-hero-action-text` | `#101115` | Hero button label and icon |
| Hero button height | `--tl-hero-action-height` | `56px` | Hero button height |
| Hero label size | `--tl-hero-action-label-size` | `20px` | Hero button label |
| Hero icon size | `--tl-hero-action-icon-size` | `24px` | Hero button icon |

## Tooltips

A tooltip exists only when (a) the control is icon-only, (b) the control is disabled and the tooltip says why, or (c) text is cut off and the tooltip shows it in full. Never on a control with a visible label that says the same, and never on list or menu rows. It appears after 150 ms on a mouse, at once on keyboard focus and on a long press on touch; it hides when its control leaves the page, on any press, when a menu or dialog opens, and after 4 seconds on a mouse. The global `title` attribute is retired: a hint is a `Tooltip` parameter or `AppTooltip`.

| Part | Token | Value | Used for |
|---|---|---|---|
| Surface | `--tl-tooltip-surface` | `var(--tl-bg-surface-elevated)` | Tooltip background |
| Border | `--tl-tooltip-border` | `var(--tl-border-default)` | Tooltip hairline |
| Text | `--tl-tooltip-text` | `var(--tl-text-primary)` | Tooltip text |
| Corners | `--tl-tooltip-radius` | `6px` | Tooltip corners |
| Size | `--tl-tooltip-font-size` | `13px` | Tooltip text size |
| Widest | `--tl-tooltip-max-width` | `280px` | Tooltip maximum width |

## Feedback after an action

There are no pop-up notices (toasts) anywhere in the Dashboard. What a person did is confirmed where they did it, so the eye never has to leave the thing that changed and nothing covers the page.

| What happened | What the person sees | Part to use |
|---|---|---|
| A change they made worked, and the changed thing is on screen (a row, card or tile) | That row, card or tile glows once | `data-new` or the `tl-just-changed` class on the changed element |
| A change worked and there is no single row to point at (a settings form, a switch) | A quiet "Saved" line beside the Save button or under the section heading, which fades by itself | `AppSavedNote` |
| The control already shows the new state (a switch, a heart, a tick, a moved item) | Nothing more: the new state is the confirmation | none |
| Something failed | An alert in place: inside the window at the top of its body, or at the top of the page section, with the reason and what to do | `AppAlert` |
| Something finished in the background (a scan, an import, a move) | The Activity indicator and its panel, never a notice over the page | Activity |
| A watched, read or listened status was changed | A short line with **Undo** where the change was made, for about ten seconds | `AppUndoNote` |
| Something in the background failed (a scan, an import) | The Activity indicator turns amber and reads "Needs attention" until Activity is opened or a later run finishes clean; only people who may open Activity see it | Activity indicator |
| Something was copied | The button's own label or icon changes to "Copied" for a moment | `AppCopyButton` |
| A quick action on photos, documents or galleries (favorite, add to a gallery, move) | The slim ribbon at the top of the View page says what happened, and an error shows in the same place | the View ribbon (`ViewRibbonVoice`) |

Rules:

1. Never two confirmations for one action.
2. A failure is never shown only in a log; it is always visible where the action was taken, and it stays until the person acts or leaves.
3. A window that saved with problems stays open on a summary of what worked and what did not, with Done.
4. Wording comes from the strings file, in plain words, with no code names.
5. Screen readers hear the same thing: the saved line and alerts are live regions (`role="status"` for success, `role="alert"` for failure).

The toast part has been removed from the Dashboard (the service, its host and its styles), and `LookRatchetGuardrailTests.ThereAreNoToasts` fails if any Web code mentions it again.

## Alignment

1. **Rows.** One flex line, label, helper and control vertically centered on one axis.
2. **Labels and fields.** A form field's label sits above the field (13 / 500, 6 px gap); helper text sits under it at 13 px muted. A settings or list row is the other shape: label and helper left, the control at the right end. The two shapes never mix in one group. A label is never right-aligned and never inside the field.
3. **Buttons.** In a footer or toolbar, one row, right-aligned, in the footer order above, one height and one baseline.
4. **Text.** Left-aligned everywhere except numbers and durations (right, tabular numerals) and choice tiles (centered). No centered body copy, dialogs or settings.
5. **Crowding.** A toolbar or header row holds one group left and one right, both on the centre line. More than three actions: the rest go in "...".
6. **Text never rides on a control.** Helper, status, error or result text that belongs to a control ("Saved", "Key is invalid") goes on its own full-width row directly under the row that holds the control, at 13 px, and that row is reserved so nothing shifts.

`tools/validate-alignment.js` checks the proof page and four real screens against these rules.

## Settings

Settings is one page: a title and one line, a tab row (Advanced stays last and amber), then groups. A group is a 16 / 600 heading, an optional helper line, and rows (`AppSettingsGroup`, `AppSettingRow`: label and helper left, control right, 56 px minimum, hairline between) on the page background with no card border. A card stays only for an object (a backup destination, a connected device, a plugin) and for a danger group (outlined red). The section shell and its rail use `--tl-bg-shell` with a 1 px `--tl-border-subtle` divider, 44 px rail rows, the neutral hover and the purple soft selected wash; no gradient and no glow.

## Layout and devices

| Device class | Width | Notes |
|---|---|---|
| Phone | under 600 px | Sheets, table rows become cards, no editing |
| Tablet | 600-1023 px | Touch rules apply up to 1023 px |
| Desktop | 1024 px and up | |
| TV | opt-in | 56 px targets |

New CSS may only break at **600 / 840 / 1180 px** (plus the touch query at 1023 px); the existing 640 and 960 tokens are tolerated, and `ResponsiveBreakpointGuardrailTests` enforces the list with a shrinking allowlist of older widths. JavaScript reads the same numbers from the tokens.

| Name | Token | Value | Used for |
|---|---|---|---|
| Phone | `--tl-breakpoint-phone` | `600` | Under this width is a phone |
| Desktop | `--tl-breakpoint-desktop` | `1024` | From this width is a desktop |
| Navigation | `--tl-breakpoint-navigation` | `840` | Bottom dock and compact navigation |
| Wide | `--tl-breakpoint-wide` | `1180` | Wide page layouts |
| Compact | `--tl-breakpoint-compact` | `640` | Existing compact layouts |
| Content | `--tl-breakpoint-content` | `960` | Existing content layouts |

Touch targets are at least 44 by 44 px (48 on the bottom dock). Use `100dvh`, not bare `100vh`. Item editing works on desktop, tablet and phone (`EditorDeviceRule.CanEditItems`); Settings configuration and the Vault tools stay desktop-only (`EditorDeviceRule.CanEdit`).

## Tiles

One size app-wide: poster 214 x 321, square 321, landscape 320 x 180; phones 112 x 168. No size control, no text under the cover; a status label flush top-left, a count label flush bottom-left, the "..." always visible top right (44 px tap area). Tokens: `--tl-tile-poster-w`, `--tl-tile-square-w`, `--tl-tile-landscape-w`, `--tl-tile-menu-button`.

## Pictures

Every picture asks the Engine for the copy that fits its drawn size, never the original (spec: [Right-sized pictures](../specs/archive/right-sized-pictures.md)). Copies, by long side: **tiny 96**, **small 320**, **medium 960**, **large 2160**. Rule: the smallest copy at least the drawn size; fixed-size pictures add a 1x/2x/3x list, screen-wide ones a width list. In code: `ArtworkSize`, `MediaTileArtworkUrl.ForDrawnSize`, `SrcSetForDrawnSize`, `SrcSetByLongSide`; shared primitives (`PersonAvatar`, `AppAvatar`, `AppMediaArtwork`, `AppImage`) size themselves and take `DrawnPx` when drawn larger. Lists and rows load pictures lazily; heroes never do.

| Surface | Drawn (CSS px, long side) | Copy asked for |
|---|---|---|
| People lists, cast lists, family tree, Events and Added rows, table and song-row covers, Continue strip | 32-64 | tiny (96); small on sharp screens |
| Now playing bar, queue and history rows, editor thumbnails | 48-128 | tiny or small by drawn size |
| Credit card faces and character pictures | up to 140 | small |
| Home, Watch, Listen, Read tiles and shelves | 128-342 | small; medium on sharp screens |
| Search results, Listen album and artist art, Series and album rails | 160-400 | small or medium by drawn size |
| Tile hover panel, details cover, person portrait, full player, editor artwork preview | 320-640 | medium |
| Hero carousel, details and phone hero backgrounds | full width | medium on phones, large on desktop and TV |
| Artwork picker "full view" and downloads | full | original |

## Shared parts and conventions

- Use the first-party **`App*` components** in `src/MediaEngine.Web/Components/Shared/`; do not build one-off controls. Native buttons, inputs and selects are replaced by `AppButton`, `AppTextField` and `AppSelect`; what stays native (playback, the reader, tiles, toggle controls) is listed in `LookRatchetGuardrailTests`. Before adding a part, find the one that already does the job in the [catalog of shared parts](#catalog-of-shared-parts); a new part needs its catalog line in the same change.
- **Tabs:** one style (`.tl-tab`): flat, a 2 px accent underline on the active tab, muted text, white when active. Tabs are navigation, not a filter. The row scrolls sideways on a phone and never wraps. Pages never restyle tabs.
- **Every screen designs four states:** normal, empty, loading (skeletons), error (with a way forward).
- **List pages:** the page name appears once, in the header; then a summary strip, a search and filter row, tabs with counts, a card grid (3 columns on desktop, 2 on tablet, 1 on phone, equal-height cards) and `AppPager` (nothing drawn until a list is longer than 24 items).
- **Lists and tables:** column gap `--tl-list-column-gap`, row height `--tl-list-row-height`; text left-aligned, numbers right-aligned, icon columns centered; the play button always has its own narrow column; rarely used row actions live in the "..." menu, and destructive actions are never a loose icon in a row.
- **Styles** belong to the component that renders the markup (component-scoped CSS, at most 2,000 lines each); global layers are the tokens, native utilities and `app.css`. No new `!important`.
- **Row buttons (`AppRowButton`, universal editor v5):** the one button for a control whose whole face is the caller's own markup, such as a dropdown's trigger or one row of a picker list (a still, a title, a mark). It draws no box of its own: the page gives the look through `Class`, and the primitive owns the reset, the focus ring and the disabled state. Extra attributes (`id`, `role`, `aria-*`, `data-*`) go to the button. Use `AppButton` or `AppIconButton` when the control is a labelled action; use `AppRowButton` only when the face is custom. Never write a raw `<button>` in a feature component.
- **Color wash (`AppWash`, universal editor v5):** a decorative gradient behind a block, made from two colors (`#rrggbb`) and how much of each to keep (0 to 100), mixed into the surface so text on top stays readable. The caller passes the colors and strengths, never CSS; a color that is not plain hex draws nothing, and a wash with no usable color is not drawn at all, so the block is the plain surface. The wash is hidden from assistive technology and never takes a click; the page places and sizes it through `Class`. How strong it is comes from configuration (`config/ui/palette.json`, `editor_header`), not from code.
- **Logos:** `assets/images/tuvima-logo.svg` (and `-dark`), `tuvima-icon.svg`. Never type "TUVIMA" as a stand-in.
- Visual checks happen in the rendered app at phone, tablet and desktop widths; see `docs/design-system/visual-qa-checklist.md`.

## Catalog of shared parts

Every part in `src/MediaEngine.Web/Components/Shared/` (the folder and its `Providers/`, `Shell/` and `Tools/` subfolders) has exactly one line here, in the form "- `PartName` - what it is for and when to pick it over its neighbors", under the family it belongs to. `SharedPartsCatalogGuardrailTests` reads these lines: it fails when a shared part has no line and when a line names a part that no longer exists, so adding, renaming or removing a part means editing this list in the same change. The proof page (`/design-system/components`, `DesignSystemPreview`) shows each part in its main states; parts that only a layout mounts or a service opens are named in its last card.

### Buttons

- `AppButton` - the labelled action button (filled, outlined or text); pick it for any action with a visible word, and `AppIconButton` when there is only an icon.
- `AppIconButton` - an icon-only button in five looks (outlined, text, filled, over artwork, soft); always give it a tooltip and an accessible name.
- `AppRowButton` - a button with no look of its own whose whole face is the caller's markup (a dropdown trigger, one row of a picker); use it instead of a raw button, and `AppButton` when the control is a plain labelled action.
- `AppNativeButton` - the bare button escape hatch for controls that need their own class and markup (tiles, transport controls); prefer `AppRowButton` or `AppButton` first.
- `AppCopyButton` - a button that copies a text and says "Copied" on its own face for a moment; use it rather than a button plus a notice.
- `AppActionBar` - the row that holds a footer or toolbar's buttons, aligned left, centre or right.
- `AppLink` - a text link; use it for navigation inside a sentence, never as a button.
- `MediaRateControl` - the Like and Dislike control for a title or song; use it rather than building a rating from two icon buttons.

### Inputs

- `AppTextField` - the one-line text field with label above, helper and error text; the default for typed text.
- `AppTextarea` - the multi-line text field with the same label, helper and error contract as `AppTextField`.
- `AppNumericField` - a number field with a minimum, maximum and step; use it instead of a text field for counts and years.
- `AppSelect` - the dropdown for a short list of text options; the default choice list (a long, searchable list is `AppAutocomplete`).
- `AppSelectItem` - one option inside an `AppSelect` or `AppTypedSelect` when an option needs its own markup.
- `AppTypedSelect` - a dropdown over typed values (enums, ids) with an optional leading mark; use it when the options are not plain strings.
- `AppIntSelect` - a dropdown whose value is a whole number; a leftover that `AppSelect` replaces.
- `AppAutocomplete` - a field that searches as you type and picks one suggestion from a list fetched on demand.
- `AppComboField` - a field that suggests from a fixed list but accepts any text you type; pick it over `AppAutocomplete` when free text is valid.
- `AppSearchField` - a text field with a search glyph in front (no clear control; `AppSearchFilterRow` has one); use it for a list's search, `AppTextField` for ordinary text.
- `AppTagInput` - adds one tag at a time with suggestions; for a list of words that become chips.
- `AppNativeInput` - the bare input used by `AppTagInput` and `AppDiscoveryFilterBar`; `AppTextField` and `AppNumericField` draw their own; use it only where a field has no label or frame of its own.
- `AppNativeSelect` - a thin wrapper that draws `AppSelect` in its native form; use it only where the framed `AppSelect` does not fit.
- `AppFileUpload` - the choose-a-file control with a selected-file readout; use it for every upload.
- `AppRangeSlider` - the slider with a track, ticks and an optional value readout; use it for a bounded number on a scale.
- `AppSlider` - an older labelled slider with bounds and marks; a near-copy of `AppRangeSlider`.
- `AppFormRow` - the general aligned row of fields (and a button) with a shared message line under it, with Columns, Wrap and StackBelow options; use it for any ordinary form row, including a search form.
- `PinPad` - the number pad for a PIN, with dots that fill and a shake when wrong; used wherever a PIN is typed.

### Choices

- `AppCheckbox` - one tick box with its label; for a choice inside a form or a table row.
- `AppCheckboxRow` - a tick box laid out as a full row with a helper line; use it in a list of options, `AppCheckbox` when it sits inline.
- `AppSwitchRow` - an on or off switch with a label and helper; use it for a setting that applies at once.
- `AppChoiceRow` - one choice in a list of single choices, with a title, second line and selected state.
- `AppChoiceTile` - a large tile with the icon above its text for picking one of a few areas or kinds; the standard picker tile.
- `AppChoiceCard` - an older choice card with a corner badge; a near-copy of `AppChoiceTile`.
- `AppSegmentedControl` - two to five joined options where exactly one is on; use it for a view or mode, `AppTabs` for navigation.
- `AppToggleChip` - a pill that is pressed or not; use it to switch a filter on and off.
- `AppTickMenu` - a filter menu where several options can be ticked at once and the button reads the choice.
- `AppLayoutSwitch` - the Cards or List switch of a list page, remembered on this device.

### Notes and states

- `AppAlert` - a message in place that reports a result or failure with a tone; the one way to show an error beside the thing that failed.
- `AppQuietNote` - a calm information line with a small (i); never a warning.
- `AppSavedNote` - the quiet "Saved" line that fades by itself after a change worked.
- `AppUndoNote` - the in-place line with Undo for about ten seconds after a change that can be taken back.
- `AppInfoTip` - an (i) beside a heading whose explanation shows in the tooltip.
- `AppTooltip` - wraps content so it gets the shared tooltip; use it only for icon-only controls, disabled controls and cut-off text.
- `AppEmptyState` - the "nothing here yet" panel with an icon, title and next step.
- `AppErrorState` - the "this could not load" panel with a way forward.
- `AppPageState` - one part that draws the empty, error or loading page state; use it when a page switches between them.
- `AppSkeleton` - the grey placeholder shown while a list or card loads.
- `AppSpinner` - a spinning ring for work of unknown length; use `AppProgressBar` when the progress is known.
- `AppProgressBar` - a bar for known progress with an optional label and percentage.
- `AppArtworkProgress` - the thin progress strip along the edge of a cover for continue-watching and reading states.
- `AppStatusBadge` - a small coloured pill with a short status word and optional icon.
- `AppStatusDot` - a dot with a plain sentence that is the one status signal of a plugin or integration row.
- `AppChip` - a small label with an optional icon and tone; for tags and facts, not for actions.
- `AppMediaPill` - a media type as a soft pill in its own colour (books, movies, music and so on).
- `AppOfficialPill` - the "Official Tuvima" pill with the brand icon for plugins the company publishes.
- `AppSyncActivityIcon` - the one animated activity icon used by the top bar and the Activity progress card.
- `AppRowErrorBoundary` - wraps one row so a row that cannot be drawn shows a small notice instead of breaking the page.
- `AppSaveBar` - the Save changes and Discard bar of a settings tab that keeps edits until saved.
- `AppReorderBar` - the bar of a list's Reorder mode: a hint, Cancel and Save order.
- `AppStateCard` - the state card of a plugin, integration, tester or the local AI engine, with status, switch and facts.
- `AppMetricCard` - one big number with a label and optional tone; use it for a summary strip.
- `AppStepIndicator` - numbered steps with the current one marked; only the proof page draws it today.
- `AppChart` - a chart (donut, line, bar and others) drawn from a few series; used by one screen.

### Layout

- `AppCard` - a titled surface with an optional description; for an object or a grouped block, never for a whole settings group.
- `AppPanel` - a plain bordered surface without a header; a leftover layout piece.
- `AppContainer` - limits content to a maximum width; a leftover layout piece.
- `AppStack` - lays children in a row or column with a gap; a leftover layout piece.
- `AppGrid` - a twelve-column grid container; a leftover layout piece, with `AppItem` as its cell.
- `AppItem` - one cell of `AppGrid` with a column span per screen size.
- `AppSpacer` - a flexible gap that pushes neighbors apart in a row.
- `AppDivider` - a hairline between blocks, horizontal or vertical.
- `AppLayout` - the outer frame of an old-style page; a leftover layout piece.
- `AppMainContent` - the main area of an old-style page; a leftover layout piece.
- `AppAppBar` - the top bar of an old-style page; a leftover layout piece.
- `AppDrawer` - a side panel that slides in from an edge over or beside the page.
- `AppDrawerHeader` - the heading area at the top of an `AppDrawer`.
- `AppThemeProvider` - mounted once by each layout to apply the theme; never placed on a page.
- `AppText` - text in a named typographic role; a leftover wrapper, since pages use the type jobs directly.
- `AppDefinitionList` - label and value pairs in a definition list.
- `AppSettingsGroup` - a settings group: heading, helper line and rows on the page background.
- `AppSettingRow` - one settings row with label and helper left, control right, and a reserved status line.
- `AppDetailColumns` - the main column and slim side column of a plugin or integration page.
- `AppDetailPageFrame` - the frame of every plugin and integration page: title, status, actions, tabs and body.
- `AppListPageHeader` - the header of a list page: title, one line and the one main button.
- `AppPageHeader` - the eyebrow, title, status and actions header of a page; used by one page.
- `SidebarPageHeader` - the same style of header for a page drawn inside a sidebar shell.
- `ContextSidebarShell` - the resizable side panel that holds contextual content beside the main page.
- `AppCollapsibleRow` - the heading row of a details page's sections with a title, summary and controls; it never collapses despite its name.
- `AppExpansionPanel` - one section that expands and collapses on press.
- `AppExpansionPanels` - groups expansion panels so one or several can be open.
- `AppTabs` - tabs with one panel shown at a time; for content sections on one page.
- `AppTabPanel` - one tab and its content inside `AppTabs`.
- `AppCountTabs` - the one flat tab row with a count on each tab; for list pages and settings pages.
- `AppBreadcrumbs` - the trail of parent pages above a page.
- `AppWash` - a decorative colour wash behind a block, made from two colours.
- `AppFocusTrap` - keeps keyboard focus inside a region; used by dialogs and sheets.

### Lists and rows

- `AppList` - a plain list container; a leftover layout piece.
- `AppListItem` - one row of `AppList`; a leftover layout piece.
- `AppListCard` - the card of a card grid with icon, name, one line, badges and a footer.
- `AppTable` - a table that stacks its rows as cards on phones; use it for tabular data.
- `AppPager` - page buttons shown only when a list is longer than one page.
- `AppFilterRow` - the one row for a list's search, filters and sort; every control on one line.
- `AppSearchFilterRow` - a search box with filter menus above a card list; a near-copy of `AppFilterRow`.
- `AppDiscoveryFilterBar` - the search box, quick filters and advanced filters of a browse page.
- `AppLetterStrip` - an A to Z strip that jumps a long list to a heading.
- `AppRowMenu` - the 44 px "more" button of a row; a sheet on phones and a menu elsewhere.
- `AppMenuItem` - one entry of a pop-out menu.
- `AppOverflowMenu` - a button that opens a menu of actions over the page; use it when the menu content is custom.
- `AppAvatar` - a round or square person or provider picture at control size, with initials or an icon as fallback.
- `AppProviderLogo` - a provider's logo with a lettered fallback.
- `ProfileAvatar` - a profile's picture, an uploaded photo or a coloured circle with an icon or initial.
- `ProfileAvatarGlyph` - the built-in illustrated avatar icons drawn inside `ProfileAvatar`.
- `RecycleBinEntry` - the small "Recycle bin" line at the foot of a library page.
- `RecoveryCodesDisplay` - shows a person's one-time recovery codes with copy and download.
- `ToolRequirementRow` - one tool or download and its state, shared by setup and Settings.
- `ToolsSummaryLine` - the "5 tools detected, 4 ready" summary chips.
- `ProviderCredentialForm` - the key and secret fields of a provider, shown masked.

### Icons and pictures

- `AppMaterialIcon` - draws one icon from the pinned catalog; the default for any icon beside text.
- `AppIcon` - draws an icon by catalog name at a step on the icon size ladder; use it where the name comes from data.
- `AppIconTile` - an icon on a tinted square sized by the icon ladder.
- `AppImage` - a picture that asks the Engine for the copy sized to how it is drawn.
- `AppMediaArtwork` - a cover with a fallback, aspect ratio, progress strip and badge.
- `TuvimaArtworkStack` - a fan of a few covers for a stack or group.
- `GroupCoverCollage` - the landscape cover collage every group tile draws.
- `GroupHeroCovers` - the cluster of a group's covers on its own page.
- `MediaArtworkGroupPreview` - a small preview of a group's covers for editors and pickers.
- `JustifiedGalleryLayout` - the script hook that makes a gallery's rows fill the width; draws nothing itself.
- `MediaViewerFaceBox` - a frame drawn over a person's face in the photo viewer.
- `PlaybackUtilityGlyph` - the outline player glyphs used by transport and tool buttons.

### Dialogs and overlays

- `AppDialogShell` - the window frame for a dialog the page opens inline; the default for a new dialog.
- `AppDialogFrame` - the frame the dialog service draws around each service-opened dialog; never placed by hand.
- `AppDialogHost` - mounted by each layout to show the dialogs the service opens; never placed on a page.
- `AppConfirmDialog` - the one "are you sure" dialog for short confirmations.
- `AppMessageBox` - the dialog service's generic message and question box.
- `AppPickResultDialog` - the one "pick a result" window with search, cover list and Use.
- `AppPopover` - a panel anchored to a control with dismissal and placement.
- `AppPopout` - the sized pop-out surface (menu or panel) drawn inside a popover.
- `AppPopoverHost` - mounted by each layout to place pop-overs in the top layer; never placed on a page.
- `AppViewer` - the full-screen surface for photos, pages and documents with its own close.
- `MediaViewerShell` - the photo and video viewer's frame with next, previous and actions.
- `DeleteFromLibraryDialog` - the one confirmation for removing titles from the library.
- `ServerFolderPicker` - the dialog or inline form for choosing a folder on the server.
- `ProviderOnboardingDialog` - the guided dialog for adding or editing a provider's access.

### Browser

- `AppBrowserFrame` - the shared browser layout with a side list, a toolbar and rows; used by the supporting-files browser and the folder picker.
- `AppBrowserColumn` - a header cell of the browser list that can sort.
- `AppBrowserFolderRow` - a folder row of the browser with its name and when it changed.
- `AppBrowserItemRow` - a file row of the browser with tick, badge, name and cells.
- `AppBrowserRowDetail` - a panel opened under a browser row, spanning the whole list.
- `AppBrowserSideItem` - one place or filter in the browser's side list.
- `AppBrowserSideSection` - a group of side items with an optional heading.

### Timeline

- `AppTimelineGroupingControl` - the choice of how a timeline groups its entries (year or decade, day, week, month).
- `AppTimelineNavigator` - the jump list of periods beside a timeline.
- `AppTimelineSlot` - a box placed along a time axis by percentage; used by the plugin guide timeline.

### Playback

- `PlaybackSeekRail` - the one seek rail of every player: elapsed time, rail, total or remaining time, chapter ticks and bookmarks.
- `PlaybackContextRow` - a row of the player's context panels with a thumbnail, title and duration.
- `PlaybackListRow` - the compact row of the Queue, Episodes and Chapters panels.
- `PlaybackSheetList` - the list container of a phone player sheet.
- `PlaybackSheetRow` - one row of a phone player sheet.
- `PlaybackActivityMark` - the small bars that show an item is playing.
- `BookmarksPanel` - the Bookmarks panel every player and reader uses.

## Mockups

[`mockups/`](mockups/) holds the spring-2026 design previews and their own older token file `colors_and_type.css`. Those values are older than the shipped ones. Use them for layout ideas, not values.

## Known gaps

- A few components still set a color inline in their markup (avatar fallbacks, charts, the design-system swatches); the color lock reads style files, and the hex count ceiling covers markup.
- Text sizes written by hand remain only where the written list in `LookRatchetGuardrailTests` names them (hero titles, the players, subtitle cues, the map, icons and artwork stand-ins).
- `config/ui/palette.json` still feeds some chips and Universe graphs; media-type colors the Engine serves come from it. Page colors come from the tokens.
- The token file still defines values the ladders above do not name: `--tl-letter-spacing-label` (0.08em, while the overline rule says 0.06em), `--tl-line-height-relaxed`, `--tl-bg-app-gradient` and `--tl-bg-shell-gradient` (the shell is meant to carry no gradient), and `--tl-radius-lg` (equal to `--tl-radius-md`). The cascade cleanup packet decides which go.

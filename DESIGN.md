# Backseat UI Design Contract (`DESIGN.md`)

> Status: **Locked (v2 Native Windows Companion)**. Approved mockup: `docs/mockups/backseat-ui-v2.html`. Design brief: `docs/mockups/UI_DESIGN_BRIEF.md`.

## 1. Visual Identity & Product Archetype

- **Archetype**: Native Windows 11 / Discord / Spotify / Claude Desktop companion utility for a second monitor.
- **Primary Context**: Sits on a second monitor next to a fullscreen game in a dimly lit room. Must be calm, legible, and immediately scannable at a glance without fighting the game for attention.
- **Structure**: Separate regions with three calm neutral dark surface layers and generous spacing (`16px` to `24px`), NOT hairline border boxes around every label or badge.

## 2. Anti-Slop Bans (Hard Rules)

Every agent (`agy`, `claude`, `omp`) MUST obey these rules:

1. **No purple/indigo/cyan gradient fills** on backgrounds, buttons, headers, or borders.
2. **No glowing neon box-shadows** or ambient radial blur blobs behind cards.
3. **No glassmorphism blur soup** (`backdrop-filter: blur(...)`) stacked over busy surfaces.
4. **No stacked chrome overload**: One `52px` header per view. The native OS window owns minimize, maximize, and close buttons. Live status belongs in the bottom-left Discord-style dock (or bottom bar on narrow widths), never a stacked top telemetry rack.
5. **No border/box soup**: Timings and model names are plain muted text; keycaps are soft fills (`--fill-key`) with no borders; 1px dividers (`--divider`) appear only in structural seams (under header, beside companion panel, between master list and detail pane).
6. **No try-hard themed typography**: No serifs, no ALL-CAPS tracked-out micro-telemetry headers everywhere, no segmented 24-LED VU bars. Use native Windows `Segoe UI Variable` in normal sentence case and a single thin level bar for live audio.
7. **No emojis as UI icons**. Use crisp inline SVG icons with uniform stroke width (`1.6px` to `1.75px`).
8. **No decorative pulsing dots or idle animations**. Motion only reflects real live audio or active processing.
9. **No ad-hoc styles**. Every color, surface, divider, radius, spacing step, and font size MUST come from the CSS custom properties below.

## 3. Locked Design Tokens (`ui/src/styles/tokens.css`)

```css
:root {
  /* Three calm neutral dark surfaces (Discord / Windows 11 DNA) */
  --bg-sidebar: #111214; /* left nav rail and bottom-left dock */
  --bg-canvas:  #17181c; /* main workspace */
  --bg-panel:   #14151a; /* right companion panel (Live view) */
  --bg-card:    #1f2127; /* cards, chat bubbles, grouped settings rows */
  --bg-hover:   #272a32; /* hover states and neutral control fills */
  --bg-active:  #2e3139; /* pressed or active row fills */
  --bg-inset:   #0f1013; /* raw item text, Markdown editor well */

  /* Structural dividers and subtle fills */
  --divider:    #25272e; /* used sparingly on main seams only */
  --fill-key:   rgba(255, 255, 255, 0.07); /* soft borderless keycap fill */
  --fill-track: #363943; /* sliders and thin audio level tracks */

  /* Typography colors (verified >= 4.6:1 muted, >= 7.4:1 secondary, >= 12.3:1 primary) */
  --text-primary:   #eceef2;
  --text-secondary: #b6bbc4;
  --text-muted:     #8c929d;

  /* Single intentional brand accent (Cool blue, distinct from green Ready) */
  --accent:       #5b9cf6;
  --accent-hover: #7db1f8;
  --accent-fg:    #0b1220;
  --accent-tint:  rgba(91, 156, 246, 0.14);

  /* Semantic Copilot States */
  --state-ready:     #48b86e;
  --state-listening: #f0704f;
  --state-thinking:  #e8ad3e;
  --state-speaking:  var(--accent);
  --state-starting:  #9ba2ad;
  --state-error:     #f2555d;
  --state-error-bg:  #2b1c20;

  /* Restrained PoE2 Rarity Tints (item names only, never solid card fills) */
  --rarity-normal: #d9dce2;
  --rarity-magic:  #8eaaf2;
  --rarity-rare:   #e7cf6f;
  --rarity-unique: #de8c4c;

  /* Native Windows Typography (zero network font dependencies) */
  --font-ui:      "Segoe UI Variable Text", "Segoe UI", system-ui, -apple-system, sans-serif;
  --font-display: "Segoe UI Variable Display", "Segoe UI", system-ui, -apple-system, sans-serif;
  --font-mono:    "Cascadia Mono", Consolas, ui-monospace, monospace;

  /* 6-Step Type Scale (Windows 11 / Discord ergonomics) */
  --fs-xs:   12px; /* timestamps, metadata, keycaps */
  --fs-sm:   13px; /* secondary descriptions, sidebar items */
  --fs-base: 14px; /* body controls, user messages, settings labels */
  --fs-md:   15px; /* assistant answers for across-the-desk legibility */
  --fs-lg:   16px; /* view titles, section headings */
  --fs-xl:   20px; /* empty state titles, inspected item titles */

  /* Spacing (4px base grid) */
  --sp-1: 4px;
  --sp-2: 8px;
  --sp-3: 12px;
  --sp-4: 16px;
  --sp-5: 20px;
  --sp-6: 24px;
  --sp-8: 32px;

  /* Radii */
  --r-xs: 4px;  /* keycaps */
  --r-sm: 6px;  /* inputs, small buttons */
  --r-md: 8px;  /* nav items, list rows */
  --r-lg: 10px; /* cards, grouped settings blocks */
  --r-xl: 14px; /* chat bubbles, composer dock */

  /* Elevation (popovers and toasts only) */
  --shadow-pop: 0 12px 32px rgba(0, 0, 0, 0.5), 0 0 0 1px rgba(255, 255, 255, 0.08);
}
```

## 4. Responsive Shell Geometry

- **Wide (>= 1100px)**: 224px left sidebar + fluid center workspace + 288px right companion panel (Live view only, toggleable).
- **Medium (880px to 1099px)**: Narrower columns, sidebar shortcut hints hidden.
- **Narrow (700px to 879px)**: Sidebar collapses to icon rail, dock moves to a full-width bottom player bar (Spotify style).
- **Compact (< 700px, including 560px side column)**: Companion panel hides automatically; zero horizontal overflow.
- **Zero layout shift**: Header, stream container, composer dock, and status dock keep fixed geometry across all 7 states.

## 5. Required States for Every UI View

Every screen MUST explicitly support and verify:
1. **Ready** (idle, waiting for `F8` Talk or `F9` Talk + Screenshot)
2. **Listening** (PTT held, live thin level line, pending bubble)
3. **Thinking** (STT complete, model/search running)
4. **Speaking** (TTS streaming, Stop speaking enabled)
5. **Starting** (startup warmup checklist, hold controls disabled)
6. **Empty** (no turns yet / no saved gear yet, actionable next steps)
7. **Error** (actionable banner/card with recovery action, never blank)

## 6. Batch K Grouped UI Primitives & Companion Layout

Batch K keeps all locked tokens from Section 3 verbatim and introduces four reusable layout patterns (`Backseat.App.Controls.Common`) for calm, scannable settings and companion surfaces.

### 6.1 Grouped Row Card (`GroupedSectionControl` + `GroupedRowControl`)

- **External section header**: Placed above the card (`Margin="4,0,0,8"`), not inside it. Uses `FsSm` (`13px`), `FontWeight="Medium"`, `TextMutedBrush` (`#8c929d`), sentence case. Collapsed when empty and no header action is set.
- **Card container**: Single rounded `BgCardBrush` (`#1f2127`) surface with `CornerRadius="{StaticResource RLg}"` (`10px`), `Padding="0"`, no outer border, and rounded geometry clipping so row hover fills never bleed past the corners.
- **Row anatomy**: `MinHeight="46"` for single-line rows and `MinHeight="56"` when a 1-line subtitle is present; `Padding="14,10"`. Left slot holds an optional `16px` `IconView` (`TextSecondaryBrush`, stroke `1.65px`) plus `12px` gap, title (`FsBase`, `FontWeight="Medium"`, `TextPrimaryBrush`), and optional trimmed subtitle (`FsXs`, `TextMutedBrush`). Right slot holds a muted value summary (`FsSm`, `TextMutedBrush`, trimmed) and/or an inline control, plus an optional `14px` `IconChevronRight` (`TextMutedBrush`).
- **Inset hairline dividers**: `1px` `DividerBrush` (`#25272e`) on top of adjacent rows (never above the first row or below the last), inset `42px` on the left when an icon is shown (aligned with the title text), `14px` when no icon is shown, and `14px` on the right.
- **Interaction modes**: Clickable drill-in rows wrap content in a keyboard-focusable button (`BgHoverBrush` hover, `BgActiveBrush` pressed, inset `2px` `AccentBrush` focus ring). Non-clickable rows render without a button wrapper so hosted toggles, dropdowns, and inputs own focus directly.
- **Compact stacking**: In narrow layouts (`< 640px`), `IsCompactStacked="True"` moves right-side values and controls cleanly onto a second row below the title and subtitle with zero horizontal clipping.

### 6.2 Sub-View Breadcrumb Header (`SubViewHeaderControl`)

- Renders `< Parent / Current` in a single bottom-divided header bar with optional right-aligned action content (`RightContent`).
- Uses `52px` height on full views (Settings sub-pages) and `44px` height in compact side panels (`IsCompact="True"` on Companion sub-views).
- Pressing `Escape` (when no inner recorder or confirmation is open) returns to the parent overview.

### 6.3 Resizable Companion Splitter

- Sits on the `1px` `DividerBrush` seam between the Live stream and the Companion panel with a `6px` transparent drag hit target (`SizeWE`).
- Bounds: `260px` minimum, `320px` default, `520px` maximum, further capped so the Live chat stream keeps at least `420px` width.
- Double-clicking or pressing `Home` resets to `320px`; `Left`/`Right` arrows resize by `16px` (`Shift+Arrow` by `4px`).
- Width persists in `.backseat-ui-state.json` under `companion_width` and is clamped to `[260, 520]` on load and save.

### 6.4 Compact Overlay Drawer

- Below `880px` workspace width, the Companion panel switches from an inline split pane to a right-aligned overlay drawer (`min(340px, workspace - 36px)`) backed by a clickable dark scrim and `ShadowPop` elevation.
- Clicking the scrim or pressing `Escape` closes the drawer, keeping Memory and Session Handoff reachable at `560x800`.

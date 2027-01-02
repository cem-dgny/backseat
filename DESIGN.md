# Backseat UI Design Contract (`DESIGN.md`)

> Status: **Locked (v3 Carbon & Cobalt Native Pure WPF)**. Source of truth: `dotnet/src/Backseat.App/Themes/Tokens.xaml` and `dotnet/src/Backseat.App/Themes/Controls.xaml`.

## 1. Visual Identity & Product Archetype

- **Archetype**: Native Windows 11 / Orca-grade matte dark companion utility for a second monitor, built in 100% Pure WPF (.NET 10).
- **Primary Context**: Sits on a second monitor next to a fullscreen game in a dimly lit room. Must be calm, legible, and immediately scannable at a glance without fighting the game for attention.
- **Palette Philosophy (Carbon & Cobalt)**: True neutral matte charcoal surfaces (zero purple, green, or brown tint) layered in crisp graphite steps, paired with a two-role Studio Cobalt blue accent: rich Studio Cobalt (`#0e67b5`) with pure white ink (`#ffffff`) for primary CTAs and toggles, and luminous Cobalt-Cerulean (`#58aff8`) for active navigation labels, links, icons, and focus borders on dark surfaces.
- **Structure**: Separate regions with calm stepped neutral surfaces, generous spacing (`16px` to `24px`), and restrained `1px` hairline dividers (`DividerBrush` / `BorderRimBrush`) rather than noisy nested boxes or heavy blur shadows.

### Desktop terminology

- **Backseat** is the product name. Use **Your AI gaming companion.** on first setup.
- Use **Companion** for the companion panel and **Memory** for managing saved notes.
- Use **My Build** for the player's current build. Keep **Build Guide** for reference material.
- Use **Talk to Backseat** when an action starts a conversation. Describe setup and navigation by their actual destination.

## 2. Anti-Slop Bans (Hard Rules)

Every agent (`agy`, `claude`, `omp`) MUST obey these rules:

1. **No gradient fills** (`LinearGradientBrush`, `RadialGradientBrush`) on backgrounds, buttons, headers, or borders.
2. **No glowing neon box-shadows**, `BlurEffect`, or ambient radial blur blobs behind cards or large scroll containers. `DropShadowEffect` is restricted to `ShadowPop` on popovers, menus, tooltips, and dialogs only.
3. **No glassmorphism blur soup** stacked over busy surfaces.
4. **No stacked chrome overload**: One `52px` header per view. The native OS window owns minimize, maximize, and close buttons. Live status belongs in the bottom-left status dock (or bottom bar on narrow widths), never a stacked top telemetry rack.
5. **No border/box soup**: Timings and model names are plain muted text; keycaps are soft fills (`FillKeyBrush`) with no borders; `1px` dividers (`DividerBrush`) appear on structural seams and refined card edges only.
6. **No try-hard themed typography**: No serifs, no ALL-CAPS tracked-out micro-telemetry headers everywhere, no segmented 24-LED VU bars. Use native Windows `Segoe UI Variable` in normal sentence case and a single thin level bar for live audio.
7. **No emojis as UI icons**. Use crisp vector path icons (`Themes/Icons.xaml`) with uniform stroke width (`1.6px` to `1.75px`).
8. **No decorative pulsing dots or idle animations**. Motion only reflects real live audio or active processing.
9. **No ad-hoc styles or color literals**. Every color, surface, divider, radius, spacing step, and font size MUST come from `Themes/Tokens.xaml` and `Themes/Controls.xaml`.
10. **No em dashes (`U+2014`)** in user-facing copy, docs, or UI strings.

## 3. Carbon & Cobalt Design Tokens (`dotnet/src/Backseat.App/Themes/Tokens.xaml`)

### 3.1 Surface Elevation Hierarchy

Surfaces step smoothly from deepest recessed wells to elevated floating cards while staying strictly neutral matte charcoal (`OKLCH chroma <= 0.004`).

| Token (`Color` / `SolidColorBrush`) | Hex | Role |
| --- | --- | --- |
| `BgFrame` / `BgFrameBrush` | `#0b0b0c` | Deepest outer frame and lightbox backing |
| `BgInset` / `BgInsetBrush` | `#0d0d0e` | Recessed text inputs, raw item text, code and Markdown wells |
| `BgSidebar` / `BgSidebarBrush` | `#121213` | Left navigation rail and compact bottom dock |
| `BgPanel` / `BgPanelBrush` | `#151516` | Right companion panel, composer tool buttons, secondary wells |
| `BgCanvas` / `BgCanvasBrush` | `#181819` | Main workspace background |
| `BgComposer` / `BgComposerBrush` | `#1f2022` | Unified floating chat composer surface |
| `BgCard` / `BgCardBrush` | `#232325` | Elevated cards, grouped settings blocks, popovers, tooltips |
| `BgUserBubble` / `BgUserBubbleBrush` | `#232325` | Compact right-aligned user message bubble surface |
| `BgHover` / `BgHoverBrush` | `#2b2b2e` | Hover fill for rows, ghost buttons, and neutral controls |
| `BgActive` / `BgActiveBrush` | `#34353a` | Pressed state and active neutral control fills |

### 3.2 Dividers, Hairline Rims & Subtle Fills

| Token (`Color` / `SolidColorBrush`) | Hex | Role |
| --- | --- | --- |
| `Divider` / `DividerBrush` | `#2b2b2e` | `1px` structural seam dividers and subtle card hairlines |
| `BorderRim` / `BorderRimBrush` | `#3f3f44` | `1px` crisp interactive borders, floating composer/popup rims, hover emphasis |
| `FillKey` / `FillKeyBrush` | `#13F4F4F5` | Soft borderless keycap fill (`rgba(244, 244, 245, 0.075)`) |
| `KeyFg` / `KeyFgBrush` | `#b4b6bd` | Keycap label ink (`>= 8.7:1` on sidebar/canvas) |
| `FillTrack` / `FillTrackBrush` | `#34353a` | Slider tracks, thin audio level tracks, scrollbar thumbs |
| `Scrim` / `ScrimBrush` | `#80000000` | Compact overlay drawer and modal backdrop scrim |

### 3.3 Typography Colors (Verified WCAG AA/AAA Contrast)

| Token (`Color` / `SolidColorBrush`) | Hex | Contrast on `BgCanvas` (`#181819`) | Contrast on `BgCard` (`#232325`) |
| --- | --- | --- | --- |
| `TextPrimary` / `TextPrimaryBrush` | `#f4f4f5` | `16.14:1` | `14.27:1` |
| `TextSecondary` / `TextSecondaryBrush` | `#c8c9cd` | `10.72:1` | `9.48:1` |
| `TextMuted` / `TextMutedBrush` | `#97989f` | `6.17:1` | `5.46:1` |

### 3.4 Studio Cobalt Brand Accent (Two Calibrated Roles)

Solid primary controls use deep Studio Cobalt with pure white text; text, links, active nav states, icons, and keyboard focus rings on dark surfaces use luminous Cobalt-Cerulean.

| Token (`Color` / `SolidColorBrush`) | Hex | Role & Contrast |
| --- | --- | --- |
| `AccentCta` / `AccentCtaBrush` | `#0e67b5` | Primary CTA fill, active toggle track, slider filled track (`5.79:1` with `#ffffff`) |
| `AccentCtaHover` / `AccentCtaHoverBrush` | `#1474c7` | Primary CTA hover fill (`4.82:1` with `#ffffff`) |
| `AccentCtaPressed` / `AccentCtaPressedBrush` | `#0b5394` | Primary CTA pressed fill (`7.84:1` with `#ffffff`) |
| `AccentCtaFg` / `AccentCtaFgBrush` | `#ffffff` | Pure white ink on Studio Cobalt CTAs and active toggle thumbs |
| `AccentRim` / `AccentRimBrush` | `#2e8ae0` | `1px` top-edge specular rim on Studio Cobalt buttons and active badges |
| `Accent` / `AccentBrush` | `#58aff8` | Active ink, links, icons, and audio level emphasis (`7.52:1` on canvas, `6.65:1` on card) |
| `AccentInk` / `AccentInkBrush` | `#58aff8` | Explicit semantic alias for luminous Cobalt ink and focus borders |
| `AccentHover` / `AccentHoverBrush` | `#7ac1fa` | Lighter Cobalt hover state for luminous accent elements |
| `AccentFg` / `AccentFgBrush` | `#0b1929` | Deep navy ink for legacy fills paired with `AccentBrush` (`7.51:1`) |
| `AccentTint` / `AccentTintBrush` | `#291476d2` | Soft Cobalt background tint (`rgba(20, 118, 210, 0.16)`) for active nav and selected rows |
| `AccentBorder` / `AccentBorderBrush` | `#4d58aff8` | Soft Cobalt border tint (`rgba(88, 175, 248, 0.30)`) for active nav, toggles, and pills |

### 3.5 Semantic Companion States & PoE2 Rarity Tints

Every semantic state token exceeds `4.5:1` WCAG AA contrast against both `BgCanvas` (`#181819`) and `BgCard` (`#232325`).

| Token (`Color` / `SolidColorBrush`) | Hex | Role & Contrast |
| --- | --- | --- |
| `StateReady` / `StateReadyBrush` | `#4ac487` | Emerald ready (`8.06:1` on canvas, `7.12:1` on card) |
| `StateListening` / `StateListeningBrush` | `#f27468` | Coral listening (`6.31:1` on canvas, `5.58:1` on card) |
| `StateThinking` / `StateThinkingBrush` | `#e8be6c` | Warm amber thinking (`10.15:1` on canvas, `8.97:1` on card) |
| `StateSpeaking` / `StateSpeakingBrush` | `#58aff8` | Cobalt speaking (`7.52:1` on canvas) |
| `StateStarting` / `StateStartingBrush` | `#9b9da6` | Neutral graphite startup (`6.56:1` on canvas, `5.80:1` on card) |
| `StateError` / `StateErrorBrush` | `#f47179` | Rose crimson error (`6.32:1` on canvas, `5.92:1` on `StateErrorBg`) |
| `StateErrorBg` / `StateErrorBgBrush` | `#32161a` | Deep crimson error banner and danger/cancel button fill |
| `StateErrorHoverBg` / `StateErrorHoverBgBrush` | `#421d23` | Danger/cancel button hover fill (`5.23:1` with `StateError`) |
| `StateErrorPressedBg` / `StateErrorPressedBgBrush` | `#261013` | Danger/cancel button pressed fill (`6.42:1` with `StateError`) |
| `StateErrorBorder` / `StateErrorBorderBrush` | `#61f47179` | Crimson danger/cancel border (`rgba(244, 113, 121, 0.38)`) |
| `RarityNormal` / `RarityNormalBrush` | `#e0e1e6` | PoE2 Normal item text (`12.01:1` on card) |
| `RarityMagic` / `RarityMagicBrush` | `#85b8ff` | PoE2 Magic item text (`7.69:1` on card) |
| `RarityRare` / `RarityRareBrush` | `#ecd379` | PoE2 Rare item text (`10.58:1` on card) |
| `RarityUnique` / `RarityUniqueBrush` | `#ea9a5d` | PoE2 Unique item text (`6.93:1` on card) |

### 3.6 Typography, Spacing, Radii & Elevation

- **Fonts**: `FontUi` (`Segoe UI Variable Text, Segoe UI`), `FontDisplay` (`Segoe UI Variable Display, Segoe UI`), `FontMono` (`Cascadia Mono, Consolas`). Zero network font dependencies.
- **6-Step Type Scale**: `FsXs` (`12`), `FsSm` (`13`), `FsBase` (`14`), `FsMd` (`15`), `FsLg` (`16`), `FsXl` (`20`).
- **4px Spacing Grid**: `Sp1` (`4`), `Sp2` (`8`), `Sp3` (`12`), `Sp4` (`16`), `Sp5` (`20`), `Sp6` (`24`), `Sp8` (`32`), plus `PageMaxWidth` (`1080`) for centered non-Live page chrome and `LaneMaxWidth` (`780`) for centered single-column reading and form lanes.
- **Radii**: `RXs` (`4`, keycaps), `RSm` (`6`, compact items), `RMd` (`8`, buttons, inputs, nav items, dropdowns), `RLg` (`10`, cards, grouped settings blocks), `RXl` (`14`, pills and badges), `R2Xl` (`16`, floating composer), `RUserBubble` (`16,16,5,16`, compact right-aligned user chat bubble), `RFull` (`999`, full capsule pills).
- **Elevation**: `ShadowPop` (`#000000`, `Opacity=0.5`, `BlurRadius=32`, `ShadowDepth=12`, `Direction=270`, `RenderingBias=Performance`) used strictly on popovers, tooltips, context menus, and compact drawers.

## 4. Shared Pure WPF Control Finish (`Themes/Controls.xaml`)

- **Primary CTA (`PrimaryButtonStyle`)**: Studio Cobalt fill (`AccentCtaBrush` `#0e67b5`), pure white ink (`AccentCtaFgBrush` `#ffffff`), `1px` top specular rim (`AccentRimBrush` `#2e8ae0`), `RMd` (`8px`) corners, crisp hover (`AccentCtaHoverBrush`) and pressed (`AccentCtaPressedBrush`) states.
- **Secondary & Ghost Actions**: `SecondaryButtonStyle` (`BgPanelBrush` with `1px` `BorderRimBrush`, `AccentBorderBrush` on hover), `QuietButtonStyle` (transparent ghost with `BgHoverBrush`/`BgActiveBrush`), `IconButtonStyle` (`32x32`, `RMd`), `PillButtonStyle` (`RXl` capsule with `DividerBrush` hairline), and `ComposerToolButtonStyle` (compact `BgPanelBrush` tool toggles with `Tag="Active"` cobalt tint).
- **Danger & Cancel (`DangerButtonStyle`)**: `StateErrorBgBrush` fill, `StateErrorBrush` text, `1px` `StateErrorBorderBrush`, dedicated `StateErrorHoverBgBrush` / `StateErrorPressedBgBrush` transitions.
- **Navigation & Segmented Tabs**: `NavButtonStyle` (`Tag="Active"` uses `AccentTintBrush` + `AccentBorderBrush` + `AccentInkBrush` SemiBold); `SegmentedTabContainerStyle` + `SegmentedTabRadioButtonStyle` for compact mode switches.
- **Inputs & Pickers**: `DarkTextBoxStyle`, `DarkMultilineTextBoxStyle`, and `DarkComboBoxStyle` use `BgInsetBrush` (`#0d0d0e`), `1px` `DividerBrush` resting border, `BorderRimBrush` on hover, and `AccentInkBrush` (`#58aff8`) on focus or open dropdown.
- **Toggles, Sliders & Scrollbars**: `DarkToggleSwitchStyle` activates with `AccentCtaBrush` track and white `AccentCtaFgBrush` thumb; `DarkSliderStyle` pairs `AccentCtaBrush` track fill with `AccentInkBrush` thumb; `DarkScrollBarStyle` uses slim `10px` tracks with responsive hover and drag states.
- **Surface Containers**: `CardBorderStyle` (`BgCardBrush` + `1px` `DividerBrush` + `RLg`), `ElevatedCardBorderStyle` (`BorderRimBrush`), `InsetWellStyle` (`BgInsetBrush` + `1px` `DividerBrush` + `RMd`), `FloatingComposerBorderStyle` (`BgComposerBrush` + `1px` `BorderRimBrush` + `R2Xl`), and `UserBubbleBorderStyle` (`BgUserBubbleBrush` + `1px` `DividerBrush` + `RUserBubble`).

## 5. Live Workspace Layout Principles (Wave 2 Contract)

- **Centered `780px` reading lane (`LaneMaxWidth`)**: Both the conversation stream and the floating composer align inside a fluid column capped at `780px` max width (`HorizontalAlignment="Stretch"`, `MaxWidth="{StaticResource LaneMaxWidth}"`) so long answers stay comfortable to scan on wide second monitors while gracefully filling narrow widths.
- **Compact right-aligned user bubbles**: Spoken and typed user turns render right-aligned at content width (`BgUserBubbleBrush`, `RUserBubble` `16,16,5,16`, capped at ~76% lane width) with any attached screen/clipboard chip stacked cleanly above.
- **Unboxed assistant responses**: Backseat replies sit directly on `BgCanvasBrush` without heavy card chrome so markdown lists, rarity callouts, and memory chips read cleanly at a glance.
- **Unified floating composer**: Single `FloatingComposerBorderStyle` (`BgComposerBrush` `#1f2022`, `1px` `BorderRimBrush`, `16px` radius) housing the prompt input, compact left tool toggles (`+ Screen`, `+ Clipboard`, speak toggle), and right-aligned Studio Cobalt Send CTA (or crimson Cancel Turn button while a turn is active), with quiet hotkey hints directly below.

## 6. Responsive Shell Geometry & Width System

- **Page width cap (`PageMaxWidth = 1080`)**: Centered for non-Live page chrome (header inner content, tabs, toolbars, master-detail layouts, and onboarding chrome). Each `1px` header bottom divider seam stays full-width across the window so pages remain visually seamless while header actions and footers never strand far to the right on ultrawide or 4K displays.
- **Reading and form lane (`LaneMaxWidth = 780`)**: Centered single-column reading and form content inside pages (Live chat stream and composer, Settings form cards, and reading tabs).
- **Wide (>= 1100px)**: 224px left sidebar + fluid center workspace + resizable right companion panel (Live view only, toggleable).
- **Medium (880px to 1099px)**: Narrower columns, sidebar shortcut hints hidden.
- **Narrow (700px to 879px)**: Sidebar collapses to icon rail, dock moves to a full-width bottom player bar.
- **Compact (< 700px, including 560px side column)**: Companion panel switches to an overlay drawer; zero horizontal overflow.
- **Zero layout shift**: Header, stream container, composer dock, and status dock keep fixed geometry across all 7 states.

## 7. Required States for Every UI View

Every screen MUST explicitly support and verify:
1. **Ready** (idle, waiting for `F8` Talk or `F9` Talk + Screenshot)
2. **Listening** (PTT held, live thin level line, pending bubble)
3. **Thinking** (STT complete, model/search running, Cancel turn enabled)
4. **Speaking** (TTS streaming, Stop speaking enabled)
5. **Starting** (startup warmup checklist, hold controls disabled)
6. **Empty** (no turns yet / no saved gear yet, actionable next steps)
7. **Error** (actionable banner/card with recovery action, never blank)

## 8. Grouped UI Primitives & Companion Layout

The reusable layout primitives (`Backseat.App.Controls.Common`) consume the locked Carbon & Cobalt tokens verbatim for calm, scannable settings and companion surfaces.

### 8.1 Grouped Row Card (`GroupedSectionControl` + `GroupedRowControl`)

- **External section header**: Placed above the card (`Margin="4,0,0,8"`), not inside it. Uses `FsSm` (`13px`), `FontWeight="Medium"`, `TextMutedBrush` (`#97989f`), sentence case. Collapsed when empty and no header action is set.
- **Card container**: Single rounded `BgCardBrush` (`#232325`) surface with `CornerRadius="{StaticResource RLg}"` (`10px`), `Padding="0"`, and rounded geometry clipping so row hover fills never bleed past the corners.
- **Row anatomy**: `MinHeight="46"` for single-line rows and `MinHeight="56"` when a 1-line subtitle is present; `Padding="14,10"`. Left slot holds an optional `16px` `IconView` (`TextSecondaryBrush`, stroke `1.65px`) plus `12px` gap, title (`FsBase`, `FontWeight="Medium"`, `TextPrimaryBrush`), and optional trimmed subtitle (`FsXs`, `TextMutedBrush`). Right slot holds a muted value summary (`FsSm`, `TextMutedBrush`, trimmed) and/or an inline control, plus an optional `14px` `IconChevronRight` (`TextMutedBrush`).
- **Inset hairline dividers**: `1px` `DividerBrush` (`#2b2b2e`) on top of adjacent rows (never above the first row or below the last), inset `42px` on the left when an icon is shown (aligned with the title text), `14px` when no icon is shown, and `14px` on the right.
- **Interaction modes**: Clickable drill-in rows wrap content in a keyboard-focusable button (`BgHoverBrush` hover, `BgActiveBrush` pressed, inset `2px` `AccentBrush` focus ring). Non-clickable rows render without a button wrapper so hosted toggles, dropdowns, and inputs own focus directly.
- **Compact stacking**: In narrow layouts (`< 640px`), `IsCompactStacked="True"` moves right-side values and controls cleanly onto a second row below the title and subtitle with zero horizontal clipping.

### 8.2 Sub-View Breadcrumb Header (`SubViewHeaderControl`)

- Renders `< Parent / Current` in a single bottom-divided header bar with optional right-aligned action content (`RightContent`).
- Uses `52px` height on full views (Settings sub-pages) and `44px` height in compact side panels (`IsCompact="True"` on Companion sub-views).
- Pressing `Escape` (when no inner recorder or confirmation is open) returns to the parent overview.

### 8.3 Resizable Companion Splitter

- Sits on the `1px` `DividerBrush` seam between the Live stream and the Companion panel with a `6px` transparent drag hit target (`SizeWE`).
- Bounds: `260px` minimum, `320px` default, `520px` maximum, further capped so the Live chat stream keeps at least `420px` width.
- Double-clicking or pressing `Home` resets to `320px`; `Left`/`Right` arrows resize by `16px` (`Shift+Arrow` by `4px`).
- Width persists in `.backseat-ui-state.json` under `companion_width` and is clamped to `[260, 520]` on load and save.

### 8.4 Compact Overlay Drawer

- Below `880px` workspace width, the Companion panel switches from an inline split pane to a right-aligned overlay drawer (`min(340px, workspace - 36px)`) backed by a clickable dark scrim and `ShadowPop` elevation.
- Clicking the scrim or pressing `Escape` closes the drawer, keeping Memory and Session Handoff reachable at `560x800`.

### 8.5 Companion Game Profile & Guide Controls (BACK-70)

- **Sidebar placement**: The Compact game profile selector lives in the top-left sidebar rail (`CompanionProfileSelectorControl`, `CompanionProfileSelectorViewModel`, `CompanionProfileGuideViewModel`). The sidebar rail contains only **Live** and **Settings**; character/gear/build controls stay reachable through the Companion game profile and Live context Equipped Gear drawer. The selector is **collapsed by default** as a `44px` header showing the `32px` avatar (`AccentTintBrush`/`AccentBorderBrush`/`AccentInkBrush`), active profile display name, and the live character summary (`Class · Lv N`) trimmed on one line.
- **Expanded details**: Clicking the header expands a `BgCardBrush` panel with `DividerBrush` hairline seams. The first row reports real game connection (`Game connected` with a `StateReadyBrush` `7px` dot, or `Game not connected` with a `FillTrackBrush` dot) for Path of Exile 2; non-PoE2 profiles keep only strategy-notes controls. Below a divider, the guide section shows loading, active guide name plus author byline (`by <author>` parsed from the saved guide), error state with `Try again`, or an `Attach guide` link when no guide is saved. Saved-guide list errors (`GuidesViewModel.GuideLoadError`) surface inline while `Attach guide` and `Import or paste a guide...` remain usable. Live context no longer repeats a separate `Build Guide` overview row.
- **Guide controls supersede the separate Build Guide page**: Character navigation is now **My Build** with only **Gear** and **My Build** tabs. Guide management lives directly in the profile selector for each game profile, backed by the existing `GuideStore` and profile documents with no data migration:
  - `Build guide` caption with a `24px` overflow button (`IconMore`) opens the manage menu: `Replace guide` and a danger-toned `Remove guide`.
  - Removing is a two-step **Confirm removal** action on the same menu item; cancelling or pressing `Escape` restores the original label.
  - Attach/Replace opens an inline saved-guide chooser (`GuideChoiceViewModel`) that lists other guides for the active profile and an `Import or paste a guide...` action. The import action opens the shared `GuideImportPanel` in a `BgPanelBrush` popup anchored to the right of the selector (`420px`, `ShadowPop`), so files, pasted notes, and guide naming remain available without a separate page.
  - `Switch profile` opens the existing profile menu (profile list, quick add game, manage profiles). On the narrow icon rail the selector collapses to its avatar and the header opens that profile menu directly.
  - Superseded guide-page editor, stage-preview, and comparison controls were removed; the shared `GuideImportPanel` remains the import surface inside the selector popup.
- **Answer source link**: Completed assistant replies show a subtle `AnswerSourceLink` row beneath the answer when a guide is attached (`IconBook` + clean guide name + `· <stage>` + `IconArrowUpRight`, `FsXs` `TextMutedBrush`, hover `AccentInkBrush`). The stage is resolved only from the guide section explicitly referenced by that turn's question or answer (for example `Act 5` matches the guide's `Act 5` heading); when no guide stage is referenced or matched, the stage is omitted and the player's live-context active stage is never stamped onto an unrelated answer. Labels are sanitized so raw `.md` paths, filenames, and URLs never appear in the UI. Clicking the link expands the sidebar profile selector and pulses its `DetailsAttentionRing` accent outline.
- **Keyboard and state handling**: `Escape` peels one layer at a time: import popup (including while focus is inside the `GuideImportPanel` popup window), guide chooser, manage menu/removal confirm, profile menu popup, then Companion sub-view/drawer layers, then the expanded selector. Profile switches reset chooser/menu state and reload the guide for that profile; existing builds, equipped gear, saved guides, and chat history remain untouched.

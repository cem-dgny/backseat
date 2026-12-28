# Backseat Game Packs

Game Packs let you add tailored coaching for any game in Backseat using plain text files (`pack.json` + `prompt.md`), with zero C# or JavaScript required.

See the two ready-to-import examples in this repo:
- [Baldur's Gate 3](../packs/examples/baldurs-gate-3/pack.json) (prompt + trusted sites + starter prompts + tips card)
- [Factorio](../packs/examples/factorio/pack.json) (all three declarative blocks: log watcher + clipboard matcher + live Companion cards)

---

## 1. Quickstart (2 Files, 2 Minutes)

Create a folder (or `.zip` archive with either flat files or a single root folder) containing `pack.json` and `prompt.md`:

```text
hades-2-pack/
  pack.json
  prompt.md
```

Minimal `pack.json` (UTF-8 without BOM):

```json
{
  "schemaVersion": 1,
  "id": "hades-2",
  "name": "Hades II",
  "version": "1.0.0",
  "author": "Your Name",
  "description": "Boons, weapon aspects, Arcana builds, and boss pattern coaching for Hades II.",
  "tags": ["roguelike", "action"],
  "gameAliases": ["Hades 2", "Hades II"],
  "minBackseatVersion": "0.1.0",
  "promptFile": "prompt.md",
  "whisperPrompt": "Hades 2, Melinoe, Boon, Arcana, Keepsake, Chronos, Olympus, Magick, Omega",
  "starterPrompts": [
    "Which boon should I pick from this screenshot?",
    "What Arcana cards fit my current weapon aspect?",
    "How do I dodge Chronos phase 2 attacks?"
  ],
  "trustedSites": [
    {
      "url": "https://hades.fandom.com/wiki/Hades_II",
      "label": "Hades II Wiki (boons, keepsakes, bosses)"
    }
  ],
  "capabilities": {
    "readsGameLog": false,
    "watchesClipboard": false
  }
}
```

Minimal `prompt.md`:

```markdown
# Hades II Copilot Profile

## Coaching Focus
You are a concise voice copilot for Hades II.
- Lead with the best boon, Arcana card, or dodge cue in 1 to 3 short spoken sentences.
- Name one concrete synergy with the player's current weapon aspect when visible.
```

### Importing a Pack

1. Open Backseat and go to **Settings -> Profiles -> Import Game Pack** (or click **Or import a Game Pack (.zip)** during Onboarding).
2. Choose either a `.zip` file or an unzipped pack folder.
3. Review the **Install Preview** card: pack info, capabilities checklist, and optional prompt preview.
4. Click **Install Pack**. Backseat creates a profile linked to the pack and switches to it cleanly.

---

## 2. How Packs Work with Backseat

- **Copy-on-install storage**: Backseat validates and stores the immutable upstream copy under `profiles/packs/<id>/` (alongside `.installed.json` metadata), then creates an editable player profile prompt at `profiles/<key>.md` and seeds `profiles/memory/<key>/RESOURCES.md` from `trustedSites`. You can freely customize your profile notes without modifying the installed pack.
- **Native Path of Exile 2 stays untouched**: Built-in PoE2 features (`Client.txt` tracking, Gear Locker, Gear Diff, PoB2 XML, Mobalytics import) remain completely separate and unaffected.
- **`SOUL.md` always wins**: Pack prompts are wrapped in `[GAME PACK RULES]` delimiters below `[SOUL]`. On persona, honesty, spoilers, read-only rules, and safety guardrails, `SOUL.md` always overrides pack prompts.
- **Clipboard auto-staging starts Off**: Even if a pack declares a `clipboardMatcher`, automatic clipboard staging is disabled by default (`clipboardAutoStageEnabled: false`). Players opt in explicitly on the Install Preview dialog or later in **Settings -> Profiles -> Edit**.

---

## 3. `pack.json` v1 Field Reference

All manifests use UTF-8 JSON (recommended without BOM; a leading UTF-8 BOM is stripped on import, and repository examples are kept BOM-free), with no comments and no trailing commas. Unknown properties inside security-sensitive blocks (`capabilities`, `logWatcher`, `clipboardMatcher`, `companionCards`, `trustedSites`) are rejected.

### 3.1 Top-Level Fields

| Field | Type | Required | Limits / Notes |
| --- | --- | --- | --- |
| `schemaVersion` | `int` | Yes | Must be `1`. |
| `id` | `string` | Yes | Lowercase slug `[a-z0-9][a-z0-9_-]{1,31}` (2 to 32 chars). Cannot be a Windows reserved device name (`con`, `prn`, `aux`, `nul`, `com1`..`com9`, `lpt1`..`lpt9`) or reserved built-in profile key (`poe2`, `general`, `souls`, `crpg`, `coop`). |
| `name` | `string` | Yes | 1 to 60 chars, single line. Default profile display name. |
| `version` | `string` | Yes | Strict SemVer `MAJOR.MINOR.PATCH` (optional `-prerelease`), max 32 chars. |
| `author` | `string` | Yes | 1 to 60 chars, single line. |
| `description` | `string` | Yes | 1 to 280 chars, single line. Shown in Install Preview and Settings. |
| `tags` | `string[]` | No | Max 8 unique tags, each 1 to 24 chars (`[a-z0-9-]`). |
| `gameAliases` | `string[]` | No | Max 10 alternate names, each 1 to 60 chars. |
| `minBackseatVersion` | `string` | No | SemVer string (defaults to `"0.1.0"`). Fails validation if higher than the running Backseat version. |
| `repository` | `string` | No | Public `https://` URL, max 256 chars. Passive display only. |
| `homepage` | `string` | No | Public `https://` URL, max 256 chars. Passive display only. |
| `license` | `string` | No | Short SPDX label (e.g. `"MIT"`), max 32 chars. |
| `icon` | `string` | No | Allowlisted vector icon key (defaults to `"IconSpark"`). See list below. |
| `promptFile` | `string` | No | Relative path inside pack (defaults to `"prompt.md"`). Forward slashes only, `.md` or `.txt`, max 64 KB. |
| `whisperPrompt` | `string` | No | Max 600 chars, single line. Comma-separated terms to improve local Whisper speech recognition. |
| `starterPrompts` | `string[]` | No | 0 to 4 prompts, each 4 to 120 chars, single line. Shown as clickable chips on the empty Live screen. |
| `trustedSites` | `object[]` | No | 0 to 12 entries: `{ "url": "https://...", "label": "..." }` (label 1 to 120 chars). Seeded into `RESOURCES.md`. |
| `buildGuideHint` | `string` | No | Max 200 chars, single line. Validated and stored on the manifest in Phase 1 (reserved for future Guides empty-state UI rendering; not yet rendered in Guides UI in Phase 1). |
| `capabilities` | `object` | Yes | `{ "readsGameLog": bool, "watchesClipboard": bool }`. Must match whether `logWatcher` and `clipboardMatcher` are present. |
| `logWatcher` | `object` | No | Declarative read-only game log tailer (LEGO Block 1). |
| `clipboardMatcher` | `object` | No | Declarative clipboard pattern matcher (LEGO Block 2). |
| `companionCards` | `object[]` | No | 0 to 4 native WPF Companion panel cards (LEGO Block 3). |
| `registry` | `object` | No | Reserved for Phase 2 gallery metadata (`registryId`, `downloadUrl`, `sha256`, strings up to 256 chars). Ignored at runtime in Phase 1. |
| `scripts` | `object` | No | Reserved for Phase 3. Explicitly rejected in Phase 1 with a clear message. |

### Allowlisted `icon` Keys
`IconActivity`, `IconBook`, `IconClipboard`, `IconCpu`, `IconGamepad`, `IconInfo`, `IconLayers`, `IconPin`, `IconShield`, `IconSpark`, `IconSwords`.

### Allowlisted `tone` Values (for Companion Card Rows)
`default`, `muted`, `accent`, `ready`, `warning`, `error`.

---

### 3.2 LEGO Block 1: `logWatcher` (Read-Only Game Log Tailer)

Tails a game's text log incrementally with shared read access (`FileShare.ReadWrite | FileShare.Delete`), rotation detection, and bounded 64 KB line buffers.

- **Fields**: `displayName` (max 60 chars), `encoding` (`"utf-8"`), `tailBytes` (1024 to 1,048,576; default 262,144), `pollIntervalSeconds` (0.25 to 60.0; default 2.0), `candidatePaths` (1 to 8 entries), `stateSchema` (up to 24 fields), `rules` (up to 24 rules), `contextSummary` (`header` up to 60 chars, `fields` up to 8 entries).
- **Allowlisted `candidatePaths` roots** (forward slashes only, no `..`, no wildcards, no drive letters, no symlinks/reparse points):
  - `%LOCALAPPDATA%/...`
  - `%APPDATA%/...`
  - `%USERPROFILE%/...`
  - `%DOCUMENTS%/...`
  - `%SAVEDGAMES%/...`
  - `%PROGRAMDATA%/...`
  - `{STEAM_COMMON}/...` (expands across Steam's `libraryfolders.vdf` libraries into `steamapps/common/...`)
- **Allowlisted log file extensions**: `.log`, `.txt`, `.json`, `.jsonl`, `.csv`.
- **State field types (`stateSchema`)**:
  - `string` (trimmed, control chars stripped, redacted, capped at 120 chars)
  - `int` (invariant integer)
  - `bool` (`"true"` or `"false"`)
  - `counter` (increments by 1 on match, or resets to 0 when the rule sets `"reset": true`)
  - `recentList` (FIFO of last 5 strings, each capped at 100 chars, joined with `" | "`)
- **Rules & regex safety**:
  - Max 24 rules, max 256-char pattern, max 6 capture groups per rule.
  - Substitutions in `sets` support `$1` through `$6` capture placeholders only.
  - Every regex runs with `RegexOptions.CultureInvariant` (plus optional `ignoreCase: true`) and a mandatory **100 ms match timeout**.
  - Each poll has a **50 ms total budget**. If a rule times out 3 consecutive times, it is disabled for the session without crashing the poller.
  - `contextSummary` formats a single-line sanitized `[LIVE GAME STATE]` summary (max 400 chars) injected into LLM turns.

---

### 3.3 LEGO Block 2: `clipboardMatcher` (Clipboard Auto-Staging)

Matches copied game strings (blueprints, deck codes, item tooltips) and stages them into Backseat's composer bar for your next `F8`/`F9`/typed question.

- **Fields**: `displayName` (max 60 chars), `maxBytes` (1 to 16,384; hard-capped at 16 KB), `rules` (1 to 12 rules).
- **Fast pre-filters** (evaluated before regex so everyday clipboard copies cost near zero CPU):
  - `startsWith` (max 64 chars)
  - `containsAll` (up to 6 required substrings, each max 64 chars)
  - `minLength` (0 to 16,384) and `maxLength` (1 to 16,384)
- **Regex & templates**:
  - `pattern` (required, max 256 chars, max 6 capture groups, 100 ms timeout, 3-timeout circuit breaker).
  - `labelTemplate` and `detailTemplate` (max 120 chars in manifest, sanitized and truncated to 60 chars at runtime) support:
    - `$1` through `$6` regex capture groups
    - `{length}` (character count of the matched clipboard text)
    - `{lines}` (integer line count of the matched clipboard text)
  - `llmPrefix` (optional, max 80 chars, single line, no reserved Backseat tags) prepends a clean tag when drained into the LLM prompt.
- **Privacy**: Rejected clipboard contents are never logged or stored.

---

### 3.4 LEGO Block 3: `companionCards` (Native WPF Status Cards)

Packs declare structured cards instead of raw XAML or HTML. Backseat renders them natively using `Tokens.xaml` and `Icons.xaml`, so every card automatically matches both **Carbon & Cobalt** and **Obsidian Azure** themes.

- **Limits**: Up to 4 cards per pack; up to 8 `rows` or `items` per card.
- **Supported `layout` values**:
  - `statusRow`: compact overview status row inside `Live context`.
  - `keyValueGrid`: grouped label/value rows (`rows` required, at least 1 row).
  - `bulletList`: static tips or reference list (`items` required, at least 1 item).
- **Supported `bind` keys** (used in `rows[].bind` and `{bind|Fallback}` inside `overviewSubtitleTemplate`):
  - `state.<key>` (must match a key declared in `logWatcher.stateSchema`)
  - `state.connected`
  - `clipboard.lastLabel`, `clipboard.lastDetail`, `clipboard.stagedCount`
  - `pack.name`, `pack.version`, `profile.displayName`
- **Template syntax**: `{bind.key|Fallback text}` (single-pass lookup, no nesting).

---

## 4. Security Limits & Author Checklist

Before sharing a Game Pack, verify it passes every Phase 1 rule:

- **Archive & file caps**:
  - Max **16** files total.
  - Max **256 KB** total uncompressed bytes across the entire pack.
  - Max **64 KB** for `pack.json`, max **64 KB** for `prompt.md`, max **32 KB** for any auxiliary `.md`/`.txt` doc.
  - Only `.json`, `.md`, and `.txt` files are allowed (no executables, scripts, images, SVGs, or symlinks).
  - Valid UTF-8 (recommended without BOM; a leading UTF-8 BOM is stripped on import, and repository examples are kept BOM-free); no Zip Slip (`..`), drive letters, or Windows reserved filenames.
- **Content hygiene**:
  - Zero `U+2014` em dashes in `pack.json` or `prompt.md`.
  - No secrets or API keys (`sk-`, `AIza`, `ghp_`, `bearer `, `api_key=`, etc.).
  - No reserved Backseat prompt tags (`[SOUL`, `[BACKSEAT`, `[SYSTEM INSTRUCTIONS`, `[GAME PACK RULES`, `<<<`, `>>>`, etc.) or prompt-override headers (`ignore all previous`, `system:`, `developer:`).
  - All URLs (`trustedSites`, `homepage`, `repository`) must be public `https://` URLs (no `http://`, `file://`, `localhost`, loopback, RFC1918 private IPs, or embedded credentials).
- **Read-only guarantee**: Packs are pure data and never read game memory, inject DLLs, draw overlays, or automate gameplay.

---

## 5. What's Next (Phases 2 & 3)

`schemaVersion: 1` is designed to stay backwards-compatible as Game Packs grow:

- **Phase 2 (1-Click Gallery)**: The reserved `registry` block prepares packs for a curated GitHub `registry.json` catalog with SHA-256 verification before passing archives into the same Install Preview flow.
- **Phase 3 (Sandboxed JS Parsers)**: The reserved `scripts` block will enable optional sandboxed `Jint` JavaScript parsers for complex item or log formats. In Phase 1, manifests containing `scripts` are rejected cleanly with an actionable message.

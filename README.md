# backseat (game-copilot)

Lightweight, headless Windows push-to-talk voice-and-vision gaming copilot. No overlays, no avatars, no continuous video streaming, and no separate API keys.

- **Local CUDA STT**: `faster-whisper` (`ctranslate2` `int8`) on the GPU
- **Local streaming TTS**: `Kokoro-82M` (`KokoroSharp` on CUDA 13 or CPU) with optional CPU-only **Kyutai Pocket TTS** and **Supertonic 3** (ONNX, 44.1 kHz, 31 languages, native speed control), streaming PCM chunks with sentence chunking and instant barge-in
- **Warm subscription CLI backend**: a persistent `agy` (`stream-json`) chat session, recycled automatically after `max_turns` turns or `idle_reset_seconds` of silence
- **Multi-provider subscription CLIs**: set `[llm] provider` to `agy` (default), `claude`, `codex`, or `omp`; each drives its signed-in subscription CLI with no API keys, per-provider session workdirs, and live switching from **Settings -> AI & Model** or **Live Companion -> Session & Model**
- **Friendly First-Run Setup Wizard & optional API keys**: brand-new players get a calm three-path setup screen (1-click **Sign in with ChatGPT** for Plus, Pro, Team, or Enterprise plans, an optional free Gemini / OpenAI / OpenRouter API key stored only in Windows Credential Manager, or auto-detect of an existing `agy`, `claude`, `codex`, or `omp` install). Existing users with any installed CLI or saved API key skip it automatically, and it can be reopened anytime from **Settings -> AI & Model -> Run setup wizard**
- **Per-game profiles & one-step Quick Add Game**: editable Markdown prompts in `profiles/*.md`, switchable in game. **General Gaming** (`general`) runs as a stateless drop-in mode with no saved memory; type any game name (for example `Elden Ring` or `Factorio`) in the General Gaming welcome card, the sidebar Profile Switcher, or the stateless Companion Memory panel to create and switch to a named game profile with per-game Memory and tailored coaching in one step, or use **Settings -> Games & Profiles** to create from templates, duplicate, edit, and safely delete profiles
- **Stage-aware Build Guide**: **Live Companion -> Build Guide** maps the live `Client.txt` zone and area level to the active profile's stage headings and shows a `Current · Act 2` pill, stage highlights, and `Up next: ...`, keeping the existing highlights as fallback
- **Staged gear diff card**: stage an equippable PoE2 item with `Ctrl+F10` to compare it against your equipped slot with `Compare`, stat deltas, added/removed mods, `Save to Gear`, and `Dismiss`
- **Voice gear saves & swap slots**: hold `F9` (Talk + Screenshot) over an item tooltip or ask with `F8` (Talk) after staging a copied item with `Ctrl+C` and say "I just equipped this wand". PoE2 `Weapon Swap` and `Offhand Swap` slots cover Weapon Set 2
- **Persistent Character Memory**: Gear, skills and gems, passives by weapon set, and Build Guide for PoE2 profiles; legacy generic Loadout data stays stored in `profiles/<key>_character.json` while Character hides from the rail on generic profiles. Voice and UI edits appear as Live confirmation chips with one-click Undo
- **Batch K Orca-style workspace**: a compact rail with Live, Character (hidden on generic profiles), and Settings; a resizable Live Companion panel (default `320px`, range `260px` to `520px`, persisted in `.backseat-ui-state.json`) that turns into an overlay drawer on narrow windows and holds drill-in views for Session & Model, Path of Exile 2, Build Guide, Equipped Gear, Memory, and Session Handoff; a grouped Settings overview with drill-in sub-pages for AI & Model, Soul, Voice & Audio, Hotkeys, Games & Profiles, and System & Health; and STT/TTS CPU/CUDA device selectors under Voice & Audio -> Advanced
- **Global Soul & per-game two-tier Memory**: owner-controlled `SOUL.md` next to `config.toml` defines Backseat's voice, honesty rules, spoiler posture, and hard guardrails, is read-only to the bot, and hot-injects into warm sessions when edited; edit it under **Settings -> Soul**. Every profile keeps a dated Tier 1 `profiles/memory/<safe-key>/MEMORY.md` index plus on-demand Tier 2 `<topic>.md` notes and `journal/YYYY-MM.md` milestones, written through `backseat-mem` or the inline `<backseat-mem>` side-channel with Undo, and browsable under **Live Companion -> Memory**. Live game state (`Client.txt`, `Ctrl+C` staged items, Gear Diff, parked PoB2 service) stays out of `MEMORY.md`
- **Spoken progress auto-save & adaptive interview**: clear spoken milestones (skill upgrades, bosses, quests, concrete goals) save quietly through the inline `<backseat-mem>` side-channel (stripped before UI and TTS, routed through guardrails) as one delta with a confirmation chip and Undo; an optional 3 to 4 question per-game interview writes plain-English preferences into `MEMORY.md`, and compaction can graduate up to 5 durable facts plus 5 dated milestones in the same single JSON reply while `handoff.md` stays the immediate continuation bridge
- **Automatic memory capture & memory MCP (Batch L)**: an inline `<backseat-mem>` side-channel appends structured ops at the end of a reply and is stripped before UI and TTS rendering, routed through `MemoryGuardrails` with one-click Undo and zero extra tool round-trips; a loopback Streamable HTTP `/mcp` endpoint on the local memory server exposes 8 typed tools (`backseat_memory_list`, `backseat_memory_read`, `backseat_memory_search`, `backseat_memory_history`, `backseat_character_show`, `backseat_memory_apply`, `backseat_memory_undo`, `backseat_session_compact`) with zero extra stdio processes; `claude` uses `--strict-mcp-config`, `omp` uses `--only-mcp=backseat`, and `codex` uses `--ignore-user-config`
- **Session Compaction**: automatic turn/idle compaction (plus **Compact now** in **Settings -> AI & Model -> Advanced -> Session limits & compaction**, the optional compact hotkey, and voice "compact the chat") summarizes live context into a handoff, pre-warms a fresh session, and keeps the endless chat fast
- **Typed chat composer & smart paste**: type multi-line questions in the Live view, press `Enter` to send, and use `Ctrl+V` to auto-stage copied PoE2 items or clipboard images (plain text pastes at the caret). The **Speak typed replies** toggle chooses whether answers are read aloud
- **Formatted chat replies & per-turn actions**: Markdown replies render with headings, lists, code blocks, tables, and rules; hover or tab to per-turn **Copy**, **Replay**, and **Stop speaking** actions
- **One endless chat per game profile**: turns save to per-profile JSONL files under `profiles/.backseat-sessions/`; startup and profile switches restore the latest active chat behind a quiet `"Earlier in this chat"` divider while the fresh `agy` session starts at `0 / 20` turns, and automatic background compaction keeps the chat fast and inside the context window
- **Voice picker, live preview & mute**: Settings offers a **Voice engine** table for `Kokoro-82M`, `Kyutai Pocket TTS`, or `Supertonic 3` (live switch without restart, each engine keeps its own saved voice), lists that engine's voices with friendly labels, previews the unsaved engine/voice/speed with **Test voice**, and toggles spoken replies with **Mute voice replies**; mute also lives on the StatusDock and tray menu
- **Drag-and-drop images & lightbox**: drop PNG, JPG, BMP, or WebP files (up to 25 MB each) onto the Live view to stage them, and click staged or sent images to open an in-window lightbox with zoom, **Save as...** PNG, and `Escape`/backdrop close
- **Window and layout persistence**: bounds, maximized state, Companion visibility and width, and active profile persist in `.backseat-ui-state.json` and clamp onto the active monitor on restart; `--profile` always overrides the restored profile
- **Tap-to-talk with Silero VAD auto-stop**: set `[audio] recording_mode = "tap_silence"` to tap `F9` (Talk + Screenshot) to start, pause to auto-send, or tap again to finish; Silero VAD is the default speech detector with automatic RMS fallback
- **Continuous Conversation Mode**: press `F8` once to toggle hands-free back-and-forth talk on the existing Silero VAD / RMS capture pipeline (1400 ms thinking-pause floor, 250 ms echo cooldown after TTS, 60 s idle auto-exit); `Ctrl+Shift+X` interrupts a reply and keeps talking, `F8` or mute hangs up, and the `Mic live` pill plus tray item show and toggle it
- **Context window usage meter**: the Live header and **Live Companion -> Session & Model** show live token usage against the model context window
- **Native system tray & custom icon**: optional `minimize_to_tray` and `close_to_tray` flags add a dark tray icon with a Show/Hide, Profile, Start/End Conversation, Stop Speaking, Mute/Unmute voice, and Exit menu
- **In-app testers**: Settings checks live microphone level, plays the confirmation chime on the selected output, previews the draft voice, and opens the hotkey diagnostics window
- **`backseat-mem` CLI**: inspect, apply, validate, undo, view history, and request session compaction from a terminal
- **Path of Exile 2 extras**: an equipped-gear locker filled from `Ctrl+C` item text or voice, live game state read from `Client.txt`, and opt-in auto-staging of copied items. Path of Building 2 XML and share-code sync is parked and hidden by default; its parser and service stay compiled behind a dependency seam for a later batch

## .NET 10 + Pure WPF Desktop App

The shipped native Windows desktop app lives in `dotnet/Backseat.sln`. It is a pure WPF + XAML application on .NET 10 with in-process CUDA speech and no Python, Node, or WebView2 runtime requirement.

**Run with Visual Studio F5**

1. Install the .NET 10 SDK and the .NET desktop development workload (Visual Studio 2022 17.14+ or newer).
2. Open `dotnet/Backseat.sln`, select `Backseat.App` as the startup project, and press **F5**. Logs go to `%LOCALAPPDATA%\game-copilot\logs\backseat.log`.
3. Or from a terminal in the repository root:

```powershell
dotnet run --project dotnet/src/Backseat.App
```

**CLI flags**

```powershell
Backseat.App.exe --config <path>          # load a specific config.toml
Backseat.App.exe --profile <name>         # start on a [profiles.<name>] key
Backseat.App.exe --test-hotkeys [seconds] # hotkey VK diagnostics (default 10 s)
Backseat.App.exe --list-devices           # list audio input and output devices
Backseat.App.exe --version                # print application version
Backseat.App.exe --help                   # print usage and exit
```

When launched from a terminal, `--help`, `--version`, `--list-devices`, and invalid-argument errors print plain text to that console. From Explorer (no attached console), they fall back to message dialogs. In a Debug build the executable is at `dotnet/src/Backseat.App/bin/Debug/net10.0-windows/Backseat.App.exe`.

### First-Run Setup Wizard & AI Providers

On a fresh PC with no installed coding assistant and no saved API key, Backseat opens a calm **First-Run Setup Wizard** over the main window while voice models prepare in the background. Existing users who already have `agy`, `claude`, `codex`, `omp`, or a saved API key never see the wizard and boot straight into Live. The wizard can be reopened at any time from **Settings -> AI & Model -> Run setup wizard**.

Pick whichever option fits you (and change it later in **Settings -> AI & Model**):

1. **Sign in with ChatGPT (Plus, Pro, Team, or Enterprise):** Backseat downloads OpenAI's official standalone Codex helper (`codex.exe`, about 133 MB) into `%LOCALAPPDATA%\game-copilot\runtimes\codex\`, verifies its exact byte length and SHA-256 checksum before running it, and opens your browser to sign in with ChatGPT. Backseat never sees, reads, or stores your password or OpenAI auth tokens, makes no global `PATH` edits, and never needs admin rights. Free ChatGPT accounts are not supported by OpenAI's Codex backend, and Team or Enterprise workspaces need admin permission for Codex; when that happens the wizard explains it in plain English and points you to the free Gemini API key option. If a VPN or firewall blocks the browser redirect, use the one-time code sign-in instead.
2. **Use an optional API key (free Gemini tier or paid OpenAI / OpenRouter):** Paste a key into the single box and click **Test & Connect**. Keys are stored exclusively in **Windows Credential Manager**, never in `config.toml`, `.backseat-ui-state.json`, `MEMORY.md`, `SOUL.md`, chat logs, or diagnostics, and logs automatically redact any accidental key text. A free Google AI Studio Gemini key has daily and per-minute limits that vary by model and reset at midnight Pacific Time, and Google's unpaid tier may review inputs to improve its models; the wizard shows this note beside the direct link to get a key. **Google Search grounding** is off by default because it needs a billed Google AI Studio project on newer Gemini keys; enable it under **Settings -> AI & Model** only if you have billing attached. OpenAI and OpenRouter keys work the same way, with an optional custom API base URL for compatible gateways.
3. **Already have a coding assistant installed?** One click auto-detects existing Antigravity (`agy`), Claude Code (`claude`), Codex (`codex`, including the app-managed one), or Oh My Pi (`omp`) installs and connects the one you choose.

Every path supports **Skip for now**, and any connected provider can be switched live from **Settings -> AI & Model** or the Companion **Provider** selector without restarting Backseat. If a selected API provider has no saved key at startup, Backseat still opens to Live with a recoverable hint pointing to **Settings -> AI & Model** or the setup wizard.

### Portable Windows Release

Build a portable Windows x64 release (staged folder plus zip) with `scripts/publish-dotnet.ps1`:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/publish-dotnet.ps1
powershell -ExecutionPolicy Bypass -File scripts/publish-dotnet.ps1 -SkipVerify -SelfContained:$false
```

The script runs `scripts/verify-dotnet.ps1` unless you pass `-SkipVerify`, publishes `Backseat.App` and `backseat-mem` into `dist/Backseat-win-x64/`, bundles `config.example.toml`, `README.md`, `USER_MANUAL.md`, `profiles/poe2.md`, `profiles/general.md`, and `Assets/Backseat.ico`, and writes `dist/Backseat-<version>-win-x64.zip`. It prints the staged folder, archive path, file count, staged and zip sizes, SHA256 checksum, and build mode; verify the checksum with `Get-FileHash dist/Backseat-<version>-win-x64.zip -Algorithm SHA256`. The default self-contained build needs no .NET runtime on the target PC; `-SelfContained:$false` produces a smaller framework-dependent zip that requires the .NET 10 Desktop Runtime. The zip never contains your `config.toml` or user profile data (`profiles/*_gear.md`, character files, handoffs, or history).

First run from the extracted zip: `config.example.toml` is copied to `config.toml` when `config.toml` is missing, CUDA 13 DLLs are resolved from the app folder, `CUDA_PATH`, or `PATH`, and a missing cuDNN 9.29.0.40 is downloaded into `%LOCALAPPDATA%\game-copilot\runtime\cudnn9-cuda13`. When STT and TTS are both set to `cpu`, startup skips CUDA discovery and cuDNN setup entirely, and when `tts.device = "cpu"` or a CPU-only TTS engine (`pocket_tts` or `supertonic`) is selected the app skips cuDNN 9 installation and registration. Whisper, Kokoro, Pocket TTS, and Supertonic 3 caches live under `%LOCALAPPDATA%\game-copilot\models\whisper`, `%LOCALAPPDATA%\game-copilot\models\kokoro`, `%LOCALAPPDATA%\game-copilot\models\pocket-tts\english_2026-04`, and `%LOCALAPPDATA%\game-copilot\models\supertonic-3`. The default `agy` provider must be on `PATH` and signed in to your subscription; for another subscription provider, install and sign in to `claude`, `codex`, or `omp` instead, or use the First-Run Setup Wizard to install the managed Codex helper or save an optional Gemini, OpenAI, or OpenRouter API key. The publish script warns when `agy` is missing.

### Multi-provider subscription CLIs, optional API keys, and live switching

Set `[llm] provider` to `agy` (default), `claude`, `codex`, or `omp` in `config.toml`, or pick a provider from the Settings **Provider** dropdown. No API keys or provider-specific binary path keys are required for subscription CLIs, and Backseat never edits global tool configs: install and sign in to the subscription CLI you want (`agy`, `claude`, `codex`, or `omp`), and Backseat resolves it from `PATH` and common install folders. `agy` keeps its existing shared session workdir; `claude`, `codex`, and `omp` use isolated session workdirs under the app session folder with the same local memory tools and workspace confinement. Write guards use each provider's verified CLI flags: `agy` `permissions.deny` via `--settings`, `claude` `--tools Read,Bash,WebSearch --disallowedTools Write,Edit,NotebookEdit`, `omp` `--no-tools --tools read,bash,grep,glob,web_search`, and `codex` `--sandbox read-only --ignore-user-config`. For `codex`, Backseat resolves the app-managed `%LOCALAPPDATA%\game-copilot\runtimes\codex\codex.exe` first (so installing Codex during setup works immediately without restarting or editing `PATH`), then falls back to a system install.

You can also choose `gemini`, `openai`, or `openrouter` in the same **Provider** dropdown (or `[llm] provider`). These optional HTTP API providers talk directly to the provider's REST API with no extra packages or local shell tools: Google Gemini uses `x-goog-api-key`, OpenAI and OpenRouter use `Authorization: Bearer`, and OpenRouter adds the `https://github.com/cem-dgny/backseat` attribution header. Keys live only in Windows Credential Manager and are managed under **Settings -> AI & Model** (**Save**, **Clear**, **Test connection**). Google Search grounding (`[llm] gemini_search_grounding`, off by default) is available for billed Google AI Studio projects; on unpaid Gemini keys grounding returns a quota error, so it stays off unless you enable it. An optional `[llm] api_base_url` override supports `https://` or loopback `http://` OpenAI-compatible gateways. HTTP API providers read `SOUL.md`, `MEMORY.md`, `RESOURCES.md`, and your profile prompt on every start or compaction, emit the same `<backseat-mem>` automatic memory capture side-channel, and support compaction with zero local shell tools. Switching between CLI and HTTP API providers, toggling Gemini Search grounding, and changing `api_base_url` all apply live with zero restart and no Restart Required banner; if a provider switch fails, provider, model, effort, and API base URL roll back to the previous values and the old backend keeps working.

Settings shows an availability badge (`Installed` or `Not found on PATH`) for the selected subscription CLI, and the Companion Panel includes a compact **Provider** quick switcher. Switching mid-session starts the new provider backend before closing the old one; if the CLI is missing or fails to start, provider, model, and effort roll back to the previous values and the old provider keeps working.

### Live model and reasoning effort switching

Pick a model from the active provider's **Model** preset list in Settings -> AI & Model (or type a custom ID) and set **Reasoning effort** to `Model default`, `none`, `low`, `medium`, `high`, `xhigh`, or `max`. **Live Companion -> Session & Model** also has compact Provider, Model, and Reasoning effort selectors for switching mid-session. Changes apply live without restarting Backseat: the warm provider backend is recycled with the new model and effort, the Live header subtitle and context window meter retarget immediately, and the next turn starts a fresh provider CLI conversation while memory, handoff, visible transcript, and staged items stay in place. Saving provider, model, or effort changes in Settings returns no Restart Required banner.

### Startup warmup checklist

While Backseat starts, the Starting card shows five ordered steps: `Checking CUDA runtime & cuDNN`, `Watching Client.txt`, `Loading Whisper STT`, `Loading Kokoro TTS` (or `Loading Kyutai Pocket TTS` when `tts.engine = "pocket_tts"`, or `Loading Supertonic 3` when `tts.engine = "supertonic"`), and `Warming agy session` (or `Warming <provider> session` for non-default providers). Each row shows `Waiting`, `Loading`, a live download percentage (for example `42%`) while cuDNN 9 or speech models download on first run, `Ready` when done, or `Error` when a step fails. The checklist clears when Backseat reaches `Ready`. With both STT and TTS set to `cpu`, or with Pocket TTS or Supertonic 3 selected for TTS, CUDA discovery and cuDNN setup are skipped; with `tts.device = "cpu"`, cuDNN 9 is never installed or registered.

**Native CUDA 13 speech**

- **STT**: `Whisper.net` `1.9.1` CUDA runtime with the `large-v3-turbo-q5_0` GGML model, cached under `%LOCALAPPDATA%\game-copilot\models\whisper`.
- **TTS (Kokoro)**: `KokoroSharp` `0.8.5` with `Microsoft.ML.OnnxRuntime.Gpu` `1.32.0` (CUDA 13), reusing `kokoro-v1.0.onnx` and the Kokoro voices cache under `%LOCALAPPDATA%\game-copilot\models\kokoro`. Kokoro remains the default engine.
- **TTS (Kyutai Pocket TTS)**: optional local CPU engine selectable in **Settings -> Voice & Audio** (`[tts] engine = "pocket_tts"`). Downloads ~132 MB of INT8 ONNX weights plus ~6 MB per voice on demand into `%LOCALAPPDATA%\game-copilot\models\pocket-tts\english_2026-04` (nothing downloads while Kokoro is selected). Runs 100% on CPU with 0 MB GPU VRAM, ~250-350 MB RAM, English-only, 10 built-in public voices (`[tts] pocket_voice`, default `alba`), and streams the first PCM chunk in ~200-350 ms. Switching engines applies live without restart. The speed slider applies to Kokoro and Supertonic 3 only. Weights derived from Kyutai Pocket TTS and KevinAHM/pocket-tts-onnx under CC BY 4.0; built-in voices come from Alba MacKenna, Unmute Voice Donation (CC0 1.0), and CSTR VCTK (CC BY 4.0). Kyutai's prohibited-use policy applies: do not use the voice for non-consensual impersonation or unlawful or deceptive purposes.
- **TTS (Supertonic 3)**: optional local CPU engine selectable in **Settings -> Voice & Audio** (`[tts] engine = "supertonic"`). Runs 100% on CPU with 0 MB GPU VRAM, roughly 550-750 MB peak RAM, a hard 4-thread cap, and 44.1 kHz mono float32 output (resampled seamlessly by `WasapiPlayer`). Supports 31 languages plus `na` (`[tts] supertonic_lang`, default `"en"`), expressive tags (`<laugh>`, `<breath>`, `<sigh>`), native speed control (`[tts] speed`, default `1.08`, range `0.5` to `2.0`), and configurable denoising steps (`[tts] supertonic_steps`, default `5`; `8` Balanced and `10` High quality are also offered, valid range `3` to `20`). Ships 10 built-in voices (`M1` to `M5` male, `F1` to `F5` female; `[tts] supertonic_voice`, default `F1`). On first use it downloads ~398.7 MB on demand into `%LOCALAPPDATA%\game-copilot\models\supertonic-3`: ~398.4 MB of FP32 ONNX core files plus the `LICENSE` file and the ~0.29 MB selected voice style JSON, each verified by exact byte length and SHA-256; nothing downloads while another engine is selected and weights are never bundled in the repository or release zip. Switching engines applies live without restart, disposes the inactive engine to reclaim RAM, and preserves each engine's saved voice. Startup reports `Loading Supertonic 3` with non-fatal recovery if models are missing. Attribution: weights and voice styles are from **Supertone Inc.** (`Supertone/supertonic-3`, archived upstream `supertone-inc/supertonic`), released under the **BigScience OpenRAIL-M** license (copyright 2026 Supertone Inc.; code examples are MIT). The cached `LICENSE` copy beside the ONNX files carries the full OpenRAIL-M terms and Attachment A use-based restrictions, which include no unlawful use, no non-consensual impersonation or deepfakes, no harmful misinformation, no defamation or harassment, and no fully automated legal or medical decisions; do not remove or circumvent those restrictions.
- **CUDA runtime**: requires the CUDA 13 runtime DLLs (`cudart64_13.dll`, `cublas64_13.dll`, `cublasLt64_13.dll`) from a CUDA 13.x install. When cuDNN 9 is missing and TTS is set to `cuda`, the app automatically downloads NVIDIA's public cuDNN 9.29.0.40 CUDA 13 redistributable into `%LOCALAPPDATA%\game-copilot\runtime\cudnn9-cuda13`. Selecting `CPU` for STT and TTS under **Settings -> Voice & Audio -> Advanced** skips CUDA discovery entirely; selecting `CPU` for TTS skips cuDNN 9 setup.
- **Fallback**: each engine falls back to CPU when CUDA cannot initialize and reports the active device in the Settings engine rows and logs.
- **Silero VAD**: tap-to-talk defaults to a local CPU-only Silero VAD v5 ONNX model (`silero_vad.onnx`) cached under `%LOCALAPPDATA%\game-copilot\models\vad`. It downloads automatically (~2 MB, SHA256-verified) on first tap+VAD startup or when VAD is selected in Settings; hold mode and RMS mode never download it.

**Shared data, side by side with Python**

The .NET app operates in place on the same `config.toml` and `profiles/` folder as the Python checkout (prompts, guides, gear, character memory, handoffs, and history). Use either runtime against the same repository and switch between them; both preserve the existing file formats. The .NET app adds gitignored `SOUL.md` next to `config.toml` and two-tier memory under `profiles/memory/<safe-key>/` without changing `config.toml` keys or `profiles/<key>.md` formats.

## Python Quick Start (Legacy / Reference)

```powershell
uv sync
uv run backseat --list-devices
uv run backseat-ui              # Windows desktop companion window for a 2nd monitor
uv run backseat                 # headless terminal mode
uv run backseat --profile general
```

`game-copilot` is the same program under its old name (`uv run game-copilot`).

| Option | Meaning |
| --- | --- |
| `--ui` | Open the native Windows desktop companion UI (`backseat-ui` is a shortcut) |
| `--no-window` | With `--ui`, start only the local loopback UI server without opening the desktop window |
| `--ui-port <port>` | With `--ui`, bind the loopback UI server to a fixed port (`0` = auto) |
| `--config <path>` | Config file to load (default `config.toml`) |
| `--profile <name>` | Start with this profile instead of `[profiles] active`; the name must be a `[profiles.<name>]` key, otherwise the program lists the valid names and exits with code 2 |
| `--list-devices` | Print audio input and output devices and exit |

On first run, `config.example.toml` is copied to `config.toml`, and the Kokoro v1.0 ONNX voice files are downloaded to `%LOCALAPPDATA%\game-copilot\models\kokoro`.

## Hotkeys

| Key | Action |
| --- | --- |
| `F8` | Talk: toggle Continuous Conversation Mode (hands-free back-and-forth talk); staged clipboard items and screenshots attach to the next spoken turn automatically |
| `F9` (hold) | Talk + Screenshot: ask by voice with a screenshot of the active monitor, plus any staged screenshots and staged clipboard items |
| `Ctrl+F9` | Stage a screenshot for the next `F8` or `F9` question |
| `Ctrl+F10` | Stage the current clipboard (for example a PoE2 `Ctrl+C` item) for the next `F8` or `F9` question |
| `Ctrl+Shift+P` | Switch to the next game profile (fresh LLM session, spoken confirmation) |
| `Ctrl+Shift+R` | Clear chat: clear the current chat history and start fresh context for the current profile, handoff archived, staged items dropped |
| `Ctrl+Shift+G` | Save the `Ctrl+C` item on the clipboard as equipped gear (PoE2) |
| `Ctrl+Shift+X` | Stop speaking (pressing any push-to-talk key also interrupts; during conversation mode it interrupts the reply and re-arms the mic) |

All bindings live in `[hotkeys]` in `config.toml`. `conversation` defaults to `F8` for Talk and `ptt_vision` defaults to `F9` for Talk + Screenshot. `ptt_clipboard` (**Voice + Clipboard**, an optional live clipboard grab for power users) is **unbound by default** (`""`); F8 and F9 already attach staged clipboard items automatically without reading unstaged clipboard text. Bind `ptt_clipboard` under **Settings -> Hotkeys -> More hotkeys**; existing configs that already set `ptt_clipboard = "F10"` keep working and display cleanly, and clearing it saves as empty. `ptt_voice_only` adds an optional voice-only push-to-talk key and is also **unbound by default** (`""`); bind it under **More hotkeys**. In the same **More hotkeys** group, `reset_memory` appears as **Clear chat** (`Ctrl+Shift+R` by default), and `compact_session` adds an optional **Compact chat** hotkey (unbound by default). Leave a binding empty to disable it. Existing `config.toml` files that explicitly bind `ptt_voice_only = "F8"` without a `conversation` key upgrade safely: `conversation` defaults to `""` with a warning until you rebind it in Settings. Holding `Shift`, `Ctrl` or `Alt` for in-game actions never blocks or ends a push-to-talk; a modifier only takes over when it completes a configured chord such as `Ctrl+F9`.

Short audio cues mark the start and end of recording, each staged item, profile switches, memory resets, saved gear, and errors. Turn them off or change their volume with `chimes_enabled` and `chimes_volume` in `[audio]`.

### Controller Hotkeys (Opt-In, Passive XInput)

Game controller hotkeys are opt-in and off by default (`[controller_hotkeys] enabled = false`), so keyboard and mouse users incur zero threads and zero polling overhead. Turn them on under **Settings -> Hotkeys -> Controller** to bind passive XInput gamepad triggers (`xinput1_4.dll`, with `xinput9_1_0.dll` fallback):

- **Strictly read-only**: Backseat uses passive polling only (`XInputGetState` at up to 60 Hz for connected slots and 1 Hz backoff for empty slots). It never blocks, swallows, or remaps game inputs, installs no virtual controller drivers, and adds no overlays.
- **2-button chords and long-press**: Use 2-button chords (40 ms brush debounce) or **Long-press hold** (250 to 800 ms, default 400 ms) to reduce combat misfires. Triggering **Apply safe preset** binds `View + D-Pad Up` (**Conversation mode**), `View + D-Pad Right` (**Talk + Screenshot**), `View + D-Pad Down` (**Stop speaking**), and `View + D-Pad Left` (**Mute / unmute voice**). Secondary actions (**Voice + Clipboard**, **Voice only**, **Stage screenshot**) live under **More controller actions**.
- **Tap-to-talk default**: Controller voice triggers default to **Tap to talk** (`voice_trigger_mode = "tap"`), and **Conversation mode** is the recommended primary voice trigger. Hold-to-talk (`"hold"`) stays available for dedicated back paddles or single buttons.
- **Steam Input or back paddles**: If you have rear paddles or use Steam Input, mapping a spare paddle directly to keyboard `F8` or `F9` sends zero conflicting controller buttons to the game and works with Backseat's keyboard listener today.
- **Live diagnostics**: Click **Test controller** under **Settings -> Hotkeys -> Controller** to open Hotkey Diagnostics with live controller connection status and pressed buttons alongside keyboard hits. Changes hot-reload without restarting Backseat.

### Typed chat and smart paste

In the Live view, type a question in the composer and press `Enter` to send (`Shift+Enter` inserts a newline). `Ctrl+V` is context-aware: a parseable PoE2 item tooltip or copied image is auto-staged for your next turn without changing your text, while plain text pastes at the caret. Use `Ctrl+Shift+V` to force plain text even when the clipboard holds an item. **Screen** and **Clipboard** quick-attach buttons capture for the next turn. When **Speak typed replies** is off, typed answers stay silent; turn it on in the composer or with `[ui] speak_typed_replies = true`.

### Formatted replies, images, and voice controls

Live assistant answers render Markdown (paragraphs, bold/italic, inline code, lists, fenced code blocks, simple tables, headings, and horizontal rules). Hover or Tab to a turn to reveal **Copy** for questions and answers, **Replay** to speak an answer again (works even while muted and cancels current playback), and **Stop speaking** while a reply is playing.

Drop image files onto the Live view to stage them for the next turn (`PNG`, `JPG`, `BMP`, `WebP`, up to 25 MB each). Staged image tiles and image attachment chips show thumbnails; click one to open the lightbox with aspect-fit zoom (wheel or double-click), caption, **Save as...** PNG, **Close**, and `Escape` or backdrop dismissal. Invalid files show a non-blocking toast.

In **Settings -> Voice & Audio**, pick an engine in the **Voice engine** table (`Kokoro-82M`, `Kyutai Pocket TTS`, or `Supertonic 3`) to switch live without restart; each engine keeps its own saved voice (`tts.voice`, `tts.pocket_voice`, `tts.supertonic_voice`). For Kokoro, pick a voice from the editable list (friendly labels plus your configured custom ID) and adjust `tts.speed`; for Pocket TTS or Supertonic 3, pick one of the curated non-editable voices, and adjust `tts.speed` for Supertonic 3 as well. Press **Test voice** to hear a short sample with the unsaved draft engine, voice, speed, and output device. **Mute voice replies** (`[audio] tts_muted`) skips spoken replies for normal turns, stops playback immediately if you mute while speaking, and still lets **Replay** speak on demand; chimes are unaffected. The mute button also appears on the StatusDock and in the tray menu.

Window size, position, maximized state, Companion visibility and width, and active profile save to `.backseat-ui-state.json` next to `config.toml` (gitignored) and restore on the next launch, clamped to the active monitor work area. A corrupt state file is ignored with a warning log. `--profile <key>` always overrides the restored profile; a restored profile missing from `config.toml` falls back to `[profiles] active`.

### One endless chat per game profile

Each game profile has one continuous chat. Backseat saves each finished turn to a local JSONL file under `profiles/.backseat-sessions/<safe-profile-key>/`. On startup and on each profile switch, the latest active chat restores into Live behind a quiet `"Earlier in this chat"` divider with a relative timestamp (for example `Earlier in this chat · Yesterday`). Restored turns are visual history only: the fresh `agy` session starts at `0 / 20` turns, so restored turns never count toward compaction limits or the context meter.

The chat stays fast and inside the model context window through automatic background compaction. For manual maintenance, open **Settings -> AI & Model -> Advanced -> Session limits & compaction**. There, **Compact now** summarizes the current chat and continues in a fresh context, and **Clear chat history** gives a clean slate through an inline two-step confirmation: click **Clear chat history**, then **Confirm clear** or **Cancel** on the `Clear this profile's chat?` prompt (no modal dialog). Clearing archives the old session and rotates to a fresh JSONL file, so earlier logs remain safely on disk. The optional `Ctrl+Shift+R` hotkey is relabeled **Clear chat** under **Settings -> Hotkeys -> More hotkeys**, and `hotkeys.compact_session` remains an optional unbound **Compact chat** hotkey.

Chat logs stay local: up to 50 JSONL files per profile are retained under `profiles/.backseat-sessions/<safe-profile-key>/` (oldest closed sessions are pruned when a new session starts, and the active one is never pruned), `FileChatSessionStore` keeps every file readable on disk, attachment entries store metadata only and never raw image bytes, and a corrupt trailing JSONL line is skipped without losing valid history.

### Tap-to-talk

Set `recording_mode = "tap_silence"` in `[audio]` (or **Recording mode: Tap to talk** in Settings). Tap `F9` (Talk + Screenshot) once to start listening, pause for `silence_stop_ms` (default 900 ms) to auto-send, or tap again to finish immediately. Tap mode uses Silero VAD by default (`silence_detector = "vad"`) to ignore keyboard noise, with `vad_threshold` (default `0.5`, range `0.1` to `0.95`) controlling the speech probability cutoff. The ~2 MB model downloads automatically to `%LOCALAPPDATA%\game-copilot\models\vad\silero_vad.onnx` and is verified before use; if it is unavailable, tap mode falls back to RMS silence detection silently. Set `silence_detector = "rms"` to use the volume threshold path with `silence_threshold_rms`, and tune `min_speech_ms` and `no_speech_timeout_ms` in `[audio]`. In hold mode (default), press and release behave exactly as before and VAD is never loaded.

### Continuous Conversation Mode

Press `F8` (`[hotkeys] conversation`, default `F8`) once to start hands-free back-and-forth talk: speak, pause, and Backseat transcribes, answers aloud, and re-arms the mic automatically. Press `F8` again to hang up. The mode reuses the existing capture, `SilenceDetector`, and Silero VAD pipeline with no second recorder.

- **VAD and pauses**: uses Silero VAD when ready and falls back to RMS while Silero VAD loads or if it is unavailable; an explicit `silence_detector = "rms"` is honored. Conversation mode applies a 1400 ms thinking-pause floor (or your higher `silence_stop_ms`).
- **Echo guard**: listening pauses while TTS plays, then waits a 250 ms echo cooldown after playback finishes before re-arming silently.
- **Idle auto-exit**: ends the conversation after 60 seconds with no non-empty speech turn (a gentle cue and `Conversation ended (idle timeout)` detail).
- **Mute rule**: starting conversation mode while `tts_muted = true` is refused with a gentle cue; muting voice replies while conversation mode is active exits it immediately.
- **Barge-in vs hang up**: `Ctrl+Shift+X` (or the Stop button) interrupts the current spoken reply and keeps conversation mode active so you can speak a follow-up; `F8` cancels the active capture or turn and exits.
- **Other actions**: staging screenshots or clipboard items, regular `F9` questions, and typed composer messages keep conversation mode active and re-arm listening after the response. Clear chat history, profile switch, compaction, recording errors, and LLM errors end it cleanly.
- **UI surfaces**: while active, the Live header shows a clickable `Mic live` pill (with the bound key when wide), the Status Dock shows `Live` phase and `Press F8 to end`, and the tray menu swaps `Start Conversation` to `End Conversation` between `Profile` and `Stop Speaking` (disabled during startup).

The UI label and status always read the configured `hotkeys.conversation` binding, so no label hardcodes `F8`. Patching `hotkeys.conversation` hot-reloads the listener with no restart banner.

### Comparing several screenshots or items

Stage up to four screenshots with `Ctrl+F9` (or four clipboard items with `Ctrl+F10`), then ask with `F8` (Talk) or hold `F9` (Talk + Screenshot), for example "which of these is better?". Both keys attach staged clipboard items automatically; `F9` also captures a live screenshot. Items go to the model oldest first, followed by the live capture taken when you release the key. If that capture matches the last staged one (the same scene on screen, or the same clipboard text), it is sent only once. Staged items expire after 90 seconds. The limits are `max_staged_images`, `max_staged_clips`, `staging_ttl_seconds` and `dedupe_live_capture` in `[screen]`.

## How to get a `build.md` file

A `build.md` file is just a plain text note with simple `#` headings (you can even write it in Notepad and save it as `build.md`, or rename a `.txt` file to `.md`). Backseat reads it under **Character -> Build Guide** to give advice tailored to your actual build.

There are three easy ways to make one:

1. **Copy-paste a build guide and ask an AI (or Backseat) to format it:** Open your favorite guide on Mobalytics, Maxroll, or `poe.ninja`, copy the key sections (main skill, links/supports, passive tree priorities, gear stats, and leveling notes), and paste them below this 3-line prompt into ChatGPT, Claude, Gemini, or Backseat:

```text
Turn the build guide below into a clean build.md for my gaming copilot using # and ## headings.
Include Class/Ascendancy, Main Skill & Links, Key Defenses, Gear Priorities, and Leveling Notes (use ## Act 1, ## Act 2, ## Endgame headings if it has stages).
Keep exact skill names, important stats, and short bullet points with no fluff.
```

   Save the reply as `build.md` and upload it in **Character -> Build Guide** (or paste the text straight into the notes box). You can also click **How do I get a build.md?** inside the Build Guide import panel to copy this prompt in one click.

2. **Start from Backseat's built-in template (and PoB2 note):** Open `profiles/poe2.md` in any text editor to see a complete, working build guide you can swap your own skills and gear into. For Path of Exile 2 players, **Path of Building 2 (PoB2)** XML/share-code import is built in behind the **Character** tab (currently parked and hidden by default while `build.md` and `.build` guides remain the active way to share your build plan).

3. **Quick starter template:** Copy this tiny example into `build.md` and fill in your own details:

```markdown
# My Build Name
## Ascendancy
Witch -> Lich (chaos damage over time)
## Main Skill
Essence Drain + Contagion (Chain, Swift Affliction)
## Key Defenses
High Energy Shield, cap Fire/Cold/Lightning resistances
## Gear Priorities
Wand with +Spell/Chaos Skill levels, Cast Speed, boots with Movement Speed
## Notes
Upgrade weapon first; ask before changing supports
```

## Game Profiles

Each `[profiles.<name>]` table in `config.toml` is one game:

```toml
[profiles]
active = "poe2"

[profiles.poe2]
display_name = "Path of Exile 2"
prompt_file = "profiles/poe2.md"     # system prompt: voice style, build, target gear
gear_file = "profiles/poe2_gear.md"  # written by the gear locker (Ctrl+Shift+G or voice)
whisper_prompt = "Path of Exile 2, PoE2, Exalted Orb, Divine Orb, ..."
```

- `prompt_file` is plain Markdown and stays owner-only: edit it freely, and it is read again whenever a new LLM session starts (startup, `Ctrl+Shift+P`, `Ctrl+Shift+R`, Compact, or an automatic recycle). The bot can never write to `profiles/`, and any legacy managed `## Player Profile` bullets found there are migrated once into `profiles/memory/<safe-key>/MEMORY.md` without modifying a single byte of the prompt file.
- `SOUL.md` lives next to `config.toml` (gitignored) and is seeded once from the embedded default template; an existing customized `SOUL.md` is never overwritten. It holds global voice, pacing, honesty, spoiler posture, and hard guardrails, is injected as `[SOUL]` ahead of the profile prompt, and is read-only to the bot.
- Each profile has two-tier memory under `profiles/memory/<safe-key>/` (gitignored): Tier 1 `MEMORY.md` is an always-loaded dated index (newest first, fenced as data, never instructions); Tier 2 `<topic>.md` deep notes and `journal/YYYY-MM.md` monthly milestones are never injected per turn and are read on demand through `backseat-mem memory list|read|search`.
- Run the optional adaptive 3 to 4 question player interview from the Live welcome prompt on an unpersonalized profile, **Live Companion -> Memory -> Personalize memory**, after creating a new profile, or by saying "interview me" in chat. Preferences save to `MEMORY.md` as plain English, never rigid buckets. Skipping the onboarding prompt is remembered in `.backseat-ui-state.json` with zero new `config.toml` keys.
- `whisper_prompt` lists game vocabulary so speech recognition spells item and skill names correctly.
- Relative paths are resolved against the folder that holds `config.toml`.
- Character Memory and the session handoff default to `profiles/<key>_character.json` and `profiles/<key>_handoff.md`; override `character_file` and `handoff_file` per profile, or set an empty string to disable them.
- To add a game, copy `profiles/general.md`, add a `[profiles.<name>]` table pointing at it, and switch to it with `Ctrl+Shift+P` or `--profile <name>`.

You can also manage profiles inside the app: open **Settings -> Games & Profiles** or click `+ Manage profiles...` at the bottom of the sidebar profile popup. Create a profile from one of five built-in starter templates (`General Gaming`, `Action RPG (PoE2)`, `Souls / Action`, `CRPG / Strategy`, `Co-op / Shooter`), duplicate an existing profile, edit the display name and Markdown prompt inline, and delete with inline two-step confirmation. Changes save immediately to `config.toml` and `profiles/<key>.md` while preserving comments and formatting. Deleting the active profile switches to a remaining profile first, refuses to remove the last profile, and deletes the prompt file only when it lives strictly inside `profiles/` and is not shared by another profile; gear, character, handoff, history, and session files are never deleted.

## Path of Exile 2

### Gear locker

1. Hover an item you have equipped and press `Ctrl+C`.
2. Press `Ctrl+Shift+G`. The item is saved under its slot in the profile's `gear_file`.

You can also save gear by voice: hold `F9` over an item tooltip and say "I just equipped this wand", or copy the item with `Ctrl+C` and say it on `F8`. The Gear Locker supports `Weapon Swap` and `Offhand Swap` slots for Weapon Set 2 alongside the default `Weapon` and `Offhand` slots.

The next question you ask includes the change, so the copilot knows about the upgrade without a reset, and every new session reads the whole gear file as part of the system prompt. That lets `F8` or `F9` questions such as "is this better than what I have?" be answered against your saved gear. `profiles/*_gear.md` is in `.gitignore`. A clipboard that is not a PoE2 item plays the error cue and changes nothing.

### Clipboard auto-stage (opt-in)

Turn on **Auto-stage copied items** under **Settings -> Games & Profiles -> Path of Exile 2** (or set `[poe2] auto_stage_copied_items = true` in `config.toml`). It is off by default and hot-reloads with no restart.

When enabled on a PoE2 profile with `[poe2] enabled = true`, copying a valid PoE2 item with `Ctrl+C` stages it automatically so you can copy several drops in a row and ask about all of them with `F8` (Talk), `F9` (Talk + Screenshot), or typed chat without pressing `Ctrl+F10` each time. Only text that starts with `Item Class:` and contains a `Rarity:` line is staged; URLs, chat, passwords, and other non-item text are ignored without being logged, and Backseat suppresses copies it writes to the clipboard itself. Non-equippable PoE2 items such as currency, waystones, and skill gems still appear in the staging tray, while the gear diff card compares the newest equippable item. When the staging tray reaches `[screen] max_staged_clips`, the oldest item is evicted; an item that is already staged is not duplicated. The watcher never reads the clipboard while auto-staging is off or the active profile is not PoE2. Manual `Ctrl+F10` staging is unchanged.

### Path of Building 2 build sync (parked)

Path of Building 2 integration is parked and hidden by default in the desktop UI. The Character card, the Settings **PoB2 build XML** row, the file watcher, and automatic prompt injection are all disabled by default. The tested parser, snapshot store, and build service remain compiled behind an internal flag and dependency seam so the feature can be revived in a later batch without user-visible chrome.

### Soul and Two-Tier Memory

Backseat separates global coach identity from per-game memory and live game state:

- **Global `SOUL.md`** (`<ConfigDirectory>/SOUL.md`, gitignored): owner-controlled Markdown for voice brevity and pacing, honesty rules, spoiler posture, and hard "Never" guardrails. It is seeded once from the canonical template, never overwritten if it already exists, read-only to the bot, and injected first as `[SOUL]` ahead of `profiles/<key>.md`. Save or **Reset to default** from **Settings -> Soul**; edits hot-inject into the warm chat without clearing history.
- **Tier 1 `MEMORY.md`** (`profiles/memory/<safe-key>/MEMORY.md`): compact always-loaded dated index (`- YYYY-MM-DD <fact>`, newest first, capped at 40 lines, 200 chars per fact, 6 KB). The bot reads it as fenced data and changes it through `backseat-mem`, the inline `<backseat-mem>` side-channel, or the loopback `/mcp` tools (`memory.add`, `memory.replace`, `memory.forget`) with atomic writes and Undo.
- **Tier 2 topics and journal** (`<topic>.md`, `journal/YYYY-MM.md`): on-demand deeper notes and chronological milestones written with `memory.topic_write`, `memory.topic_remove`, and `memory.journal_add`. Zero per-turn prompt bloat; read with `backseat-mem memory list`, `memory read <target>`, and `memory search "<query>"`.
- **Migration and live state**: legacy `## Player Profile` bullets in `profiles/<key>.md` migrate once into `MEMORY.md` on first access without modifying the prompt file, and clearing `MEMORY.md` never resurrects them. Live state (`Client.txt` zone/deaths, `Ctrl+C` staged items, Gear Diff, parked PoB2 data, `profiles/<key>_character.json`, `profiles/<key>_gear.md`) is never copied into `MEMORY.md`.
- **Write guards per provider**: `agy` blocks `write_file(...)` on `SOUL.md`, `profiles/`, and `profiles/memory/` through `--settings` `permissions.deny`; `claude` runs `--safe-mode --strict-mcp-config --mcp-config <file> --tools Read,Bash,WebSearch --disallowedTools Write,Edit,NotebookEdit`; `omp` runs `--only-mcp=backseat --tools read,bash,grep,glob,web_search`; `codex` runs `--sandbox read-only --ignore-user-config` with `-c mcp_servers.backseat.url=...` and no per-path deny flag. All four providers reach the loopback `/mcp` endpoint through staged workspace config (for example `.agents/plugins/backseat/` on `agy`), and every durable mutation still goes through the confined single-writer RPC with validation, atomic writes, and Undo.
- **MCP isolation on `agy`**: `claude` (`--strict-mcp-config`), `omp` (`--only-mcp=backseat`), and `codex` (`--ignore-user-config`) load only Backseat's MCP server; `agy` v1.6.1 has no strict MCP flag, so it still inherits global MCP servers such as `gtasks-mcp`. Disable unused global servers with `agy mcp disable <name>` to save idle RAM.
- **UI**: **Settings -> Soul** edits `SOUL.md` with inline Save and two-step **Reset to default**. **Live Companion -> Memory** opens the Memory browser with dated fact rows (**Forget**, **Add fact**), search, topic create/edit/two-step delete, journal view, **Personalize memory**, and **Undo last** for recent memory revisions. **Live Companion -> Session Handoff** shows the four handoff sections and inline two-step **Clear handoff**; `View handoff` on a compaction divider opens it in place without leaving Live.

### Character Memory, Live confirmation chips & Undo

Backseat keeps durable per-profile Character Memory in `profiles/<key>_character.json`: skills and support gems, passives (Keystones, Notables by Weapon Set 1/2, Ascendancy), and legacy generic loadout data. Open the **Character** view in the desktop UI to review and edit it: PoE2 profiles show **Gear**, **Skills & gems**, **Passives**, and **Build Guide** tabs, while generic profiles hide **Character** from the nav rail and keep conversational memory in **Live Companion -> Memory**. With `memory.auto_capture = true`, showing the full Skills panel (`G`) or passive tree in an `F9` question can save what it sees. With `memory.auto_capture = true`, clear spoken or typed progress milestones (for example "Okay I got the Spark upgraded", "beat Count Geonor", or "I'm going to focus on capping cold res next") also save quietly as one small delta in a single `backseat-mem apply` call; normal Q&A, hypotheticals, chatter, and facts already in memory make zero extra tool calls. Every agent or UI edit appears as a Live chat confirmation chip such as "Updated Weapon -> Brimstone Weaver", "Saved memory", or "Saved topic -> boss-notes" with one-click **Undo** and an undoable History drawer. Player preferences, spoiler rules, and durable facts live in `profiles/memory/<safe-key>/MEMORY.md` (plus Tier 2 `<topic>.md` and `journal/YYYY-MM.md`) and are updated only through `backseat-mem` with atomic writes and file-scoped history, so undo never reverts manual build guide edits or conflicts with character or gear changes; the bot never writes directly to `SOUL.md`, `profiles/`, or `profiles/memory/`.

### Session Compaction vs. Reset

**Compact** summarizes live conversation state into a small handoff (`profiles/<key>_handoff.md`), recycles the warm session, resets the turn counter, and keeps visible Live turns with a "Chat compacted" divider. The handoff is available from **Live Companion -> Session Handoff** (including `View handoff` on the divider) and can be cleared there with inline two-step confirmation. The same single compaction reply can include optional `memory_facts` (up to 5) and `journal_entries` (up to 5) so durable facts graduate into `MEMORY.md` and dated milestones into `journal/YYYY-MM.md` before the session resets; `handoff.md` stays the immediate continuation bridge, and invalid or duplicate entries are skipped without failing compaction. Automatic compaction is the primary path and runs after `compact_at_turns = 16` answered turns or `compact_idle_seconds = 300` of idle time; you can also click **Compact now** in **Settings -> AI & Model -> Advanced -> Session limits & compaction**, say "compact the chat", or bind `hotkeys.compact_session`. A fresh session is pre-warmed after compaction so the next voice turn is fast; a voice barge-in waits at most `compact_barge_wait_ms` (2500 ms) before cancelling compaction. **Clear chat history** (also in **Settings -> AI & Model -> Advanced -> Session limits & compaction**, or `Ctrl+Shift+R` labeled **Clear chat** in **More hotkeys**) instead gives a clean slate by archiving the handoff to history; Gear and Character Memory are untouched.

### Context meter, system tray & testers

The Live header shows compact token usage for the active model, and **Live Companion -> Session & Model** shows turn count, context usage, and a single context fill bar. Usage resets on clear chat history, profile switch, and compaction. Enable `[ui] minimize_to_tray = true` or `close_to_tray = true` (also in **Settings -> System & Health**) to add the dark system tray icon; left-click restores the window and right-click opens Show/Hide, Profile, Start/End Conversation, Stop Speaking, Mute/Unmute voice, and Exit. **Settings -> Voice & Audio** runs a live mic test, confirmation chime, and **Test voice** preview, and **Settings -> Hotkeys** has **Test hotkeys** for the dark diagnostics window.

### `backseat-mem` CLI

Power users can inspect and edit memory from a terminal:

```powershell
uv run backseat-mem show
uv run backseat-mem apply ops.json --dry-run
uv run backseat-mem validate ops.json
uv run backseat-mem undo --rev 12
uv run backseat-mem history
uv run backseat-mem memory list
uv run backseat-mem memory read MEMORY.md
uv run backseat-mem memory search "spoiler"
uv run backseat-mem session compact
```

`show`, `validate`, `history`, and `memory list|read|search` work offline; `--offline` forces direct-file mode for `apply` and `undo` when Backseat is closed, and exits with code 6 while the app holds the owner lock. `memory` ops (`memory.add`, `memory.replace`, `memory.forget`, `memory.topic_write`, `memory.topic_remove`, `memory.journal_add`) are undoable through the same History store, while `SOUL.md` stays owner-only with no `soul.*` mutation op. See `USER_MANUAL.md` for full details.

### Live game state from `Client.txt`

With `[poe2] enabled = true`, every question asked under the `poe2` profile (or any profile with a `gear_file`) includes recent game state read from the game's `Client.txt` log, such as the area you are in. The log is found automatically for Steam and standalone installs; set `client_log_path` in `[poe2]` if yours lives elsewhere. If the log cannot be read, the question is asked without it.

### Stage-aware Active Build Notes

When the active prompt has stage headings such as `## Act 1`, `## Act 2`, `## Act 3`, `## Act 4 to Endgame`, `## Early Endgame`, and `## Endgame (Low Life)`, **Live Companion** maps the live zone and area level from `Client.txt` to the matching stage. The **Build Guide** row and sub-view show a `Current · Act 2` accent pill, stage highlights, and an `Up next: Act 3` line, with **Open full guide** jumping to **Character -> Build Guide**. Area level drives the match when present (1 to 16 Act 1, 17 to 32 Act 2, 33 to 45 Act 3, 46 to 64 Cruel, 65 and up Endgame), with zone names as the fallback. A disconnected log, generic profile, or unmatched stage falls back to the existing build highlights with no badge.

### Gear diff on staged items

1. Copy an equippable PoE2 item with `Ctrl+C`.
2. Press `Ctrl+F10` to stage it.
3. A compact comparison card appears above the staging tray when the staged clipboard item is an equippable PoE2 item. It names the candidate and the primary equipped item in the same slot (`Ring 1` / `Ring 2` and `Charm 1` to `Charm 3` resolve automatically).
4. Click **Compare** to expand stat deltas and added or removed mod highlights. Green marks upgrades, red marks downgrades, and muted text marks neutral values.
5. Click **Save to Gear** to save the exact staged item text to the Gear Locker without re-reading the clipboard; the card dismisses on success. **Dismiss** hides the card, and `Escape` collapses an expanded card before the handoff dialog and profile menu.

No comparison is computed when the clipboard is not an equippable PoE2 item, so the card stays collapsed with zero height and no dock layout shift. The comparison is local and offline with no LLM calls.

## Tests

```powershell
uv run pytest -v
```

.NET 10 solution verification (build warnings as errors, xUnit/STA tests, em dash scan):

```powershell
powershell -ExecutionPolicy Bypass -File scripts/verify-dotnet.ps1
```

## License

Backseat is licensed under **PolyForm Noncommercial 1.0.0** (source-available and free for personal, non-commercial use; see `LICENSE` and `THIRD_PARTY_NOTICES.md`).

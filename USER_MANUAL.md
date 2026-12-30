# Backseat: User Manual

A simple push-to-talk voice + vision copilot for your games. Hold a key, ask out loud, hear the answer. No overlay; use a subscription CLI, a local Ollama or LM Studio server, or an optional API key stored in Windows Credential Manager.

Backseat is free & source-available under the **PolyForm Noncommercial 1.0.0** license ([LICENSE](LICENSE)) for personal, non-commercial use, with an explicit Content Creator Permission for monetized streams and videos.

## Quick Start

### Native WPF Desktop App (.NET 10)

The shipped desktop app is a pure WPF application on .NET 10. You do not need Python, `uv`, Node, or WebView2.

**Prerequisites**

- Windows 10/11 x64
- NVIDIA GPU with CUDA 13 runtime DLLs for **NVIDIA CUDA (GPU)** speech, or select **CPU** under **Settings -> Voice & Audio -> Advanced** for CPU-only speech (no CUDA needed)
- An AI provider. On a brand-new PC, the 5-step **First-Run Setup Wizard** lets you connect via ChatGPT sign-in, an already-installed subscription CLI (Gemini Antigravity, Claude Code, Codex, or `pi`), a local Ollama or LM Studio model, or a free or paid API key (Google Gemini, OpenRouter, or OpenAI). Existing installs are detected automatically
- For development: .NET 10 SDK with the .NET desktop development workload (Visual Studio 2022 17.14+ or newer)

**Launch**

- Open `dotnet/Backseat.sln` in Visual Studio, set `Backseat.App` as the startup project, and press **F5**.
- Or run the built executable `dotnet/src/Backseat.App/bin/Debug/net10.0-windows/Backseat.App.exe`, or `dotnet run --project dotnet/src/Backseat.App` from the repository root.

**Command-line options**

```powershell
Backseat.App.exe --config <path>          # use a specific config.toml
Backseat.App.exe --profile <game>         # start on a specific profile
Backseat.App.exe --list-devices           # list mic / speaker devices
Backseat.App.exe --test-hotkeys [seconds] # live hotkey diagnostics (default 10 s)
Backseat.App.exe --fresh-onboarding       # open the full setup wizard on launch
Backseat.App.exe --version                # print the application version
Backseat.App.exe --help                   # print usage and exit
```

When you run these from a terminal, the app attaches to that console and prints plain text. Launched from Explorer without a console, it falls back to message dialogs.

On first run, the app resolves the repository root from the working directory or executable location, copies `config.example.toml` to `config.toml` if needed, and downloads the Kokoro voices and Whisper `large-v3-turbo-q5_0` GGML model to `%LOCALAPPDATA%\game-copilot\models\`. If CUDA 13 is present but cuDNN 9 is missing and TTS uses the default `kokoro` engine with `cuda`, the app downloads NVIDIA's cuDNN 9.29.0.40 CUDA 13 archive into `%LOCALAPPDATA%\game-copilot\runtime\cudnn9-cuda13` automatically. When STT and TTS are both set to `cpu`, or when a CPU-only TTS engine (`tts.engine = "pocket_tts"` or `"supertonic"`) is selected, startup skips CUDA discovery and cuDNN setup entirely; when `tts.device = "cpu"`, cuDNN 9 is not installed or registered. If CUDA cannot initialize, speech engines fall back to CPU and show the active device in Settings and logs. Tap-to-talk VAD uses a separate ~2 MB Silero model cached under `%LOCALAPPDATA%\game-copilot\models\vad\silero_vad.onnx`, downloaded only when tap mode with `silence_detector = "vad"` is active.

**First-Run 5-Step Setup Wizard**

On a fresh install, Backseat opens a calm 5-step **Setup Wizard** over the main window while local voice models prepare in the background. You can step through all five stages at your own pace, click **Skip** at any time to jump straight to Live, or re-run the wizard anytime from **Settings -> System & Health -> Run setup wizard** (or by launching `Backseat.App.exe --fresh-onboarding`). You can also reopen AI setup from **Settings -> AI & Model -> Run setup wizard**.

1. **Step 1: AI** - Pick whichever AI option fits your setup (you can switch providers anytime in Settings with zero restart):
- **Sign in with ChatGPT:** Works with ChatGPT Plus, Pro, Team, or Enterprise plans. Backseat downloads OpenAI's official standalone Codex helper (`codex.exe`, about 133 MB) into `%LOCALAPPDATA%\game-copilot\runtimes\codex\`, verifies its exact byte length and SHA-256 checksum before extracting it, and opens your browser to sign in. Backseat never sees or stores your password or OpenAI auth tokens, makes no global `PATH` edits, and needs no admin rights. If a VPN or firewall blocks the browser redirect, choose **Use device code instead** to sign in with a one-time code.
- **Use Gemini (Antigravity), Claude Code, or Codex:** One click auto-detects already-installed Antigravity (`agy`), Claude Code (`claude`), Codex (`codex`, including the app-managed copy), or `pi` subscriptions and connects the one you choose.
- **Use a free or paid API key:** Start free with Google Gemini, or use OpenRouter or OpenAI (with an optional custom API base URL for compatible gateways). Paste a key and click **Test & Connect**. Keys are stored only in **Windows Credential Manager**, never in `config.toml`, `.backseat-ui-state.json`, saved notes, Soul, chat logs, or diagnostics, and any accidental key text in logs is redacted. Free Google AI Studio Gemini keys have daily and per-minute limits that vary by model and reset at midnight Pacific Time, and Google's unpaid tier may review inputs to improve its models; the wizard notes this next to the link to get a key. **Google Search grounding** is off by default because newer Gemini keys need a billed Google AI Studio project for Search grounding; enable it under **Settings -> AI & Model** only if you have billing attached.
- **Use a local model (quiet option below the cards):** Run **Ollama** (`http://localhost:11434/v1`), **LM Studio** (`http://localhost:1234/v1`), or another loopback server on this PC with no account and no cloud calls. Pick a server preset or enter a loopback URL, click **Test & Connect**, and Backseat connects your first available model. Local mode is loopback-only; use a vision-capable model for screenshots because text-only models answer without them.
   - You can also click **Set up game & voice first** to configure the rest of the wizard before connecting an AI provider.
2. **Step 2: Game** - Choose what you are playing:
   - **Path of Exile 2 (Full companion):** Automatically detects your `Client.txt` game log (with **Browse...** / **Change...** if your install is in a custom folder) and enables **Auto-stage copied items (Ctrl+C)** (**Recommended**, on by default for fresh PoE2 setup) so items you copy with `Ctrl+C` attach automatically to your next question. You can also optionally add a build guide right away by pasting a public Mobalytics PoE2 build URL and clicking **Download**, clicking **Upload guide file** to import a local guide file, or expanding **How do I get a build file?** for a quick copyable formatting prompt.
   - **Another game:** Enter any game name (or click a quick-fill suggestion like Elden Ring, Diablo IV, or Factorio) to create a dedicated profile with saved notes and tailored coaching.
   - **General Gaming:** Fast spoken or typed answers for any game with no saved memory between sessions.
3. **Step 3: Voice** - Select your microphone **Input device**, run a quick **Test mic** check with the live level bar, and pick a 100% local voice engine (**Kokoro-82M**, **Kyutai Pocket TTS**, or **Supertonic 3**, with inline **Download** and **Test voice** buttons plus a spoken language selector for Supertonic 3). Prefer silent text on a second monitor? Flip on **Text-only for now (mute spoken replies)**.
4. **Step 4: Controls** - Review the four core keyboard shortcuts (`F8` **Talk (Hands-free)**, `F9` **Talk + Screenshot**, `Ctrl+F9` **Screenshot only**, and `Ctrl+F10` **Stage clipboard item**, plus `Ctrl+Shift+X` to stop speech mid-sentence). If you play on a gamepad, toggle **Enable controller chords**, pick your button icon style (**Auto**, **Xbox**, **PlayStation**, or **Nintendo**), and use the safe 4-chord preset (`View + D-Pad Up / Right / Down / Left`).
5. **Step 5: Personalize** - Launch straight into Live with a **Recommended** 3-to-4-question voice or chat check-in (**Personalize \<Game\>**) so Backseat learns your experience, playstyle, and goals, or click **Skip to Live** to jump right in. Once personalization is done or skipped, an empty Live screen shows clickable **Try asking** starter prompt chips so you can test Backseat with a single click.

Switching between any subscription CLI (`agy`, `claude`, `codex`, `pi`), the **Local LLM** provider (`local`), and any HTTP API provider (`gemini`, `openai`, `openrouter`), toggling Gemini Search grounding, and changing `api_base_url` all apply live with zero restart. If a selected provider fails to start (for example a missing API key), Backseat still opens to Live with a recoverable hint pointing to **Settings -> AI & Model** or the setup wizard, and the previous backend stays ready when a switch fails. For Local LLM, the hint points you to start Ollama or LM Studio and check the Local server URL.

**Portable Windows release**

Run `powershell -ExecutionPolicy Bypass -File scripts/publish-dotnet.ps1` to produce `dist/Backseat-win-x64/` and `dist/Backseat-<version>-win-x64.zip` (the script prints the SHA256 checksum, file count, staged and zip sizes, and mode). Extract the zip to any folder outside the repository and run `Backseat.App.exe`. On first launch the app uses the bundled `config.example.toml` to create `config.toml` if it is missing, finds `profiles/poe2.md` and `profiles/general.md` next to the executable, and stores logs, cuDNN 9, and speech model caches under `%LOCALAPPDATA%\game-copilot`. If the release was built with `-SelfContained:$false`, install the .NET 10 Desktop Runtime first; the default self-contained zip has no runtime prerequisite. The 5-step Setup Wizard walks through AI, game, voice, controls, and personalization on first launch. Backseat never edits global tool configs.

**Startup checklist and downloads**

The Starting card tracks five ordered steps: `Checking CUDA runtime & cuDNN`, `Watching Client.txt`, `Loading Whisper STT`, `Loading Kokoro TTS` (or `Loading Kyutai Pocket TTS` when `tts.engine = "pocket_tts"`, or `Loading Supertonic 3` when `tts.engine = "supertonic"`), and `Warming agy session` (or `Warming <provider> session` for `claude`, `codex`, `pi`, or `local`). While cuDNN 9, Whisper, Kokoro, Pocket TTS, or Supertonic 3 files download on first run, the row status shows a live percentage (for example `42%`); cached models show `Loading` briefly and then `Ready`. A failed step shows `Error` with a fallback note, and the checklist clears once Backseat reaches `Ready`. With both STT and TTS set to `cpu`, or with Pocket TTS or Supertonic 3 selected, startup skips CUDA discovery and cuDNN setup. If Pocket TTS or Supertonic 3 fails to load at startup (for example offline before its download), Backseat shows a recoverable error and still starts chat and hotkeys so you can download the models from Settings or switch back to Kokoro.

The .NET app and the Python checkout share the same `config.toml` and `profiles/` files in place; you can switch between them without conversion.

**Logs**

- `%LOCALAPPDATA%\game-copilot\logs\backseat.log` is the main log. It rotates at 10 MiB and keeps `backseat.1.log` through `backseat.5.log`.
- `%LOCALAPPDATA%\game-copilot\logs\crash.log` records unhandled exceptions and crash details.

### Python Checkout (Legacy / Reference)

**Prerequisites**

- Windows with an NVIDIA GPU (CUDA)
- [`uv`](https://docs.astral.sh/uv/) installed
- `agy` installed and signed in

**First launch**

```powershell
uv sync
uv run backseat-ui              # desktop companion window (recommended for 2nd monitor)
uv run backseat                 # headless terminal mode
```

To rebuild the frontend bundle after UI edits: `npm --prefix ui run build`.

On the first run, Backseat:

- Copies `config.example.toml` to `config.toml` (edit this file or use the Settings tab in the desktop UI).
- Downloads the Kokoro TTS voice models to `%LOCALAPPDATA%\game-copilot\models\kokoro`.

The first startup takes a little longer while the TTS models download and Whisper warms up.

**Useful first commands**

```powershell
uv run backseat-ui                  # launch the Windows desktop companion window
uv run backseat --ui --no-window    # run only the local UI server (open in a browser)
uv run backseat --list-devices      # print mic / speaker devices
uv run backseat --profile general   # start on a specific profile
```

Press `Ctrl+C` in the terminal to quit.

## Hotkeys Cheat Sheet

| Key | What it does |
| --- | --- |
| `F8` | Talk: toggle Continuous Conversation Mode (hands-free back-and-forth talk); staged clipboard items and screenshots attach to the next spoken turn automatically |
| `F9` (hold) | Talk + Screenshot: ask by voice + screenshot of the active monitor, plus any staged screenshots and staged clipboard items |
| `Ctrl+F9` | Stage a screenshot for the next `F8` or `F9` question |
| `Ctrl+F10` | Stage the current clipboard (for example a PoE2 `Ctrl+C` item) for the next `F8` or `F9` question |
| `Ctrl+Shift+P` | Switch to the next game profile (fresh chat, spoken confirmation) |
| `Ctrl+Shift+R` | Clear chat: clear the current chat history and start fresh context for the current profile, handoff archived, staged items dropped |
| `Ctrl+Shift+X` | Stop speaking (during conversation mode it interrupts the reply and re-arms the mic) |
| `Ctrl+Shift+G` *(optional)* | Save hovered gear: save the `Ctrl+C` item on the clipboard as equipped gear (PoE2); hidden from the Gear UI and available under **Settings -> Hotkeys -> More hotkeys** |

`hotkeys.conversation` defaults to `F8` for Talk and `hotkeys.ptt_vision` defaults to `F9` for Talk + Screenshot. `hotkeys.ptt_clipboard` (labeled **Voice + Clipboard** in Settings, an optional live clipboard grab) is unbound by default (`""`); bind it or clear it under **Settings -> Hotkeys -> More hotkeys**. F8 Talk and F9 Talk + Screenshot already attach staged clipboard items automatically without reading unstaged clipboard text, and existing `config.toml` files that set `ptt_clipboard = "F10"` keep working and display cleanly. `hotkeys.ptt_voice_only` (optional voice-only hold-to-talk) and `hotkeys.compact_session` (**Compact chat**) are also unbound by default (`""`); bind `ptt_voice_only` under **More hotkeys**. In that same **More hotkeys** group, `reset_memory` appears as **Clear chat** (`Ctrl+Shift+R` by default). Existing `config.toml` files that explicitly bind `ptt_voice_only = "F8"` without a `conversation` key upgrade safely: `conversation` defaults to `""` with a warning until you rebind it in Settings.

**Typed chat & smart paste**

The Live view has a multi-line composer at the bottom. `Enter` sends and `Shift+Enter` adds a newline. `Ctrl+V` smart-pastes: a copied PoE2 item tooltip is auto-staged (with a toast) or a clipboard image is staged as an attachment, and plain text inserts at the caret. `Ctrl+Shift+V` always pastes plain text. **Screen** and **Clipboard** quick-attach buttons capture for the next turn. The **Speak replies** toggle in the composer controls whether typed answers are spoken and persists as `[ui] speak_typed_replies`.

**Formatted replies and per-turn actions**

Assistant answers render Markdown: paragraphs, bold and italic text, inline code, bullet and numbered lists, fenced code blocks, simple tables, headings, and horizontal rules. Hover a turn or Tab to its action row to **Copy** the question or answer, **Replay** the answer aloud (replay works even while muted, cancels current playback, and is rejected with a toast while listening or thinking), or **Stop speaking** while a reply plays.

**Drag-and-drop images and lightbox**

Drag PNG, JPG, BMP, or WebP image files onto the Live view and release to stage them for the next turn; the drop overlay appears only for valid image files, and each file must be 25 MB or smaller. Staged image tiles and image attachment chips show thumbnails. Click a thumbnail to open the lightbox: scroll to zoom, double-click to toggle zoom, **Save as...** exports the current image as PNG, **Close** or clicking the backdrop dismisses it, and `Escape` closes the lightbox before any other Escape action.

**Voice picker, test voice, and mute**

**Settings -> Voice & Audio** starts with a **Voice engine** model table where you pick `Kokoro-82M (Fast)` (default), `Kyutai Pocket TTS (Natural)`, or `Supertonic 3 (Expressive, 31 langs)`. All three engines switch live without restart, and each keeps its own saved voice (`[tts] voice` for Kokoro, `[tts] pocket_voice` for Pocket TTS, `[tts] supertonic_voice` for Supertonic 3). Kyutai Pocket TTS is an optional CPU-only engine: the first use downloads ~132 MB of INT8 ONNX weights plus ~6 MB for the selected voice on demand (nothing downloads while Kokoro is selected), runs 100% on CPU with 0 MB GPU VRAM and roughly 250-350 MB RAM, caps at 4 CPU threads, is English-only, and ships 10 built-in voices with `Alba (Warm Female, Default)` as the default. The **TTS speed** slider applies to Kokoro and Supertonic 3; Pocket TTS uses natural voice pacing and ignores it. Pocket TTS model status appears inline with **Download**, progress, **Cancel**, and **Retry** controls; the ~132 MB download is verified by exact byte length and SHA-256. Weights are derived from Kyutai Pocket TTS and KevinAHM/pocket-tts-onnx under CC BY 4.0, with voices from Alba MacKenna, Unmute Voice Donation (CC0 1.0), and CSTR VCTK (CC BY 4.0); do not use the voices for non-consensual impersonation or unlawful or deceptive purposes.

**Supertonic 3** is an optional CPU-only engine that runs 100% on CPU with 0 MB GPU VRAM, roughly 550-750 MB peak RAM, a hard 4-thread cap, and 44.1 kHz mono float32 audio (resampled cleanly by the existing playback pipeline). It supports 31 languages plus `na` (`[tts] supertonic_lang`, default `"en"`), expressive tags (`<laugh>`, `<breath>`, `<sigh>`), native **TTS speed** (`[tts] speed`, default `1.08`, range `0.5` to `2.0`), and configurable denoising steps under **Advanced** (`[tts] supertonic_steps`, default `5` Fast, `8` Balanced, `10` High quality; valid range `3` to `20`). It ships 10 built-in voices: `M1` to `M5` male and `F1` to `F5` female, with `F1 (Calm Steady Female)` as the default. The first use downloads ~398.7 MB on demand into `%LOCALAPPDATA%\game-copilot\models\supertonic-3`: ~398.4 MB of FP32 ONNX core files plus the `LICENSE` file and the ~0.29 MB selected voice style JSON, each verified by exact byte length and SHA-256; nothing downloads while another engine is selected, and weights are never bundled in the repository or release zip. Supertonic 3 model status appears inline with **Download**, progress, **Cancel**, and **Retry** controls. Attribution: weights and voice styles are from **Supertone Inc.** (`Supertone/supertonic-3`, archived upstream `supertone-inc/supertonic`) under the **BigScience OpenRAIL-M** license (copyright 2026 Supertone Inc.; code examples are MIT). The cached `LICENSE` file beside the ONNX files carries the full OpenRAIL-M terms and Attachment A use-based restrictions, including no unlawful use, no non-consensual impersonation or deepfakes, no harmful misinformation, no defamation or harassment, and no fully automated legal or medical decisions; keep that notice with any copies and do not circumvent the restrictions.

For Kokoro, choose a voice from the editable **TTS voice** list (installed voices show friendly labels such as `af_heart (Heart, US Female)`; a custom ID is preserved) and adjust **TTS speed**. For Pocket TTS, pick one of the 10 curated English voices from the non-editable list. For Supertonic 3, pick one of the 10 curated `M1` to `M5` / `F1` to `F5` voices and optionally adjust **TTS speed** and **Supertonic quality (steps)** under **Advanced**. **Test voice** plays the sample with the unsaved draft engine, voice, speed, and output device (downloading a missing Pocket TTS or Supertonic 3 voice first); click **Stop test** to cancel, or it stops when you leave Settings or start listening. **Mute voice replies** (`[audio] tts_muted`, default `false`) skips spoken replies for normal turns and stops playback immediately if you mute while speaking; **Replay** still speaks on demand, and chimes keep their own setting. The same mute toggle appears on the StatusDock speaker button and as **Mute voice** / **Unmute voice** in the tray menu. Engine, voice, language, steps, and speed changes apply without restart, and each engine keeps its saved voice.

**Window and layout memory**

Backseat saves window size, position, maximized state, Companion visibility and width, and active profile in `.backseat-ui-state.json` next to `config.toml` (hidden from git). On launch the saved rect is clamped onto the active monitor work area so a disconnected display never strands the window off-screen; a corrupt state file is ignored with a warning log. The persisted active profile restores automatically unless you launch with `--profile <key>`, which always wins. A saved profile that no longer exists in `config.toml` falls back to `[profiles] active` without error.

**Workspace layout**

The desktop app uses a compact left rail with up to three top-level destinations: **Live**, **Character** (PoE2 profiles only), and **Settings**. On generic profiles the rail hides **Character**, and switching to a generic profile from Character returns to Live.

- **Live**: conversation stream, voice/typed composer, status dock, and a resizable **Companion** panel. Drag the splitter between chat and Companion to resize from `260px` to `520px` (default `320px`); double-click or press `Home` to reset, and the width persists in `.backseat-ui-state.json`. Below `880px` wide, Companion becomes a right-aligned overlay drawer with a scrim; `Escape` steps back from a sub-view to the Companion overview, then dismisses the drawer.
- **Live Companion**: organized into two grouped sections. **Live context** holds **Session**, **Path of Exile 2** (PoE2 only), **Build Guide**, and **Equipped Gear** (PoE2 only). **Notes & continuity** holds **Saved Notes**, **Session Handoff**, and **Trusted Sites**. Each row drills into an in-panel sub-view with a `< Companion / ...` header.
- **Character**: pure in-game structured state. PoE2 profiles show **Gear**, **Skills & gems**, **Passives**, and **Build Guide** (Tab 4); generic profiles keep legacy loadout data under **Loadout**, but **Character** is hidden from the nav rail. Soul, Saved Notes, Session Handoff, and PoB2 chrome are not part of Character.
- **Settings**: grouped overview (`MaxWidth="760"`) with drill-in sub-pages: **AI & Model**, **Soul**, **Voice & Audio**, **Hotkeys**, **Games & Profiles**, and **System & Health** (which includes **Appearance**, **Window & tray**, **Local engines**, and **Setup wizard**). Settings auto-save; the header shows `Changes save automatically`, `Saving...`, `Saved`, `Reset to defaults`, `Restart needed`, or `Not saved`, and `Escape` returns from a sub-page to Settings overview (or cancels an inline confirmation or keybind capture). Every editable Settings page includes a **Reset to defaults** button to restore shipped defaults for just that section without affecting other sections (**Soul** uses **Reset Soul**, and **Trusted Sites** uses **Restore default sites**).

**Tap-to-talk**

With `[audio] recording_mode = "tap_silence"` (Settings: **Recording mode > Tap to talk**), a single tap of `F9` (Talk + Screenshot) starts listening, a pause of `silence_stop_ms` auto-sends, and a second tap finishes immediately. If speech does not start within `no_speech_timeout_ms`, recording cancels and reports no speech detected. Tap mode uses Silero VAD by default (`silence_detector = "vad"`) so keyboard typing does not keep the turn open; adjust the cutoff with `vad_threshold` (`0.1` to `0.95`, default `0.5`). If the ~2 MB model is not available yet, tap mode falls back to RMS silence detection without failing recording. Choose `silence_detector = "rms"` to use `silence_threshold_rms` instead. Hold mode remains the default and never loads VAD.

**Continuous Conversation Mode**

Press `F8` (`hotkeys.conversation`, default `F8`) once to start hands-free back-and-forth talk, speak naturally, and pause; Backseat sends the turn, plays the reply, and re-arms the mic automatically. Press `F8` again to hang up. The mode reuses the existing capture, `SilenceDetector`, and Silero VAD pipeline with no second recorder.

- **VAD and pauses**: uses Silero VAD when ready and falls back to RMS while Silero VAD loads or if it is unavailable; an explicit `silence_detector = "rms"` is honored. Conversation mode applies a 1400 ms thinking-pause floor (or your higher `silence_stop_ms`).
- **Echo guard**: listening pauses while TTS plays, then waits a 250 ms echo cooldown after playback finishes before re-arming silently.
- **Idle auto-exit**: ends the conversation after 60 seconds with no non-empty speech turn, with a gentle cue and a `Conversation ended (idle timeout)` detail.
- **Mute rule**: starting conversation mode while `tts_muted = true` is refused with a gentle cue; muting voice replies during an active conversation exits it immediately.
- **Barge-in vs hang up**: `Ctrl+Shift+X` (or the Status Dock Stop button) interrupts the current spoken reply and keeps conversation mode active so you can speak a follow-up; `F8` cancels the active capture, turn, or reply and exits.
- **Other actions**: staging screenshots or clipboard items, regular `F9` questions, and typed composer messages keep conversation mode active and re-arm listening after the response. Clear chat history, profile switch, compaction, recording errors, and LLM errors end it cleanly.
- **UI surfaces**: while active, the Live header shows a clickable `Mic live` pill (with the bound key when wide), the Status Dock shows the `Live` phase and `Press F8 to end`, and the tray menu shows `End Conversation` between `Profile` and `Stop Speaking`. The tray item reads `Start Conversation` when inactive and is disabled during startup.

The UI label and status always read the configured `hotkeys.conversation` binding, so no label hardcodes `F8`. Patching `hotkeys.conversation` hot-reloads the listener with no restart banner.

**Audio cues**

- Short beep = recording started; lower double-beep = recording stopped.
- Staging a screenshot (`Ctrl+F9`) or clipboard item (`Ctrl+F10`) plays a chime that rises in pitch with each staged item (1, 2, 3, 4).
- Distinct cues confirm profile switch, memory reset, compaction (manual or voice), and saved gear.
- A low double-tone = error (e.g. empty clipboard or a non-equippable item on `Ctrl+Shift+G`).
- Pressing any push-to-talk key while the copilot is talking barges in and stops the speech.
- Holding `Shift`, `Ctrl`, or `Alt` for in-game actions never blocks or ends push-to-talk: a modifier only takes over when it completes a configured chord such as `Ctrl+F9`.

**Controller hotkeys (opt-in)**

Enable **Controller hotkeys** under **Settings -> Hotkeys -> Controller** (`[controller_hotkeys] enabled = false` by default). Backseat uses passive Win32 XInput polling only, so it never blocks, swallows, or remaps your game inputs, never installs virtual controller drivers, and adds zero threads or polling overhead while turned off.

- **Recommended setup**: Click **Apply safe preset** to bind `View + D-Pad Up` (**Conversation mode**), `View + D-Pad Right` (**Talk + Screenshot**), `View + D-Pad Down` (**Stop speaking**), and `View + D-Pad Left` (**Mute / unmute voice**). Secondary actions (**Voice + Clipboard**, **Voice only**, **Stage screenshot**) are collapsed under **More controller actions**.
- **Activation & voice mode**: Choose **Instant chord (40 ms debounce)** or **Long-press hold** (250 to 800 ms, default 400 ms). Voice triggers default to **Tap to talk** (`voice_trigger_mode = "tap"`) so you do not have to hold two controller buttons while speaking; **Hold to talk** is available for dedicated back paddles.
- **Button labels & devices**: Pick **Auto (active controller)** or pin **Controller 1** through **Controller 4**, and choose **Auto**, **Xbox**, **PlayStation**, or **Nintendo** display labels.
- **Steam Input / back paddles tip**: If your pad has rear paddles or uses Steam Input, map a spare paddle directly to keyboard `F8` or `F9` for zero-conflict triggers with full hold-to-talk support.
- **Diagnostics**: Click **Test controller** to open Hotkey Diagnostics with live controller status and real-time button presses alongside keyboard events. All `[controller_hotkeys]` settings hot-reload without restart.

## Path of Exile 2 Workflow

**Check a dropped item**

1. Hover the item in-game and press `Ctrl+C` (`Ctrl+Alt+C` if you want the detailed tier/roll info).
2. Ask with `F8` (Talk) or hold `F9` (Talk + Screenshot) and say, for example: "Is this an upgrade for me?"

**Compare two items side-by-side**

1. Hover item 1 and press `Ctrl+C`.
2. Press `Ctrl+F10` to stage it.
3. Hover item 2 and press `Ctrl+C`.
4. Ask with `F8` (Talk) or hold `F9` (Talk + Screenshot): "Which of these two is better?"

**Auto-stage copied items**

**Auto-stage copied items (Ctrl+C)** is marked **Recommended** and turned on by default when you choose Path of Exile 2 in the First-Run Setup Wizard. You can toggle it anytime under **Settings -> Games & Profiles -> Path of Exile 2**, or set `[poe2] auto_stage_copied_items = true` in `config.toml`; changes apply live without restart.

While enabled on a PoE2 profile (and with `[poe2] enabled = true`), each valid `Ctrl+C` PoE2 item tooltip is staged automatically. Copy item A, item B, then item C and all three are queued in the staging tray back-to-back, so one `F8` or `F9` question or typed chat can compare them without pressing `Ctrl+F10` for each drop.

- Only text that begins with `Item Class:` and includes a `Rarity:` line is staged. URLs, chat, passwords, code, and other non-item text are ignored and never logged. Copies written by Backseat itself, such as Copy raw item or Copy answer, are suppressed so they are not re-staged.
- Non-equippable PoE2 items (currency, waystones, skill gems) are staged in the tray too, while the gear diff card still compares the newest equippable item.
- The tray keeps up to `[screen] max_staged_clips` items (default 4). When full, the oldest clip is evicted first. Copying an item that is already staged is ignored.
- When auto-staging is off, or the active profile is not PoE2, the clipboard watcher does not read clipboard contents. Auto-stage chimes stay silent when voice replies are muted or while Continuous Conversation Mode is active. Manual `Ctrl+F10`, the optional `ptt_clipboard` binding (unbound by default), and `Ctrl+Shift+G` keep working as before.

**Live zone & level tracking**

Backseat reads your current zone, area level, character, level, and deaths from the game's `Client.txt`. On standard Steam and Standalone installs it finds the log automatically with zero setup.

If your game is installed somewhere else, set the path in `config.toml`:

```toml
[poe2]
enabled = true
client_log_path = "D:\\Games\\Path of Exile 2\\logs\\Client.txt"
```

**Active build stage tracking**

When the active prompt has stage headings such as `## Act 1`, `## Act 2`, `## Act 3`, `## Act 4 to Endgame`, `## Early Endgame`, and `## Endgame (Low Life)`, **Live Companion** maps the live `Client.txt` zone and area level to the matching stage. The **Build Guide** row and sub-view show a `Current · Act 2` pill, stage highlights, and an `Up next: Act 3` line, with **Open full guide** jumping to **Character -> Build Guide**.

Area level drives the match when present (1 to 16 Act 1, 17 to 32 Act 2, 33 to 45 Act 3, 46 to 64 Cruel, 65 and up Endgame); zone names are the fallback when area level is missing. You can add explicit level ranges such as `## Early Endgame (Lvl 65-89)` and `## Endgame (Lvl 90+)` to split endgame stages. When the log is disconnected, the profile has no stage headings, or no stage matches, Active Build Notes falls back to the existing build highlights with no badge.

**Gear diff on inspected items**

1. Copy an equippable PoE2 item with `Ctrl+C`.
2. Press `Ctrl+F10` to stage it.
3. A compact comparison card appears above the staging tray. It compares the candidate against the primary equipped item in the same slot (`Ring 1` / `Ring 2` and `Charm 1` to `Charm 3` resolve automatically) and shows the compared slot.
4. Click **Compare** to expand stat deltas and added or removed mod highlights. Green marks upgrades, red marks downgrades, and muted text marks neutral values.
5. Click **Save to Gear** to save the exact staged item text to the Gear Locker without re-reading the clipboard; the card dismisses on success. **Dismiss** hides the card, and `Escape` collapses an expanded card before the handoff dialog and profile menu.

No card and no dock layout shift appear when the clipboard is not an equippable PoE2 item. The comparison runs locally with no LLM calls.

**Edit or swap your build guide**

Manage your build guide right inside **Character -> Build Guide** (add, import, paste, or click **Edit text** / **Preview**), or edit `profiles/poe2.md` directly if you prefer a text editor. Your build guide is yours alone: Backseat never edits it. Whenever you swap or update your active build guide, Backseat keeps your visible chat history on screen and inserts a `"Build guide updated · fresh model context"` divider while starting a fresh model context behind the scenes so future advice immediately reflects your updated guide (unlike **Clear chat history**, which archives the chat and clears the screen). See **Adding a Build Guide** and **Managing Game Profiles** below.

## Equipped Gear & Swap Slots

Keep your equipped PoE2 gear up to date so Backseat can compare drops against what you actually wear. Two simple paths save to the same Gear Locker (`profiles/<key>_gear.md`):

- **Option A: Quick clipboard save (Gear tab):** Hover an equipped item in PoE2 and press `Ctrl+C`, then click **Save from clipboard** on **Character -> Gear**. To save several slots in a row, toggle **Auto-equip on Ctrl+C** on the Gear tab and hover-copy each equipped piece in-game; Backseat saves each item automatically and shows a status banner with one-click **Undo**.
- **Option B: Update via Backseat chat:** Copy an item in PoE2 with `Ctrl+C` (staged automatically when auto-stage is on, or manually with `Ctrl+F10`), or hold `F9` (Talk + Screenshot) while hovering an item tooltip, and ask Backseat in chat to update your gear, for example `"Update my gear with this copied item"` or `"I just equipped this wand"`.

*Power-user hotkey note:* `Ctrl+Shift+G` is no longer shown in the Gear UI to keep the workflow simple, but it remains available as an optional global binding (**Save hovered gear**) under **Settings -> Hotkeys -> More hotkeys** if you want a dedicated keybind.

Chat and voice saves confirm in Live as a chip such as `"Updated Weapon -> Brimstone Weaver"` with an **Undo** button. Rings and charms fill their numbered slots automatically; currency, gems, and other non-equippable items are rejected cleanly.

**Weapon Set 2 swap slots**

The Gear Locker tracks `Weapon` and `Offhand` by default, plus `Weapon Swap` and `Offhand Swap` for PoE2 Weapon Set 2. Ask for the swap slot explicitly, for example "save this wand to Weapon Swap", or pick `Weapon Swap` / `Offhand Swap` when editing the Gear tab. An item without an explicit swap slot still lands in `Weapon` or `Offhand`.

**Remove gear**

Ask by voice, for example "take my second ring out", or remove the slot in the Character view. Removals are recorded in History and can be undone.

## Character View

The **Character** view holds persistent in-game state for PoE2 profiles. Everything here survives restarts, is reloaded into every new chat, and can be edited by voice or by hand.

- **Gear**: shows your equipped slots, including `Weapon Swap` and `Offhand Swap`. Use **Save from clipboard** or toggle **Auto-equip on Ctrl+C** to save copied PoE2 items, click **Ask about this item** to stage a saved item into Live chat, or remove and replace slots here; every change is undoable.
- **Skills & gems**: active skills, spirit gems (persistent buffs that reserve Spirit), meta gems, their supports, and optional levels. When you show the full Skills panel (`G`) in an `F9` question and `memory.auto_capture` is on, Backseat can capture the panel automatically and show a confirmation chip. You can also ask "save my skills" or edit rows inline (add, edit, remove) in the Character view. Only supports that are actually socketed are recorded; nothing is inferred from the build guide.
- **Passives**: Keystones, Notables grouped by Weapon Set 1 and Weapon Set 2, and Ascendancy nodes, with add and remove controls. You can save them from a passive tree screenshot or by voice.
- **Build Guide**: Tab 4 embeds the full build guide workspace with saved guide pills, **Add guide** and **Replace** (upload a guide file or paste build notes), **Edit text** and **Preview**, inline two-step **Remove** confirmation, and **Save**. Swapping or updating an active guide keeps your visible Live chat history and inserts a `"Build guide updated · fresh model context"` divider while starting a fresh model context behind the scenes. **Live Companion -> Build Guide** shows the matched campaign/endgame stage and an **Open full guide** link to this tab.
- **Generic profiles**: **Character** is hidden from the nav rail. Legacy goals, notes, and loadout rows remain stored in `profiles/<key>_character.json` and can still be edited through `backseat-mem` or voice; durable conversational notes live under **Live Companion -> Saved Notes**.
- **Path of Building 2**: parked and hidden by default. There is no Character card, no Settings **PoB2 build XML** row, no file watcher, and no prompt injection. The parser and build service remain compiled behind an internal seam for a later batch.

### Soul, Saved Notes, and Session Handoff

- **Soul** lives under **Settings -> Soul**. It controls Backseat's shared coaching personality across all games, and only you can edit it (Backseat can never modify your Soul). By default it opens a clean visual editor with structured chips:
  - **Tone**: `Calm & Direct`, `Hype & Friendly`, or `Dry & Tactical`
  - **Reply length**: `Short voice`, `Balanced`, or `Detailed`
  - **Spoiler guard**: `No spoilers`, `Light hints`, or `Full info`
  - **Coaching focus** (optional multi-select): `Builds & Gear`, `Boss Mechanics`, `Economy & Crafting`, `Story & Quests`
  - **Custom instructions**: a plain-text box for any personal rules (for example, reminding you to cap chaos resistance before red maps)
  Click **Save** to apply changes live on the next turn without clearing chat history, or use inline two-step **Reset Soul** to restore defaults. Power users can also click the quiet **Edit raw text** link (and **Back to visual editor**) or **Open file** at the bottom to inspect the underlying `SOUL.md` next to `config.toml`. `Escape` cancels an inline confirmation, then returns to Settings overview.
- **On-demand screenshot grounding**: the default Soul notes that Backseat sees only on-demand screenshots, clipboard items or text, voice or typed questions, and saved context, never a live gameplay video feed. The system prompt also includes this grounding line automatically, so Backseat never assumes live video even with a customized Soul.
- **Saved Notes** lives under **Live Companion -> Saved Notes**. It organizes everything Backseat remembers for the current game under plain-English titles:
  - **Key Facts**: always-loaded dated facts about your experience, preferences, and goals, with inline **Edit**, delete, and **Add** controls.
  - **Topic notes**: custom deep notes (click **+ New note** to create one) shown in a clean formatted reader view by default. Click **Edit** to update in plain text, or use the quiet **Edit raw text** toggle for raw editing.
  - **Session Log**: monthly session highlights and milestones, with inline **Add**.
  Use **Search saved notes** to filter across all notes, **Personalize** to start the quick interview, **Undo last** (or one-click **Undo** on Live chips) to revert a recent change, and the quiet **Open folder** link to open the underlying local folder (`profiles/memory/<safe-key>/`). **General Gaming** (`general`) is a lightweight stateless drop-in mode that never saves notes or prompts to personalize; its **Saved Notes** row shows **Stateless** and opens a one-step **Add a game** box whenever you want per-game notes and tailored coaching.
- **Session Handoff** lives under **Live Companion -> Session Handoff**. It shows the four sections written by the last compaction, its age, and a stale badge when it is no longer seeded, with inline two-step **Clear handoff**. Clicking **View handoff** on a compaction divider in chat opens this sub-view in place without leaving Live.
- **Migration and live state**: legacy `## Player Profile` bullets in `profiles/<key>.md` migrate once into **Key Facts** (`MEMORY.md`) on first access without changing a single byte of the prompt file; clearing **Key Facts** never resurrects them. Live state (`Client.txt` zone and deaths, staged `Ctrl+C` items, Gear Diff, parked PoB2 data, `profiles/<key>_character.json`, and `profiles/<key>_gear.md`) is never copied into **Key Facts**.

**Spoken milestone auto-saves**

With `memory.auto_capture = true`, Backseat auto-saves clear, concrete progress milestones you say in voice or typed chat, such as "Okay I got Spark upgraded", "beat Count Geonor", "got Una's Lute", or "I'm going to focus on capping cold res next". Each milestone is captured through the inline `<backseat-mem>` side-channel, stripped before UI and TTS rendering, validated by `MemoryGuardrails`, and appears as a normal Live confirmation chip (for example "Updated skills -> Spark", "Added goal -> ...", or "Added note -> ...") with one-click **Undo**. Fast Q&A questions, hypotheticals, combat chatter, garbled speech, and facts already saved make zero extra tool calls and add zero latency.

**Automatic memory capture and loopback MCP tools**

- A response can end with one hidden `<backseat-mem>{"reason":"...","ops":[...]}</backseat-mem>` side-channel block. Backseat strips it before UI deltas and spoken sentences, validates every op through `MemoryGuardrails`, commits one atomic revision, and offers one-click **Undo** from the Live chip. Pure Q&A, hypotheticals, combat chatter, and already-saved facts produce no block and add no latency.
- The in-app memory server exposes a loopback Streamable HTTP `/mcp` endpoint with 8 typed tools: `backseat_memory_list`, `backseat_memory_read`, `backseat_memory_search`, `backseat_memory_history`, `backseat_character_show`, `backseat_memory_apply`, `backseat_memory_undo`, and `backseat_session_compact`. Tools run directly against `IMemoryService` with zero extra stdio processes.
- Per-provider MCP isolation: `claude` runs `--safe-mode --strict-mcp-config --mcp-config <file>`, `pi` runs `-e builtin:mcp --approve --no-extensions --no-skills --no-prompt-templates --no-themes --no-context-files` with an explicit tool allowlist, and `codex` runs `--ignore-user-config` with `-c mcp_servers.backseat.url=...`. `agy` v1.6.1 has no `--strict-mcp-config` flag and still inherits global MCP servers; see Quick Troubleshooting.

**Adaptive player interview**

An optional interview asks 3 to 4 short, game-tailored questions one at a time by voice (`F8` Talk or `F9` Talk + Screenshot) or typed chat, adapting each follow-up to your previous answer. There are no Beginner / Intermediate / Veteran dropdowns or rigid buckets; facts describe your experience with this game versus adjacent games, build approach, spoiler preferences, and callout style. Start it from:

- Step 5 (**Personalize**) of the First-Run Setup Wizard.
- The **Personalize <Display Name>** card (marked **Recommended**) in the empty Live welcome when the profile has no Key Facts yet. **Skip** remembers the choice in `.backseat-ui-state.json` (zero new `config.toml` fields); populated chats never show this card. Once personalization is done or skipped, an empty Live welcome shows clickable **Try asking** starter prompt chips tailored to your active game.
- **Live Companion -> Saved Notes -> Personalize** (the **Personalize** pill in the Saved Notes header).
- The inline **Created <Display Name>. Want to personalize it with a 3 to 4 question interview?** bar after creating a profile in **Settings -> Games & Profiles**, with **Personalize now** (switches to the new profile if needed and opens Live) or **Skip**.
- Simply saying "interview me", "personalize my profile", or "re-run the interview" in chat.

You can say "skip", "stop", "enough", or "done" at any point to end early and save whatever useful facts you already shared. When the interview finishes, Backseat saves concise dated facts to **Saved Notes -> Key Facts** and shows a **Saved memory** chip with one-click **Undo**. Updating notes hot-reloads the active chat on the next turn without clearing the conversation or archiving the chat. You can also ask Backseat to forget a preference (`memory.forget`), which removes that line and stays undoable.

**Live confirmation chips & Undo**

Each agent or UI change appears under the owning Live chat answer as a confirmation chip, for example "Updated Weapon -> Brimstone Weaver", "Saved 4 skills & 2 notables", "Saved memory", "Saved topic -> boss-notes", or "Logged milestone". Click **Undo** on the chip to revert that revision, including deleting a newly created topic note or restoring prior Key Facts or Session Log entries. More than three chips on one answer collapse into "+N more". A mass removal (3 or more skills removed, or 6 or more passives removed in one batch) asks for confirmation first when `memory.confirm_mass_changes` is on. Undoing a note change never reverts manual build guide edits or conflicts with character or gear revisions, and the conversation stays intact.

**History drawer**

Open **History** from the Character view header to see recent Gear, Skills, Passives, and character revisions with origin, summary, and Undo. Saved Notes edits also have **Undo last** in **Live Companion -> Saved Notes** and one-click chips in Live. Undo restores the prior contents of every file that revision touched. If a newer change also touched that file, Backseat asks you to undo the newer change first; if the older snapshot was pruned by `memory.history_limit`, undo reports that it is unavailable. Every undo is itself a revision, so it can be undone too.

**Corrupt-file recovery**

If a character file cannot be parsed, Backseat never overwrites it: the file is renamed to `<name>.corrupt-<UTC timestamp>` and memory starts empty with a load error card. Click **Restore last saved version** to recover the newest snapshot from History. A hand-edited file is picked up on the next turn and recorded as a recovered revision. Hand edits to `profiles/<key>.md` (the build guide) remain yours to make.

## One Endless Chat per Game Profile

Each game profile has one continuous chat, automatically saved as local JSONL and restored on startup and profile switches. There is no session list to manage, and automatic background compaction keeps the single chat fast and inside the model context window.

**Restore on startup and profile switch**

- The newest unclosed session for the active profile restores into Live behind a quiet `"Earlier in this chat"` divider with a relative timestamp, for example `Earlier in this chat · Yesterday`.
- Restored turns are visual history only. The fresh `agy` session starts at `0 / 20` turns, and restored turns do not count toward the context meter or automatic compaction.
- Chat history persists through restarts and profile switches automatically. Empty sessions create no file until a turn finishes.

**Compact now and Clear chat history**

Manual maintenance lives quietly under **Settings -> AI & Model -> Advanced -> Session limits & compaction**:

- **Compact now** (`Compact chat now`) summarizes the current chat and continues in a fresh context.
- **Clear chat history** (`Chat history`) gives a clean slate through an inline two-step confirmation: click **Clear chat history**, then click **Confirm clear** or **Cancel** on the `Clear this profile's chat?` prompt. There is no modal dialog. Clearing archives the old session (marked closed) and rotates to a fresh JSONL file, so earlier logs stay safely on disk.
- The optional `Ctrl+Shift+R` hotkey is relabeled **Clear chat** under **Settings -> Hotkeys -> More hotkeys**, and `hotkeys.compact_session` remains an optional unbound **Compact chat** hotkey.

**Storage and retention**

- `FileChatSessionStore` saves JSONL files under `<profiles-dir>/.backseat-sessions/<safe-profile-key>/<utc-yyyyMMdd-HHmmss>-<8hex>.jsonl`. Each file starts with a metadata line followed by turn lines and compaction divider lines.
- Backseat keeps up to 50 JSONL files per profile. When a new session starts after the cap, the oldest closed sessions are pruned; the active/unclosed session is never pruned.
- Old logs are never silently deleted or rewritten. Earlier JSONL files remain readable plain text on disk under `<ProfilesDirectory>/.backseat-sessions/`.
- Attachments persist as metadata only (`kind`, `label`, `detail`); raw image bytes and thumbnails are never written to session files.
- A corrupt or truncated JSONL line is skipped with a warning log while valid lines still load. Missing or unreadable files and path traversal attempts fail safely without throwing.

## Session Compaction vs. Reset

Backseat separates two actions that used to be one:

- **Compact now** keeps continuity. It asks the warm session to summarize the live conversation state (current goal, recent decisions, open questions, active warnings) into a small handoff (`profiles/<key>_handoff.md`), recycles the warm session, resets the turn counter to `0 / max_turns`, and keeps your visible Live turns with a "Chat compacted. Handoff saved." divider. In the same single JSON reply the model may include optional `memory_facts` (up to 5 durable preferences or lessons) and `journal_entries` (up to 5 dated milestones): valid new entries graduate into `MEMORY.md` and `journal/YYYY-MM.md` before the session resets while `handoff.md` stays the immediate continuation bridge, and invalid or duplicate entries are skipped without failing compaction. Live game state and facts already in `MEMORY.md` are not copied into the handoff or memory.
- **Clear chat history** (or the optional `Ctrl+Shift+R` **Clear chat** hotkey) gives a clean slate. It starts a fresh session, drops staged items, and archives the handoff to History. Gear and Character Memory are untouched, and the handoff can be restored from History.

**How to compact**

- Click **Compact now** under **Settings -> AI & Model -> Advanced -> Session limits & compaction** when at least 2 turns have been answered and Backseat is idle.
- Say "compact the chat" (or "start a fresh chat but remember where we are"). The agent requests compaction and Backseat compacts right after the answer finishes.
- Let automatic compaction run. With `llm.auto_compact = true`, Backseat compacts in idle time after `compact_at_turns = 16` answered turns or after `compact_idle_seconds = 300` of idle time. This automatic background compaction is the primary way the endless chat stays fast. The hard fallback at `max_turns` or `idle_reset_seconds` still applies if automatic compaction is off or fails.
- Bind `hotkeys.compact_session` to an optional global hotkey if you want manual compaction from the keyboard.

**What happens to a question asked mid-compaction**

Compaction is silent and runs in idle time. If you release push-to-talk while it is still running, Backseat waits up to `compact_barge_wait_ms` (default 2500 ms) for the summary, then cancels compaction and answers you immediately. The previous handoff is kept and the fresh session starts cleanly. A failed compaction leaves the current session alive with the old handoff; the Live divider offers **Retry** and **Reset instead**.

After a successful compaction, Backseat pre-warms the fresh session with a silent seed turn (`llm.compact_prewarm = true`) so the next voice question skips turn-0 prompt ingestion. Profile switches and app close stay instant and never trigger compaction.

## AI Providers: Subscription CLIs, Local LLM & Optional API Keys

Backseat can drive four subscription CLIs with no BYOK required: `agy` (default), `claude` (Claude Code), `codex` (Codex CLI), and `pi`. Set `[llm] provider` in `config.toml` or choose one in Settings. Backseat only launches the selected CLI and never edits global tool configs (`~/.claude`, `~/.codex`, `~/.omp`, `~/.pi`, `~/.gemini`, `~/.agents`); sign in to the CLI you want yourself, then let Backseat resolve it from `PATH` and common install folders. For `codex`, Backseat checks the app-managed `%LOCALAPPDATA%\game-copilot\runtimes\codex\codex.exe` first, so installing Codex from the setup wizard works immediately without restarting Backseat or changing `PATH`, and falls back to a system install when present. No API-key fields or provider-specific binary path keys are used for subscription CLIs.

`agy` keeps the existing shared session workdir. `claude`, `codex`, and `pi` run in isolated per-provider session workdirs under the app session folder and share the local memory tools and workspace confinement, with per-provider CLI write guards and MCP isolation (`agy` `permissions.deny` plus workspace plugin config, `claude` `--safe-mode --strict-mcp-config --mcp-config`, `pi` `-e builtin:mcp --approve --no-extensions --no-skills --no-prompt-templates --no-themes --no-context-files` plus an explicit tool allowlist, `codex` `--sandbox read-only --ignore-user-config` plus `-c mcp_servers.backseat.url`). In **Settings -> AI & Model**, the **Provider** dropdown shows an availability badge (`Installed` or `Not found on PATH`) for the selected CLI. **Live Companion -> Session** has compact Provider and Model selectors for mid-session changes. Switching starts the new provider before closing the old one; if the CLI is missing or fails to start, provider, model, and effort roll back to the previous values, the old provider stays ready, and the error names the selected provider CLI to check.

**Local LLM (Ollama / LM Studio / custom loopback):** The **Provider** dropdown also offers **Local LLM (Ollama / LM Studio)** (`local`) as a zero-account option. Backseat talks only to a loopback OpenAI-compatible server on this PC, so prompts, screenshots, and memory stay local. **Settings -> AI & Model -> Local server** provides a **Server preset** (`Ollama` at `http://localhost:11434/v1`, `LM Studio` at `http://localhost:1234/v1`, or `Custom local`), a **Server URL** field that accepts only loopback hosts (`localhost`, `127.0.0.1`, or `[::1]`; empty uses the Ollama default), and an optional **API key (optional)** row for local servers that need a bearer token; the optional key is stored in Windows Credential Manager and is not required for Ollama or LM Studio. Click **Detect models** or **Test connection** to load `/models` with an empty key; the Model picker lists discovered IDs and also accepts a custom model ID. Use a vision-capable model for screenshots; text-only local models answer without them. Switching between a remote provider and Local LLM is safe: moving to Local LLM replaces a non-loopback `api_base_url` with the default Ollama URL in the same config patch, and moving from Local LLM to a remote provider clears a loopback `api_base_url` and resets a custom local model to the remote provider default.

The **Provider** dropdown also offers three optional HTTP API providers with no local CLI requirement: **Google Gemini (API Key)** (`gemini`), **OpenAI (API Key)** (`openai`), and **OpenRouter (API Key)** (`openrouter`). Paste a key and click **Save** and **Test connection**; **Test connection** verifies the key with a zero-generation-cost model-list request, shows the discovered models, and never writes the key to `config.toml`. Keys live only in **Windows Credential Manager** (`Backseat:` entries) and stay redacted from logs and error messages. Google Gemini uses the `x-goog-api-key` header (never a query-string key), OpenAI and OpenRouter use `Authorization: Bearer`, and OpenRouter adds the `https://github.com/cem-dgny/backseat` attribution header. Newer Gemini keys need a billed Google AI Studio project for **Google Search grounding**, so the toggle (`[llm] gemini_search_grounding`) is off by default and shows a billing note; free-tier Gemini limits reset at midnight Pacific Time and unpaid prompts may be used by Google to improve its models. An optional `[llm] api_base_url` override supports `https://` or loopback `http://` OpenAI-compatible gateways for HTTP API providers. HTTP API providers and Local LLM read `SOUL.md`, `MEMORY.md`, `RESOURCES.md`, and your profile prompt on every session start or compaction, capture automatic memory through the same `<backseat-mem>` side-channel, and support compaction; they have no local shell, filesystem, or MCP tools. Switching between CLI, Local LLM, and HTTP API providers, toggling Search grounding, and changing `api_base_url` apply live with zero restart, and a failed switch rolls provider, model, effort, and API base URL back to the previous values.

## Live Model and Reasoning Effort Switching

You can change the provider, model, or reasoning effort from Settings or from **Live Companion -> Session** without restarting Backseat:

- **Settings -> AI & Model**: pick the **Provider** and a curated preset from the **Model** list for that provider (or type any custom model ID), then pick **Reasoning effort** (`Model default`, `None`, `Low`, `Medium`, `High`, `XHigh`, or `Max`). For Local LLM, choose a **Server preset** or **Server URL**, click **Detect models**, and pick a discovered model (or type a custom ID); the caption reminds you that vision-capable models handle screenshots while text-only models answer without them. Saving the change shows no Restart Required banner.
- **Live Companion -> Session**: use the compact **Provider** and **Model** selectors to switch mid-session, or click **Compact now** to summarize and refresh the chat context. Switching to Local LLM discovers `/models`, auto-selects the first available model (or keeps a confirmed current local model), and rolls back with a friendly hint pointing to **Settings -> AI & Model** if no local server or model is running.

Saving a provider, model, or effort change recycles the warm provider backend with the new CLI flags immediately. The Live header subtitle, context window meter, and Companion context meter retarget to the new provider and model's window on the next snapshot, while Character Memory, the handoff, the visible Live transcript, and staged screenshots or clipboard items are preserved. The next question starts a fresh CLI conversation (the previous CLI conversation is not resumed) seeded with your full profile memory and gear context. Unknown custom model IDs are accepted; context usage then shows token counts without a fabricated percent until the window is known.

## Context Window Meter, System Tray & Testers

- **Context meter**: the Live header shows compact token usage (for example `14.2k · 1%`) with a breakdown tooltip, and **Live Companion -> Session** shows turn count, usage text, and a single 3 px fill bar. Usage resets on clear chat history, profile switch, and compaction.
- **System tray**: set `[ui] minimize_to_tray = true` or `close_to_tray = true` in `config.toml` or **Settings -> System & Health -> Window & tray**. The dark tray icon tooltip shows the current state and profile. Left-click restores the window; right-click opens a menu with Show/Hide, Profile, Start/End Conversation, Stop Speaking (enabled while speaking), Mute voice / Unmute voice, and Exit. With both flags off (default), no tray icon is created and minimize/close behave as before.
- **Appearance & Theme**: choose between two built-in dark themes under **Settings -> System & Health -> Appearance** (persisted as `[ui] theme` in `config.toml`): **Carbon & Cobalt** (default) and **Obsidian Azure**. Switching themes applies live across the entire running app with no restart required.
- **Settings testers**: **Settings -> Voice & Audio** has **Test microphone** with a live level bar and numeric RMS readout plus, in tap mode with VAD ready, a second live speech-probability bar with a threshold marker and percentage readout (`Speech probability: 82%`), **Play chime** on the selected output, and **Test voice** for the draft voice/speed preview. **Settings -> Hotkeys** has **Test hotkeys**, which opens the modeless dark Hotkey Diagnostics window (single instance, focuses when reopened).
- **VAD settings**: in tap mode, **Settings -> Voice & Audio** shows **Voice detector** (`Silero VAD (ignores keyboard noise)` or `RMS volume threshold`), **Speech probability threshold** for VAD with a readiness label (`Silero VAD ready` or the first-use download/fallback note), or the existing RMS threshold row when RMS is selected. Switching to tap mode or VAD, or starting a mic test in tap+VAD, warms the model in the background.

## Settings

**Settings** opens a grouped overview with drill-in sub-pages: **AI & Model**, **Soul**, **Voice & Audio**, **Hotkeys**, **Games & Profiles**, and **System & Health** (which contains **Appearance**, **Window & tray**, **Local engines**, and **Setup wizard**). Changes save automatically, and the header status shows `Changes save automatically`, `Saving...`, `Saved`, `Restart needed`, or `Not saved`. Device changes (`stt.device`, `tts.device`) and PoE2 path or enable changes show the pinned **Restart required** banner with **Restart now**; other settings hot-reload. You can also edit `config.toml` directly. It covers the memory and compaction behavior:

| Setting | Default | Meaning |
| --- | --- | --- |
| `llm.provider` | `agy` | AI provider: subscription CLI (`agy`, `claude`, `codex`, `pi`), zero-account Local LLM (`local`), or optional HTTP API key provider (`gemini`, `openai`, `openrouter`); API keys live only in Windows Credential Manager, never in `config.toml`; applies live from Settings, the setup wizard, or the Companion Provider switcher |
| `llm.model` | `gemini-4-neon-low` | Curated model ID for the active provider or custom ID; applies live from Settings or the Companion Model dropdown |
| `llm.effort` | `""` | Optional reasoning effort (`none`, `low`, `medium`, `high`, `xhigh`, `max`, or empty for model default) mapped per provider; applies live from Settings |
| `llm.gemini_search_grounding` | `false` | Enable Google Search grounding for Gemini API keys; off by default because newer Gemini keys need a billed Google AI Studio project; applies live without restart |
| `llm.api_base_url` | `""` | Optional custom endpoint override: for Local LLM (`local`) only loopback `http://localhost`, `http://127.0.0.1`, or `http://[::1]` URLs are accepted (empty uses the Ollama default); for HTTP API providers `https://` or loopback `http://` gateways are accepted; applies live without restart |
| `llm.auto_compact` | `true` | Compact automatically before the hard recycle limits |
| `llm.compact_at_turns` | `16` | Compact in idle time after this many answered turns (must be at least 2 and less than `max_turns` when `max_turns > 0`) |
| `llm.compact_idle_seconds` | `300` | Compact after this much idle time (`0` disables) |
| `llm.compact_timeout_seconds` | `20` | Maximum time for the summary turn (`5` to `120`) |
| `llm.compact_barge_wait_ms` | `2500` | Maximum time a new voice turn waits for a running compaction (`0` to `10000`) |
| `llm.compact_prewarm` | `true` | Send a silent seed turn after compaction to cut the next turn's time to first token |
| `memory.enabled` | `true` | Master switch for memory tools, Character Memory, and handoff injection |
| `memory.auto_capture` | `true` | Let Backseat save a full Skills panel or passive tree it sees in a screenshot without being asked |
| `memory.confirm_mass_changes` | `true` | Removing 3 or more skills or 6 or more passives in one batch requires confirmation |
| `memory.handoff_max_age_hours` | `72` | Older handoffs are not seeded into new sessions |
| `memory.history_limit` | `50` | Number of revisions kept per profile (`5` to `500`) |
| `hotkeys.compact_session` | `""` | Optional global hotkey to compact the chat (unbound by default) |
| `stt.device` | `"cuda"` | Speech-to-text compute device under **Settings -> Voice & Audio -> Advanced**: **NVIDIA CUDA (GPU)** (`cuda`) or **CPU** (`cpu`); changing it shows the Restart required banner |
| `tts.device` | `"cuda"` | Text-to-speech compute device under **Settings -> Voice & Audio -> Advanced**: **NVIDIA CUDA (GPU)** (`cuda`) or **CPU** (`cpu`); changing it shows the Restart required banner, **CPU** skips cuDNN 9 setup, and CPU-only engines (`pocket_tts`, `supertonic`) ignore it |

All memory and compaction settings hot-reload; `memory.auto_capture` takes effect from the next session. Per-profile `character_file`, `handoff_file`, and `memory_schema` (`poe2` or `generic`) are optional overrides; absent keys derive `profiles/<key>_character.json` and `profiles/<key>_handoff.md`, and an explicit empty string disables that file. Generated files (`SOUL.md`, `profiles/memory/`, `profiles/*_character.json`, `profiles/*_handoff.md`, `profiles/.backseat-history/`, `profiles/.backseat-sessions/`) are gitignored.

**Auto-compact row cleanup**

In the native WPF Settings view, when **Auto-compact chat** (`llm.auto_compact`) is on, the `Max turns` and `Idle reset` rows are hidden because automatic compaction runs before those hard limits. Their saved values remain untouched in `config.toml`. Turning Auto-compact off reveals both rows immediately with their current values so you can edit them.

## `backseat-mem` CLI

Power users and scripts can inspect and change memory with `backseat-mem`. Under a running Backseat it talks to the app's loopback endpoint so the app remains the single writer and the UI updates live; you can also run it offline by hand.

The native .NET build produces `backseat-mem.exe` at `dotnet/src/Backseat.MemCli/bin/Debug/net10.0/backseat-mem.exe` (use `Release` for a Release build). It supports the same commands, flags, JSON output, and exit codes as the Python CLI:

```powershell
dotnet/src/Backseat.MemCli/bin/Debug/net10.0/backseat-mem.exe show
dotnet/src/Backseat.MemCli/bin/Debug/net10.0/backseat-mem.exe apply ops.json --dry-run
dotnet/src/Backseat.MemCli/bin/Debug/net10.0/backseat-mem.exe validate ops.json
dotnet/src/Backseat.MemCli/bin/Debug/net10.0/backseat-mem.exe undo --rev 12
dotnet/src/Backseat.MemCli/bin/Debug/net10.0/backseat-mem.exe history --limit 20
dotnet/src/Backseat.MemCli/bin/Debug/net10.0/backseat-mem.exe memory list
dotnet/src/Backseat.MemCli/bin/Debug/net10.0/backseat-mem.exe memory read boss-notes.md
dotnet/src/Backseat.MemCli/bin/Debug/net10.0/backseat-mem.exe memory search "spoiler"
dotnet/src/Backseat.MemCli/bin/Debug/net10.0/backseat-mem.exe session compact
```

The Python equivalent is:

```powershell
uv run backseat-mem show
uv run backseat-mem show --section character --format text
uv run backseat-mem apply ops.json --dry-run
uv run backseat-mem apply ops.json --confirm
uv run backseat-mem validate ops.json
uv run backseat-mem undo
uv run backseat-mem undo --rev 12
uv run backseat-mem history --limit 20
uv run backseat-mem memory list
uv run backseat-mem memory read boss-notes.md
uv run backseat-mem memory search "spoiler"
uv run backseat-mem session compact
```

- `show`: prints memory for the active profile as one line of JSON by default. `--section all|gear|character|skills|passives|loadout|goals|notes|handoff`, `--raw` for raw files, `--format text` for human-readable output.
- `apply <ops.json>`: applies a JSON op file. `--dry-run` validates without writing; `--confirm` is required for mass-removal batches the guard flags.
- `validate <ops.json>`: schema and validation check only, never writes, and works without Backseat.
- `undo [--rev N]`: reverts the latest undoable revision, or revision `N`. Returns a conflict if a newer change touched the same file.
- `history [--limit N]`: lists recent revisions (default 20, max 100).
- `memory list`: lists Tier 1 `MEMORY.md`, Tier 2 `<topic>.md`, and `journal/YYYY-MM.md` entries for the profile with kind, size, line count, and updated timestamp.
- `memory read <target>`: prints `MEMORY.md`, a topic slug/`<slug>.md`, or `journal/YYYY-MM[.md]`; path traversal is rejected.
- `memory search <query> [--limit N]`: case-insensitive literal substring search across memory files (default limit 20, max 50, snippet capped at 200 characters).
- `session compact`: asks a running Backseat to compact right after the current turn.
- `apply` memory ops: `memory.add`, `memory.replace`, `memory.forget` for Tier 1 `MEMORY.md` (dated, deduped, line/byte capped), plus `memory.topic_write`, `memory.topic_remove`, and `memory.journal_add` for Tier 2. All record history snapshots and support Undo; `soul.*` ops are rejected because `SOUL.md` is owner-controlled.
- Global flags: `--profile KEY` (offline only; a running session's profile is bound and a mismatch is rejected), `--offline` (force direct-file mode), `--config PATH` (offline `config.toml` path, default `./config.toml`).

Stdout is always one line of JSON. Exit code `0` means success (including a no-op); `2` invalid JSON or validation error; `3` needs confirmation; `4` not applicable or state conflict; `5` Backseat unreachable; `6` Backseat is running and holds the owner lock (offline writes only: edit in **Live Companion -> Saved Notes** or the Character view instead); `7` I/O error with nothing changed. Read-only commands (`show`, `validate`, `history`) work offline even while Backseat is running.

## Multi-Screenshot Questions

Stage up to 4 screenshots, then ask one question about all of them:

1. Open the first screen (e.g. skill tree A) and press `Ctrl+F9`.
2. Open the second screen (e.g. skill tree B) and press `Ctrl+F9` again.
3. Ask with `F8` (Talk) or hold `F9` (Talk + Screenshot): "Which of these two skill trees is better?"

Staged screenshots (or clipboard items staged with `Ctrl+F10` or PoE2 `Ctrl+C` auto-stage) attach automatically when you ask with `F8` (Talk) or `F9` (Talk + Screenshot). They go to the model oldest first, followed by the live capture taken when you release `F9`. If the live capture matches the last staged item, it is only sent once. Staged items expire after 90 seconds. Compaction keeps staged items for your next question. You can also drag image files onto the Live view to stage them, and click a staged or sent image thumbnail to inspect it in the lightbox.

## Adding a Build Guide

A build guide can be a downloaded Mobalytics PoE2 guide, a plain text or `.md` file, or notes you paste directly into Backseat. Once you add it under **Character -> Build Guide** (click **Add guide** or **Replace**), Backseat reads it so every gear check and tip matches your actual build. You can also switch between **Preview** and **Edit text** anytime to tweak your guide directly.

Whenever you swap or update your active build guide, Backseat keeps your visible chat history on screen and inserts a `"Build guide updated · fresh model context"` divider while starting a fresh model context behind the scenes. That way your next question uses the updated guide immediately without wiping your screen (unlike **Clear chat history**, which archives the chat and clears the screen).

Here are the easiest ways to add a build guide:

1. **Download a Mobalytics PoE2 build link (First-Run Setup Wizard)**
   - In Step 2 (**Game**) of the Setup Wizard with **Path of Exile 2** selected, paste any public Mobalytics PoE2 build URL (`https://mobalytics.gg/poe-2/builds/...`) and click **Download**.
   - You can also click **Upload guide file** right there to import a local guide file.

2. **Copy-paste any website guide and format it with AI**
   - Open your guide on Mobalytics, Maxroll, or `poe.ninja`.
   - Copy the key sections: main skill, links/supports, passive tree priorities, gear stats, and leveling notes.
   - Paste this 3-line prompt along with the copied guide into ChatGPT, Claude, Gemini, or Backseat:

```text
Turn the build guide below into a clean build.md for my gaming copilot using # and ## headings.
Include Class/Ascendancy, Main Skill & Links, Key Defenses, Gear Priorities, and Leveling Notes (use ## Act 1, ## Act 2, ## Endgame headings if it has stages).
Keep exact skill names, important stats, and short bullet points with no fluff.
```

   - Under **Character -> Build Guide -> Add guide** (or **Replace**), paste the result straight into **Or paste your build notes**, or save it as a plain text file and click **Choose guide file**. Inside that same panel, you can also expand **How do I bring in a guide from a website?** and click **Copy prompt** in one click.

3. **Start from a quick template**
   - Paste these 10 lines into **Or paste your build notes** (or save them in a plain text file) and replace the details with your own:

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

   - You can also open `profiles/poe2.md` in any text editor to see a full working example. For Path of Exile 2, **Path of Building 2 (PoB2)** XML/share-code import is currently parked and hidden by default while text/guide imports are the active way to share your build plan.

## Managing Game Profiles

**One-step Quick Add Game**: to start coaching with per-game notes for any game (such as `Elden Ring`, `Factorio`, or `Red Dead Redemption 2`), type the game name and press `Enter` (or click **Add game**) directly from the **General Gaming** welcome card on Live, the **Profile Switcher** popup in the left sidebar, or the **Live Companion -> Saved Notes** stateless panel. Backseat generates a unique slug key, writes a game-aware starter prompt, initializes your saved notes folder, switches to the new profile, and opens Live with its optional **Personalize** prompt and active **Saved Notes**.

Open **Settings -> Games & Profiles**, or click `+ Manage profiles...` at the bottom of the sidebar profile popup to jump directly to that section. The manager lists every profile with its active badge, schema badge (`PoE2` or `Generic`), key, and row actions:

- **+ New profile**: choose a starter template (`General Gaming`, `Action RPG (PoE2)`, `Souls / Action`, `CRPG / Strategy`, or `Co-op / Shooter`), edit the display name and auto-generated key, adjust the memory schema, optionally edit the prompt, and create the profile immediately or activate it after creation. Keys must start with a lowercase letter or digit, use only lowercase letters, digits, `-`, or `_`, and be at most 32 characters; reserved Windows device names (`con`, `prn`, `aux`, `nul`, `com1` to `com9`, `lpt1` to `lpt9`) are rejected. After creation, a quiet inline bar offers **Personalize now** or **Skip** for the optional 3 to 4 question interview; skipping is stored in `.backseat-ui-state.json`, never in `config.toml`, and creating a profile never opens a modal dialog or auto-starts the interview.
- **Edit**: change the display name and prompt inline. Saving writes `profiles/<key>.md` and updates `[profiles.<key>] display_name` in `config.toml`; prompt edits reload the active prompt and reset the active chat session when needed.
- **Duplicate**: create a copy with a new key and display name. Only the prompt, memory schema, and whisper prompt are copied; gear, character, handoff, history, and session files start fresh.
- **Delete**: click **Delete?**, then **Confirm delete** or **Cancel** inline (no modal dialog). At least one profile must remain, so delete is disabled when only one profile exists. Deleting the active profile switches to the first remaining profile first; deletion removes the `[profiles.<key>]` table and deletes the profile's prompt file only when that file lives strictly inside `profiles/` and is not referenced by another profile. Gear, character, handoff, history, and session files are never deleted.

Profiles are written immediately to `config.toml` and `profiles/<key>.md` in the repository or portable app folder. Prompt files are UTF-8 without a BOM, comments and formatting in `config.toml` are preserved, and a failed validation or write leaves both the file and the running configuration unchanged. `[profiles] active` is only rewritten when the active profile is removed or when a deletion needs to point at a remaining profile.

### Trusted Sites

Each non-stateless game profile keeps a structured list of preferred wikis and build guide sites under **Live Companion -> Trusted Sites** (and while editing a profile in **Settings -> Games & Profiles**). Path of Exile 2 ships with defaults for poe2wiki.net, Mobalytics (`mobalytics.gg/poe-2`), Maxroll (`maxroll.gg/poe2`), and PoE2DB (`poe2db.tw`).

- **Browse & manage**: each site row includes **Open** (opens the site in your browser) and **Remove** buttons.
- **Add a site**: type a site address (for example `poe2db.tw`), add an optional short note, and click **Add**.
- **Restore & power-user editing**: click **Restore default sites** to restore the shipped list for that game, or click the quiet **Edit raw list** button (and **Back to list view**) to edit one site per line directly (stored under `profiles/memory/<safe-key>/RESOURCES.md`).

Saving or restoring updates the active chat right away so Backseat prefers your trusted sites on the next online lookup without restarting. **General Gaming** stays stateless and has no Trusted Sites list; switch to a game profile or use **Add game** to save trusted sites.

## Adding Another Game / Editing Profiles

1. Copy `profiles/general.md` to `profiles/<game>.md` and edit the notes for your game.
2. Add a profile entry to `config.toml`:

```toml
[profiles.<game>]
display_name = "My Game"
prompt_file = "profiles/<game>.md"
whisper_prompt = "game terms, boss names, item names"
```

3. Switch to it in-game with `Ctrl+Shift+P`, or start with `--profile <game>`.

You can also create profiles through **Settings -> Games & Profiles** as described above. Non-PoE2 profiles use the generic memory schema by default (`memory_schema = "generic"`): goals, notes, a short character summary, and a loadout list. Every profile (PoE2 and generic alike) also gets **Saved Notes** under `profiles/memory/<safe-key>/` and shares the global owner-controlled **Soul** (`SOUL.md`) next to `config.toml`. Generic profiles hide **Character** from the nav rail; manage notes under **Live Companion -> Saved Notes** and shared coach identity under **Settings -> Soul**.

## Common Settings in `config.toml`

| What you want | Where / key |
| --- | --- |
| Pick mic / headset | `[audio] input_device`, `[audio] output_device` (substring match, e.g. `"HyperX"`; empty = Windows default) |
| Change hotkeys | `[hotkeys]` (leave a key empty to disable it; mouse side buttons work: `"XBUTTON1"`, `"XBUTTON2"`) |
| Talk and screenshot hotkeys | `[hotkeys] conversation` (default `"F8"`), `ptt_vision` (default `"F9"`); empty disables; `ptt_voice_only` is unbound by default |
| Optional Voice + Clipboard hotkey | `[hotkeys] ptt_clipboard` (unbound by default `""`; existing `"F10"` configs still work; bind or clear under **Settings -> Hotkeys -> More hotkeys**) |
| Controller hotkeys (opt-in XInput) | `[controller_hotkeys]` (`enabled = false`, `device_mode`, `device_slot`, `glyph_style`, `activation_mode`, `hold_threshold_ms`, `voice_trigger_mode`, bindings; **Settings -> Hotkeys -> Controller**; hot-reloads) |
| Choose the LLM provider | `[llm] provider` (subscription CLIs `agy`, `claude`, `codex`, `pi`; zero-account Local LLM `local` for Ollama or LM Studio; or HTTP API providers `gemini`, `openai`, `openrouter`; API keys live only in Windows Credential Manager) |
| Choose the LLM model | `[llm] model` (default `gemini-4-neon-low`; curated presets depend on the active provider, and Local LLM lists `/models` from your server) |
| Choose the voice engine | `[tts] engine` (`"kokoro"` default, `"pocket_tts"`, or `"supertonic"`; switches live without restart) |
| Change voice, language, or speaking speed | `[tts] voice` (Kokoro, e.g. `af_heart`, `af_bella`, `am_fenrir`), `[tts] pocket_voice` (Pocket TTS, default `alba`), `[tts] supertonic_voice` (default `F1`), `[tts] supertonic_lang` (default `en`), `[tts] supertonic_steps` (default `5`), `[tts] speed` (Kokoro and Supertonic 3 only; all apply live without restart) |
| Mute spoken replies | `[audio] tts_muted` (default `false`; Replay still speaks on demand) |
| Turn audio cues off or change volume | `[audio] chimes_enabled`, `[audio] chimes_volume` |
| Appearance theme | `[ui] theme` (**Carbon & Cobalt** default or **Obsidian Azure**; **Settings -> System & Health -> Appearance**; switches live without restart) |
| Window, Companion, and profile state | `.backseat-ui-state.json` next to `config.toml` (`--profile` overrides saved profile) |
| Reset or compact after N turns or idle time | `[llm] max_turns = 20`, `[llm] idle_reset_seconds = 600`, `[llm] auto_compact`, `compact_at_turns`, `compact_idle_seconds` |
| Memory and auto-capture toggles | `[memory] enabled`, `auto_capture`, `confirm_mass_changes`, `handoff_max_age_hours`, `history_limit` |
| Global Soul and per-game Saved Notes | `<ConfigDirectory>/SOUL.md` and `profiles/memory/<safe-key>/{MEMORY.md, <topic>.md, journal/YYYY-MM.md}` (gitignored; zero new `config.toml` keys) |
| Tap-to-talk and silence tuning | `[audio] recording_mode = "tap_silence"`, `silence_stop_ms`, `silence_threshold_rms`, `min_speech_ms`, `no_speech_timeout_ms` |
| Voice activity detector and threshold | `[audio] silence_detector = "vad"` (Silero VAD, default) or `"rms"`, `vad_threshold = 0.5` (`0.1` to `0.95`); both hot-reload without restart |
| Typed replies voice toggle | `[ui] speak_typed_replies` (default `false`) |
| Tray behavior | `[ui] minimize_to_tray`, `[ui] close_to_tray` (default `false`) |
| Start on a specific game | `[profiles] active = "poe2"` |
| Manage profiles in the app | **Settings -> Games & Profiles**, or `+ Manage profiles...` in the sidebar profile popup |
| PoE2 clipboard auto-stage | `[poe2] auto_stage_copied_items` (on by default after fresh PoE2 onboarding; hot-reloads; **Settings -> Games & Profiles -> Path of Exile 2**) |
| Speech compute devices | `[stt] device`, `[tts] device` (**NVIDIA CUDA (GPU)** `"cuda"` or **CPU** `"cpu"`; **Settings -> Voice & Audio -> Advanced**; restart required) |
| PoB2 local build sync | Parked and hidden by default; `[poe2] pob2_build_path` is ignored until the feature is re-enabled in a later batch |

## Quick Troubleshooting

- **Screenshots are black:** run the game in **Borderless Windowed** mode.
- **Wrong mic or headset:** pick it under **Settings -> Voice & Audio**, or run `Backseat.App.exe --list-devices` and put part of the device name in `[audio] input_device` or `output_device`.
- **Error tone on `Ctrl+F10` or optional `Ctrl+Shift+G`:** make sure your clipboard isn't empty (`Ctrl+C` first); for Gear Locker saves, currency, gems, and non-equippable items are ignored.
- **Voice or chat gear save did not stick:** confirm the item tooltip was fully visible on screen (for `F9`), or that the copied item was staged with `Ctrl+C` or `Ctrl+F10` before you asked with `F8` or `F9`, or use **Save from clipboard** / **Auto-equip on Ctrl+C** directly on **Character -> Gear**. Check the slot name if you meant Weapon Set 2 (`Weapon Swap` / `Offhand Swap`).
- **First startup is slow:** Kokoro, Pocket TTS, or Supertonic 3 models are downloading and Whisper is warming up; later starts are fast.
- **Pocket TTS will not speak or shows Not downloaded:** open **Settings -> Voice & Audio**, keep `Kyutai Pocket TTS` selected, and click **Download** (or retry after checking your connection); Pocket TTS needs ~132 MB of core weights plus ~6 MB per voice and never uses CUDA or cuDNN. Switch back to `Kokoro-82M` to speak immediately with the default engine.
- **Supertonic 3 will not speak or shows Not downloaded:** open **Settings -> Voice & Audio**, keep `Supertonic 3` selected, and click **Download** (or retry after checking your connection); Supertonic 3 needs ~398 MB of FP32 ONNX core weights plus ~0.3 MB for the selected voice, runs CPU-only, and never uses CUDA or cuDNN. Check `%LOCALAPPDATA%\game-copilot\models\supertonic-3\LICENSE` for the cached OpenRAIL-M terms. Switch back to `Kokoro-82M` to speak immediately with the default engine.
- **The copilot seems confused or stuck in an old topic:** open **Settings -> AI & Model -> Session & compaction** (or **Live Companion -> Session**) and click **Compact now** to keep track of what you were doing, or click **Clear chat history** (or press `Ctrl+Shift+R`) to start fresh.
- **A Character tab shows a load error:** the file was set aside as `<name>.corrupt-<timestamp>`; use **Restore last saved version** to recover from History, or edit memory by voice. The corrupt file is never overwritten.
- **`backseat-mem apply` exits 6:** Backseat is running and owns the memory files; apply the change through **Live Companion -> Saved Notes** or while Backseat is closed. Exit 3 means a mass removal needs `--confirm`.
- **Saved Notes or Soul edits are missing:** check **Settings -> Soul** (and click **Open file** if you want to inspect `SOUL.md` next to `config.toml`), or check **Live Companion -> Saved Notes** (**Key Facts** loads every turn while topic notes and **Session Log** load on demand). Remember `soul.*` ops are rejected because only you can edit Backseat's Soul.
- **Local LLM server not reachable or no models:** start Ollama or LM Studio on this PC, open **Settings -> AI & Model -> Local server**, confirm the **Server URL** uses a loopback host (`localhost`, `127.0.0.1`, or `[::1]`), then click **Detect models** or **Test connection**. Load a model in Ollama or LM Studio first. Use a vision-capable model for screenshots; text-only models answer without them. If the local server requires a token, use the optional **API key (optional)** row.
- **`agy` idle RAM from inherited global MCP servers:** `agy` v1.6.1 has no `--strict-mcp-config` flag, so it inherits global `~/.gemini/config/mcp_config.json` servers such as `gtasks-mcp` (extra `node.exe` child processes). Backseat never edits global config; run `agy mcp disable <name>` for unused servers to lower idle memory, or switch to `claude`, `pi`, `codex`, or local mode for strict per-session MCP isolation.

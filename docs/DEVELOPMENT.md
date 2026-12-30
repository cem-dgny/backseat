# Building, Architecture & Configuration

This guide covers building Backseat from source, running verification tests, publishing portable Windows releases, speech engine runtimes, AI provider CLI details, and `config.toml` configuration.

Backseat is free & source-available under the **PolyForm Noncommercial 1.0.0** license ([LICENSE](../LICENSE)) for personal, non-commercial use, with an explicit Content Creator Permission for monetized streams and videos.

For everyday usage, hotkeys, voice setup, and troubleshooting, see the [User Manual](../USER_MANUAL.md).

## Solution Layout

The native Windows desktop app lives in `dotnet/Backseat.sln` (.NET 10 + Pure WPF, no Python, Node, or WebView2 runtime required):

- `dotnet/src/Backseat.Core`: configuration (`config.toml`), profile management, LLM providers, memory/Soul/handoff services, PoE2 parsers, and session storage.
- `dotnet/src/Backseat.Windows`: Win32 hotkeys, passive XInput controller polling, audio capture/playback, screen capture, clipboard helpers, and Windows Credential Manager integration.
- `dotnet/src/Backseat.Speech`: in-process speech engines (`Whisper.net` STT, `KokoroSharp` TTS, Kyutai Pocket TTS, Supertonic 3, Silero VAD) and CUDA/cuDNN bootstrap.
- `dotnet/src/Backseat.MemCli`: standalone `backseat-mem` CLI for inspecting, applying, validating, and undoing memory revisions.
- `dotnet/src/Backseat.App`: Pure WPF desktop application, ViewModels, tray integration, and First-Run Setup Wizard.
- `dotnet/tests/`: xUnit and STA UI test suites.

See [CODE_MAP.md](CODE_MAP.md) for the auto-generated structural map of interfaces, ViewModels, and source folders.

## Build & Run (.NET 10)

### Visual Studio

1. Install the .NET 10 SDK and the **.NET desktop development** workload (Visual Studio 2022 17.14+ or newer).
2. Open `dotnet/Backseat.sln`, set `Backseat.App` as the startup project, and press **F5**.
3. Logs write to `%LOCALAPPDATA%\game-copilot\logs\backseat.log` (and unhandled crashes to `crash.log`).

### Terminal

```powershell
dotnet run --project dotnet/src/Backseat.App
```

In a Debug build, the executable is written to `dotnet/src/Backseat.App/bin/Debug/net10.0-windows/Backseat.App.exe`.

### CLI Flags

```powershell
Backseat.App.exe --config <path>          # load a specific config.toml
Backseat.App.exe --profile <name>         # start on a [profiles.<name>] key
Backseat.App.exe --test-hotkeys [seconds] # hotkey VK diagnostics (default 10 s)
Backseat.App.exe --list-devices           # list audio input and output devices
Backseat.App.exe --version                # print application version
Backseat.App.exe --help                   # print usage and exit
```

When launched from a terminal, `--help`, `--version`, `--list-devices`, and invalid-argument errors print plain text to that console. From Explorer (no attached console), they fall back to message dialogs.

## Verification & Tests

Run the .NET verification gate (builds with `-warnaserror`, runs xUnit/STA tests excluding live integration/CUDA traits, and scans for `U+2014` em dashes):

```powershell
powershell -ExecutionPolicy Bypass -File scripts/verify-dotnet.ps1
```

Useful switches: `-SkipBuild`, `-SkipTests`, `-SkipEmDash`, `-TestFilter`, `-Configuration`.

## Portable Windows Release

Build a portable Windows x64 release (staged folder plus zip) with [scripts/publish-dotnet.ps1](../scripts/publish-dotnet.ps1):

```powershell
powershell -ExecutionPolicy Bypass -File scripts/publish-dotnet.ps1
powershell -ExecutionPolicy Bypass -File scripts/publish-dotnet.ps1 -SkipVerify -SelfContained:$false
```

What the publish script does:

- Runs `scripts/verify-dotnet.ps1` unless `-SkipVerify` is passed.
- Publishes `Backseat.App` and `backseat-mem` into `dist/Backseat-win-x64/`.
- Bundles `config.example.toml`, `README.md`, `USER_MANUAL.md`, `LICENSE`, `THIRD_PARTY_NOTICES.md`, `profiles/poe2.md` (from `profiles/poe2.template.md`), `profiles/general.md`, and `Assets/Backseat.ico`.
- Writes `dist/Backseat-<version>-win-x64.zip` and prints the staged folder, archive path, file count, sizes, SHA-256 checksum, and build mode. Verify with `Get-FileHash dist/Backseat-<version>-win-x64.zip -Algorithm SHA256`.
- The default self-contained build needs no .NET runtime on the target PC; `-SelfContained:$false` produces a smaller framework-dependent zip requiring the .NET 10 Desktop Runtime.
- User data (`config.toml`, `SOUL.md`, `profiles/*_gear.md`, character files, handoffs, and session logs) is never included in the zip.

## Native Speech Runtimes & Model Caches

Model weights and NVIDIA cuDNN are never bundled in the repository or release zip; they download on demand into `%LOCALAPPDATA%\game-copilot\`:

- **STT (Whisper)**: `Whisper.net` `1.9.1` CUDA runtime with `large-v3-turbo-q5_0` GGML model cached under `%LOCALAPPDATA%\game-copilot\models\whisper`.
- **TTS (Kokoro-82M, default)**: `KokoroSharp` `0.8.5` with `Microsoft.ML.OnnxRuntime.Gpu` `1.32.0` (CUDA 13), using `kokoro-v1.0.onnx` and voices under `%LOCALAPPDATA%\game-copilot\models\kokoro`.
- **TTS (Kyutai Pocket TTS, optional CPU)**: `[tts] engine = "pocket_tts"`. Downloads ~132 MB INT8 ONNX weights plus ~6 MB per voice (exact byte length and SHA-256 verified) into `%LOCALAPPDATA%\game-copilot\models\pocket-tts\english_2026-04`. Runs 100% on CPU (0 MB VRAM, ~250-350 MB RAM, 4-thread cap, English-only, 10 voices, default `alba`, ~200-350 ms first PCM chunk). Speed slider does not apply.
- **TTS (Supertonic 3, optional CPU)**: `[tts] engine = "supertonic"`. Downloads ~398.7 MB (~398.4 MB FP32 ONNX core + `LICENSE` + ~0.29 MB voice style JSON, exact byte length and SHA-256 verified) into `%LOCALAPPDATA%\game-copilot\models\supertonic-3`. Runs 100% on CPU (0 MB VRAM, ~550-750 MB peak RAM, 4-thread cap, 44.1 kHz mono float32 resampled by `WasapiPlayer`). Supports 31 languages plus `na` (`[tts] supertonic_lang`, default `"en"`), expressive tags (`<laugh>`, `<breath>`, `<sigh>`), native speed (`[tts] speed`, default `1.08`, range `0.5` to `2.0`), denoising steps (`[tts] supertonic_steps`, default `5`, range `3` to `20`), and 10 voices (`M1`-`M5`, `F1`-`F5`, default `F1`).
- **Silero VAD**: tap-to-talk defaults to CPU-only Silero VAD v5 (`silero_vad.onnx`, ~2 MB, SHA-256 verified) under `%LOCALAPPDATA%\game-copilot\models\vad`. Only downloads when tap mode with `silence_detector = "vad"` is active.
- **CUDA 13 & cuDNN 9**: requires CUDA 13 runtime DLLs (`cudart64_13.dll`, `cublas64_13.dll`, `cublasLt64_13.dll`) from the app folder, `CUDA_PATH`, or `PATH`. When `tts.device = "cuda"` with Kokoro and cuDNN 9 is missing, Backseat downloads NVIDIA's cuDNN 9.29.0.40 CUDA 13 archive into `%LOCALAPPDATA%\game-copilot\runtime\cudnn9-cuda13`. Setting both STT and TTS to `cpu` (or selecting a CPU-only TTS engine) skips CUDA/cuDNN setup entirely. Each engine falls back to CPU if CUDA fails to initialize.

See [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md) for full model licenses and use restrictions.

## AI Providers, Write Guards & Memory MCP

Backseat supports four subscription CLIs (`agy`, `claude`, `codex`, `pi`), a zero-account Local LLM provider (`local`: Ollama / LM Studio / custom loopback), and three optional HTTP API providers (`gemini`, `openai`, `openrouter`), all switchable live without restart.

### Subscription CLIs

Backseat never edits global tool configs (`~/.claude`, `~/.codex`, `~/.omp`, `~/.pi`, `~/.gemini`, `~/.agents`). `agy` uses its shared session workdir; `claude`, `codex`, and `pi` use isolated per-provider session workdirs under the app session folder. For `codex`, Backseat checks the app-managed `%LOCALAPPDATA%\game-copilot\runtimes\codex\codex.exe` first, then falls back to a system install.

Write guards and loopback Streamable HTTP `/mcp` isolation per provider:

- **`agy`**: blocks `write_file(...)` on `SOUL.md`, `profiles/`, and `profiles/memory/` via `--settings` `permissions.deny`; connects to `/mcp` via workspace plugin config (`.agents/plugins/backseat/`). Note: `agy` v1.6.1 has no `--strict-mcp-config` flag and inherits global MCP servers; disable unused ones with `agy mcp disable <name>`.
- **`claude`**: `--safe-mode --strict-mcp-config --mcp-config <file> --tools Read,Bash,WebSearch --disallowedTools Write,Edit,NotebookEdit`.
- **`pi`**: `-e builtin:mcp --approve --no-extensions --no-skills --no-prompt-templates --no-themes --no-context-files --tools read,bash,powershell,grep,find,ls,mcp__backseat__*` (project MCP config stays inside the session workdir, never `~/.pi`).
- **`codex`**: `--sandbox read-only --ignore-user-config` with `-c mcp_servers.backseat.url=...`.

The loopback `/mcp` endpoint exposes 8 typed tools directly against `IMemoryService` (zero extra stdio processes): `backseat_memory_list`, `backseat_memory_read`, `backseat_memory_search`, `backseat_memory_history`, `backseat_character_show`, `backseat_memory_apply`, `backseat_memory_undo`, and `backseat_session_compact`.

### Local LLM & Optional HTTP API Providers

`local` is a zero-account provider for OpenAI-compatible servers on this PC:

- **Loopback-only boundary**: only `http://localhost`, `http://127.0.0.1`, or bracketed loopback IPv6 `http://[::1]` URLs are accepted (with an optional port). User info, queries, fragments, redirects, numeric/hex aliases, and non-loopback hosts are rejected; redirects from the local server are never followed.
- **Server presets and URL**: defaults to `http://localhost:11434/v1` (Ollama) with an `http://localhost:1234/v1` (LM Studio) preset or a custom loopback URL in `[llm] api_base_url`. Empty `api_base_url` uses the Ollama default.
- **Models and optional key**: discovery reads `GET /models`; Settings **Detect models** and **Test connection** work without an API key. An optional bearer token can be saved in Windows Credential Manager under the local provider secret. Use a vision-capable model for screenshots; text-only models answer without them.
- **Safe switching**: Settings and Companion replace a non-loopback `api_base_url` with the Ollama default when switching to `local`, and clear a loopback `api_base_url` plus custom local model when switching from `local` to a remote provider in the same config patch. Companion auto-selects the first discovered local model or rolls back with a hint pointing to **Settings -> AI & Model**.
- **No local shell or MCP tools**: the local provider uses the OpenAI-compatible HTTP transport, reads `SOUL.md`, `MEMORY.md`, `RESOURCES.md`, and the profile prompt, and uses the inline `<backseat-mem>` side-channel for automatic memory capture.

`gemini`, `openai`, and `openrouter` call each provider's REST API directly with zero local shell or MCP tools:

- API keys are stored exclusively in **Windows Credential Manager**, never in `config.toml`, UI state, memory, or logs (and logs redact accidental key text).
- Google Gemini uses `x-goog-api-key`; OpenAI and OpenRouter use `Authorization: Bearer` (OpenRouter adds the `https://github.com/cem-dgny/backseat` attribution header).
- `[llm] gemini_search_grounding` defaults to `false` because newer Gemini keys require a billed Google AI Studio project for Search grounding.
- `[llm] api_base_url` supports `https://` or loopback `http://` OpenAI-compatible gateways for HTTP API providers, and loopback-only `http://` URLs for `local`.
- HTTP API providers load `SOUL.md`, `MEMORY.md`, `RESOURCES.md`, and the profile prompt on start/compaction, and use the inline `<backseat-mem>` side-channel (stripped before UI/TTS and routed through `MemoryGuardrails`) for automatic memory capture.

## Configuration Reference (`config.toml`)

On first run, [config.example.toml](../config.example.toml) is copied to `config.toml`. Relative paths resolve against the folder containing `config.toml`. Window bounds, Companion visibility/width, and the active profile persist in `.backseat-ui-state.json` (gitignored); `--profile <key>` always overrides the saved profile.

### Profile Table Example

```toml
[profiles]
active = "poe2"

[profiles.poe2]
display_name = "Path of Exile 2"
prompt_file = "profiles/poe2.md"     # owner-only system prompt
gear_file = "profiles/poe2_gear.md"  # written by Gear Locker (Ctrl+Shift+G or voice)
whisper_prompt = "Path of Exile 2, PoE2, Exalted Orb, Divine Orb, ..."
```

- `character_file` and `handoff_file` default to `profiles/<key>_character.json` and `profiles/<key>_handoff.md` (set `""` to disable).
- `SOUL.md` lives next to `config.toml` (gitignored, owner-only, injected as `[SOUL]` ahead of the profile prompt).
- Two-tier memory lives under `profiles/memory/<safe-key>/` (`MEMORY.md`, `<topic>.md`, `journal/YYYY-MM.md`, `RESOURCES.md`).
- Chat history saves as local JSONL under `profiles/.backseat-sessions/<safe-profile-key>/` (up to 50 files per profile, attachment metadata only).

### Staging & Screen Limits (`[screen]`)

- `max_staged_images`: max staged screenshots (default `4`)
- `max_staged_clips`: max staged clipboard items (default `4`)
- `staging_ttl_seconds`: expiry window for staged items (default `90`)
- `dedupe_live_capture`: skip duplicate live capture when it matches the last staged item

For the full table of `[llm]`, `[audio]`, `[hotkeys]`, `[controller_hotkeys]`, `[tts]`, `[stt]`, `[memory]`, `[ui]`, and `[poe2]` settings, see [Common Settings in `config.toml`](../USER_MANUAL.md#common-settings-in-configtoml).

## Legacy Python Reference

The .NET app operates in place on the same `config.toml` and `profiles/` directory as the legacy Python prototype (if present in a development checkout):

```powershell
uv sync
uv run backseat --list-devices
uv run backseat-ui              # desktop companion window
uv run backseat                 # headless terminal mode
uv run backseat --profile general
uv run pytest -v
```

Supported legacy flags: `--ui`, `--no-window`, `--ui-port <port>`, `--config <path>`, `--profile <name>`, `--list-devices`.

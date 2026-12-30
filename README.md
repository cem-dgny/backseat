# Backseat

A lightweight Windows voice and screen co-pilot for PC games. Press one key or a controller chord to ask about what is on your screen and hear a quick spoken answer without tabbing out.

> **Strictly read-only:** Backseat adds no game overlays, reads no game memory, injects no DLLs, and performs no gameplay automation. It only captures a screenshot, clipboard text, or log line when you ask.

![Backseat Live View showing a Path of Exile 2 coaching session and live companion panel](docs/screenshots/01-live-chat.png)

## Highlights

- **One-key voice + screen questions**: Talk hands-free (`F8`), hold to ask with a screenshot (`F9`), stage extra screenshots or items (`Ctrl+F9` / `Ctrl+F10`), or enable passive XInput controller chords (Xbox, PlayStation, Nintendo).
- **Fast local speech**: Offline GPU or CPU speech-to-text (`Whisper`) and local streaming text-to-speech (`Kokoro-82M`, `Kyutai Pocket TTS`, or `Supertonic 3`) with instant barge-in.
- **Simple AI setup**: 1-click **Sign in with ChatGPT** (Plus, Pro, Team, or Enterprise) in the first-run wizard, auto-detection for existing `agy`, `claude`, `codex`, or `pi` installs, a quiet **Local LLM** option, or optional API keys (Gemini, OpenAI, OpenRouter) stored only in Windows Credential Manager.
- **Zero-account local models**: Connect **Ollama** (`http://localhost:11434/v1`), **LM Studio** (`http://localhost:1234/v1`), or a custom loopback server with no account and no cloud calls. Local LLM is loopback-only for privacy; use a vision-capable model for screenshots, since text-only models answer without them.
- **Per-game profiles and memory**: One-step Quick Add Game, editable Markdown prompts, local two-tier memory with one-click Undo, customizable `SOUL.md` coach style, and per-game trusted wiki links.
- **Path of Exile 2 helpers**: Live `Client.txt` zone and build-stage tracking, `Ctrl+C` gear locker with item diff cards, voice gear saves, and `build.md` guide support.
- **Native Windows desktop app**: Pure `.NET 10` WPF application with no Python, Node, or WebView2 runtime required.

## Screenshots

### First-Run Setup Wizard
Connect ChatGPT, an existing Antigravity (`agy`), Claude Code, Codex, or `pi` install, a local Ollama or LM Studio model, or an optional API key in one guided flow.

![Backseat First-Run Setup Wizard showing provider-neutral AI connection options](docs/screenshots/03-first-run-onboarding.png)

### Coaching Style & Soul
Tune tone, spoken reply length, spoiler guard, focus areas, and custom coaching rules across all games without editing raw Markdown.

![Backseat Soul settings showing structured tone, reply length, spoiler guard, and coaching focus controls](docs/screenshots/02-companion-soul.png)

### Local Voice Models & Audio
Switch live between offline `Kokoro-82M`, `Kyutai Pocket TTS`, and `Supertonic 3` voice engines with built-in mic and voice testing.

![Backseat Voice and Audio settings showing the local TTS model picker and voice controls](docs/screenshots/04-settings-voice-themes.png)

## Quick Start

1. **Get Backseat**
   - **Recommended (1-click installer, Windows 10/11, no admin rights):** Download and run `Backseat-<version>-Setup.exe` from [Releases](https://github.com/cem-dgny/backseat/releases). Installs per-user into `%LOCALAPPDATA%\Backseat` with a Start Menu shortcut and preserves your config, memory, and customized profiles on upgrade.
   - **Portable ZIP:** Download and extract `Backseat-<version>-win-x64.zip` from [Releases](https://github.com/cem-dgny/backseat/releases) and launch `Backseat.App.exe`.
   - **Windows SmartScreen & verification:** Unsigned free & source-available alpha: if Windows SmartScreen says "Windows protected your PC", click **More info** -> **Run anyway**, or verify GitHub Actions build provenance with `gh attestation verify Backseat-<version>-Setup.exe --repo cem-dgny/backseat`.
   - **Build from source** with the [.NET 10 SDK](https://dotnet.microsoft.com/download):

   ```powershell
   git clone https://github.com/cem-dgny/backseat.git
   cd backseat
   dotnet run --project dotnet/src/Backseat.App
   ```

2. **Connect an AI provider**
   On a fresh PC, the **First-Run Setup Wizard** walks you through signing in with ChatGPT, connecting an existing coding CLI, using a local Ollama or LM Studio model, or pasting an optional Gemini / OpenAI / OpenRouter API key. Existing installs skip straight to Live.

3. **Pick a voice and game profile**
   Choose `Kokoro-82M`, `Kyutai Pocket TTS`, or `Supertonic 3` under **Settings -> Voice & Audio**, and pick or add your game from the sidebar profile switcher.

4. **Start talking**
   - `F8` to toggle hands-free **Continuous Conversation Mode**
   - `F9` (hold) for **Talk + Screenshot**
   - `Ctrl+F9` / `Ctrl+F10` to stage extra screenshots or copied items
   - `Ctrl+Shift+X` to stop speaking (or turn on controller chords under **Settings -> Hotkeys -> Controller**)

## Documentation & Guides

| Guide | What is inside |
| --- | --- |
| [User Manual](USER_MANUAL.md) | Full feature walkthrough: hotkeys, controller bindings, voice engines, memory & Soul, Path of Exile 2 workflow, settings, `backseat-mem` CLI, and troubleshooting |
| [Build Guide (`build.md`)](docs/BUILD_GUIDE.md) | How to create a `build.md` from Mobalytics, Maxroll, or `poe.ninja`, copyable 3-line prompt, starter template, and stage headings |
| [Building & Configuration](docs/DEVELOPMENT.md) | Solution layout, build/test/publish commands, CLI flags, speech runtimes, AI provider details, and `config.toml` reference |
| [Code Map](docs/CODE_MAP.md) | Auto-generated structural map of interfaces, ViewModels, and source folders |

## License & Notices

Backseat is free & source-available under **PolyForm Noncommercial 1.0.0** ([LICENSE](LICENSE)) for personal, non-commercial use. It includes an explicit **Content Creator Permission** allowing individuals to run Backseat on monetized Twitch, YouTube, Kick, TikTok, and similar streams and videos, while prohibiting commercial redistribution, reselling, or paid subscription wrappers.

AI model weights and optional CUDA/cuDNN libraries are downloaded on demand at runtime into `%LOCALAPPDATA%\game-copilot` and are never bundled in this repository or release zips. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for library and model notices, including Kokoro-82M (Apache-2.0), Kyutai Pocket TTS (CC BY 4.0), Supertonic 3 by Supertone Inc. (BigScience OpenRAIL-M), Whisper, and OpenAI Codex.

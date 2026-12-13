# talkto

A voice-first note taker and dictation tool for Windows 11: a Google Keep style notes app where you can also just **talk**. Hold a key and your words are typed into whatever app you are using; or press record and they become a note. Speech is transcribed **on your PC**. No account, no cloud, nothing leaves the machine unless you turn on the optional AI cleanup.

Native (WinUI 3, Native AOT), not Electron. The app ships **without any speech model**: you download the ones you want from inside it.

## What it does

- **Notes** (home screen): Keep's masonry card grid with colours (light and dark variants), pinned notes, checklists, pictures (paste, drop or pick), labels, archive, trash (emptied after 7 days), search and filters, multi-select, undo, grid or list view, Markdown export. Light, dark or follow Windows.
- **Voice notes**: press record (or hold the hotkey while talkto is in front) and a note appears with your words, the recording, and **how it sounded**: with the Kitten Small and Medium models the text shows emotion and delivery as tinted words, emphasis as weight, pauses and sounds (sighs, laughs) as marks, plus the accent. A glass **orb** on the Notes page reacts to your voice (rim crackle, dust) and shifts colour to the tone it heard.
- **Dictate anywhere**: hold Ctrl+Win (configurable), speak, release: the text is pasted into the focused app and your clipboard is restored. **Hands-free**: press the shortcut twice quickly and it keeps recording until you press it again or click the capsule.
- **Ink capsule**: a small dark capsule that appears only while you dictate in another app (nothing on screen at idle). See DESIGN.md.
- **Models**: a page to download, switch and remove speech models (Kitten Tiny, Small, Medium today; Whisper Turbo, Parakeet and Qwen3 where their runner is built, see below). Nothing is bundled.
- **History**, **word list** (find-and-replace after transcription), tray icon, optional start with Windows, optional AI cleanup through any OpenAI-compatible API (off by default).
- **Light on resources**: nothing runs at idle; the speech model unloads after 5 idle minutes; the orb only draws while the Notes window is in front.

## Requirements

Windows 11 x64, about 1.5 GB free RAM while the model is loaded. No GPU needed. To build: .NET 10 SDK, Visual Studio 2022 Build Tools (C++ workload), CMake 3.28+, Git.

## Build and install

```powershell
# 1. Build the speech engine (about 15 min the first time; Visual Studio 2022, not 2026)
pwsh scripts\engine-setup.ps1

# 2. Publish a Native AOT build, install for the current user, add a Start menu shortcut
pwsh scripts\install.ps1 -Launch

# 3. Open Models in the app and download a speech model (Kitten Small is about 580 MB)
```

Installs to `%LOCALAPPDATA%\Programs\talkto`. Settings, history and audio live in `%LOCALAPPDATA%\talkto`.

## Develop

```powershell
dotnet test --project tests\Talkto.Core.Tests        # unit tests (storage, word list, export, hotkeys, engine client...)
dotnet build src\Talkto.App -c Debug -p:Platform=x64
```

`CLAUDE.md` has the stack, rules and engine notes. `docs/results/` has measured benchmarks. `docs/plans/` has the original plan.

## How it works

```
hotkey hook or Record -> 16 kHz mono -> local engine (127.0.0.1, random port) -> word list -> paste into the focused app
                                                                  \-> a note (when you recorded in talkto)
                                                  \-> SQLite history + notes, WAV files
```

The engine is [KittenML/multimodal.cpp](https://github.com/KittenML/multimodal.cpp), run as a child process tied to the app (it dies with it). Models are downloaded by the engine from Hugging Face on request (`multimodal pull`).

## Notes

- Dictating into an app that runs as administrator needs talkto to run as administrator too (Windows blocks input into elevated windows).
- The tray menu uses the native Windows menu.
- Kitten-ASR's Windows CPU build is not documented upstream; `scripts/engine-setup.ps1` follows the engine's own packaging recipe and adds the fixes it needed.
- The glass orb is an original renderer inspired by the "Crystalized Ball" on React Bits; see THIRD-PARTY-NOTICES.md.
- More runners: `pwsh scripts\engine-runner.ps1 -Runner whisper` (or `gguf-asr`) builds an extra engine runner from source; see REPORT.md for what was verified.
- Test hooks: `TALKTO_DATA=<folder>` runs the app on another data folder, `TALKTO_TEST_AUDIO=<wav>` uses a file instead of the microphone, `--orb-bench` opens the orb test bench.

# talkto

Hold a key, talk, let go: your words are typed into whatever app you're using. Speech is transcribed **on your PC** with [Kitten-ASR](https://github.com/KittenML/multimodal.cpp). No account, no cloud, nothing leaves the machine unless you turn on the optional AI cleanup.

A native Windows 11 app (WinUI 3, Native AOT), built as a lightweight alternative to Wispr Flow. English only for now.

## What it does

- **Ink capsule**: a small dark capsule that appears only while you dictate (nothing on screen at idle). One live voice line while you speak, a sweeping light while it transcribes, then the first words it pasted. Always on top, click-through around itself, never steals focus. See DESIGN.md.
- **Hold-to-talk hotkey**: Ctrl+Win by default, configurable. Release to transcribe and paste (clipboard + Ctrl+V, then your original clipboard is restored).
- **History**: every dictation is saved (text, time, length, Kitten's tone and emphasis tags, plus the audio). Search, copy, delete, or export a note as Markdown into a folder you choose, such as an Obsidian vault.
- **Word list**: find-and-replace fixes applied after transcription ("kitten asr" → "Kitten-ASR").
- **Light on memory**: the speech model loads on first use and unloads after 5 idle minutes.
- **Tray icon**: open, settings, pause, quit. Optional start with Windows.
- **Optional AI cleanup** through any OpenAI-compatible API. Off by default.

## Requirements

Windows 11 x64, about 1.5 GB free RAM while the model is loaded. No GPU needed. To build: .NET 10 SDK, Visual Studio 2022 Build Tools (C++ workload), CMake 3.28+, Git.

## Build and install

```powershell
# 1. Build the speech engine (about 15 min the first time; Visual Studio 2022, not 2026)
pwsh scripts\engine-setup.ps1

# 2. Publish a Native AOT build, install for the current user, add a Start menu shortcut, download the model (~600 MB)
pwsh scripts\install.ps1 -Launch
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
hotkey hook -> record 16 kHz mono -> local engine (127.0.0.1, random port) -> word list -> paste
                                                  \-> SQLite history + WAV files
```

The engine is [KittenML/multimodal.cpp](https://github.com/KittenML/multimodal.cpp), run as a child process tied to the app (it dies with it). Model: Kitten-ASR Small Enhanced, int4.

## Notes

- Dictating into an app that runs as administrator needs talkto to run as administrator too (Windows blocks input into elevated windows).
- The tray menu uses the native Windows menu.
- Kitten-ASR's Windows CPU build is not documented upstream; `scripts/engine-setup.ps1` follows the engine's own packaging recipe and adds the fixes it needed.

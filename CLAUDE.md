# talkto

Native Windows 11 hold-to-talk dictation app (Wispr Flow alternative). Hold a hotkey, speak, release: the text is pasted into the focused app. Fully local speech-to-text. English only in V1.

Plan: docs/plans/2026-12-12-talkto-v1.md

## Stack (fixed)
C# / .NET 10, WinUI 3 + Windows App SDK 2.7 (unpackaged, self-contained, Native AOT if it works), CommunityToolkit.Mvvm, Microsoft.Data.Sqlite, NAudio.Wasapi 3.3.0 (pin; ignore the odd 22.0.0 listing), CsWin32 for Win32 interop. Speech engine: KittenML multimodal.cpp as a local HTTP server on 127.0.0.1, model Kitten-ASR Small Enhanced int4 (Medium is for comparison only).

## Rules
- Never use or suggest WSL or Ubuntu.
- AOT-safe code only: `x:Bind` (no reflection `{Binding}`), partial classes, System.Text.Json source generation, no runtime reflection.
- Look up current API docs (Context7, learn.microsoft.com) before writing code that uses WinUI, Windows App SDK, CsWin32 or NAudio.
- The pill window must never take focus (`WS_EX_NOACTIVATE`), or the paste lands in it.
- Keep the keyboard hook callback trivial; do real work off the hook thread.
- Report real measured numbers in REPORT.md, never estimates.
- If the engine cannot run on Windows, stop and ask before switching to kitten-asr-go.

## Layout
- `src/Talkto.Core` pure logic (storage, word list, tag parser, export, hotkey state machine). `src/Talkto.App` WinUI app. `tests/Talkto.Core.Tests` xunit.
- `scripts/` engine setup, test audio, benchmark, e2e. `engine/` is gitignored (engine source, vcpkg, build output).
- Runtime data: `%LOCALAPPDATA%\talkto\` (db, audio, settings.json, logs, engine).

## Commands
- Build the engine: `pwsh scripts/engine-setup.ps1` (needs VS 2022 Build Tools, CMake 3.28+). Binaries land in `engine/build-engine/bin/Release`.
- Test audio: `powershell -File scripts/make-test-audio.ps1 -TextFile <txt> -Out <wav> [-Rate n]` (Windows PowerShell 5.1).
- App build/test commands: added as the app is created.

## Engine notes (verified)
- Kitten-ASR on Windows CPU is not in the docs, but `packaging/runners.json` (`windows-x64-cpu` -> `kitten-asr`) has a native MSVC recipe. `scripts/engine-setup.ps1` follows it.
- Generator is hard-coded to "Visual Studio 17 2022"; VS 2026 Build Tools will not work.
- Default clip limit is 60 s; longer clips need `control={"max_chunk_sec":N}`.

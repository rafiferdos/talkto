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

## Engine notes (verified on this PC, 2026-12-12)
- Kitten-ASR on Windows CPU is not in the docs, but `packaging/runners.json` (`windows-x64-cpu` -> `kitten-asr`) has a native MSVC recipe. `scripts/engine-setup.ps1` follows it and works (needed extra: `/bigobj` for server.cc, `kasr.dll` copied next to the exe, `lanes.json` at `<bin>/../share/multimodal/`).
- Generator is hard-coded to "Visual Studio 17 2022"; VS 2026 Build Tools will not work.
- Run: `$env:MULTIMODAL_RUNNER_DIR = <engine\build-engine\bin\Release>; multimodal.exe serve --host 127.0.0.1 --port 47821 --keep-alive 5m --models kitten-asr-small-enhanced,kitten-asr-medium-enhanced`. `--models` takes bare names.
- Pull models: `multimodal pull kitten-asr-small-enhanced:int4` (also medium). The weights live in the multimodal cache, not in this repo.
- **Requests must name the precision in the `model` field** (`model=kitten-asr-small-enhanced:int4`); the default is bf16 and fails with `model_not_pulled`.
- The router (`multimodal.exe`, ~17 MB) spawns one `multimodal-server.exe` runner per model on first request and the runner exits after `--keep-alive` of idle. So model unload needs no app code. RAM must be measured over the whole process tree.
- Response (`response_format=verbose_json`): top-level `text` is clean. `segments[].enrich_text` has the tags (`[Pause_medium]`, `[Calm]..[/Calm]`, `[Accent='american-english']`), plus `segments[].delivery[]`, `emotions[]`, `accent`, `word_level_annotations[]` (`emphasis`, `emotion`, `nv-event`). Plain `json` returns only `text` and `effective`.
- Default clip limit is 60 s; longer clips need `control={"max_chunk_sec":N}`.
- ggml CPU features on the 7700: AVX2, FMA, F16C, BMI2 (no AVX-512 in this build). 8 threads.

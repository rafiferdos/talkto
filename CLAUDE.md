# talkto

Native Windows 11 voice-first note taker and hold-to-talk dictation app (Wispr Flow / Google Keep style). Hold a hotkey, speak, release: the text is pasted into the focused app; or record in the app and get a note. Fully local speech-to-text. English by default.

Plan: docs/plans/2026-12-12-talkto-v1.md

## Stack (fixed)
C# / .NET 10, WinUI 3 + Windows App SDK 2.7 (unpackaged, self-contained, Native AOT if it works), CommunityToolkit.Mvvm, Microsoft.Data.Sqlite, NAudio.Wasapi 3.3.0 (pin; ignore the odd 22.0.0 listing), CsWin32 for Win32 interop. Speech engine: KittenML multimodal.cpp as a local HTTP server on 127.0.0.1. The app ships NO model weights: the Models page downloads them (`multimodal pull`). GPU orb: ComputeSharp.WinUI (pixel shader in C#, compiled at build time).

## Rules
- Never use or suggest WSL or Ubuntu.
- AOT-safe code only: `x:Bind` (no reflection `{Binding}`), partial classes, System.Text.Json source generation, no runtime reflection.
- Notes data: tables in the same SQLite file as the history (schema 2, `NoteStore`); the first upgrade copies `talkto.db` to `talkto.db.v1.bak`. A note owns its files (images under `images/`, voice audio under `audio/notes/`); only files inside the data folder are ever deleted (`AppHost.DeleteFiles`).
- Test runs must use `TALKTO_DATA=<scratch folder>` so they never touch the user's notes or history, plus `TALKTO_TEST_AUDIO=<wav>` for the microphone.
- Look up current API docs (Context7, learn.microsoft.com) before writing code that uses WinUI, Windows App SDK, CsWin32 or NAudio.
- The pill window must never take focus (`WS_EX_NOACTIVATE`), or the paste lands in it.
- Tests that inject keys or paste may only target a window this repo's scripts create themselves (`scripts/e2e-sink.ps1`, titled `talkto-test-sink`), found by title AND process id, with the foreground verified before any key is sent. Never find a target by class name (e.g. Notepad): the user's own windows hold unsaved work.
- Keep the keyboard hook callback trivial; do real work off the hook thread.
- Report real measured numbers in REPORT.md, never estimates.
- If the engine cannot run on Windows, stop and ask before switching to kitten-asr-go.

## Notes, voice and orb (added 2026-12-13)
- `Views/Notes/`: `NotesPage` (grid, search, selection, undo bar, record dock), `NoteEditor` (one sheet for new and existing notes, autosave, images, voice transcript), `MasonryPanel` (maths in Core `Masonry`, tested), `NoteVm`, `NoteMenus`, `ToneRender` (annotated transcript drawing, also used by History), `Motion` (the few compositor animations, off with reduced motion).
- Brushes for cards are created in code (`Hex.Brush`) because casting `Application.Resources` values throws under AOT; `x:Bind` view models implement INotifyPropertyChanged by hand.
- Dictation targets: `DictationController` takes a `DictationTarget` (Paste, NewNote, EditorAppend); `Deliver` offers finished text to the app first (a voice note, or the open editor); hotkey dictation while talkto's Notes page is in front (and no text box has focus) becomes a voice note.
- Hands-free: `HotkeyStateMachine` (Core, clock injected, tested): tap then press again within 450 ms latches; other keys are ignored while latched; no Esc discard.
- The orb (`Views/Orb`): `OrbShader` is a ComputeSharp pixel shader; `OrbView` renders through `ComputeShaderPanel` with a blocking `FpsLimiter` (30 fps at rest, 60 while speaking, 0 when the window is in the background). Motion maths is Core `OrbDynamics` (tested). If the GPU path fails a still fallback is shown. `--orb-bench` opens a test bench.
- Models: `ModelCatalog` (Core) lists the 8 speech models; `ModelManager` runs the engine CLI (`list --json`, `pull`, `rm`); `pull` prints no progress when redirected, so progress is the growth of the model cache folder.
- Engine runners: `scripts/engine-runner.ps1 -Runner whisper|gguf-asr` builds extra runners into `engine/build-engine/bin/Release/<runner>/`; add the runner name to `ModelCatalog.SupportedRunners` only after a model really transcribes with it.

## Layout
- `src/Talkto.Core` pure logic (storage, word list, tag parser, export, hotkey state machine). `src/Talkto.App` WinUI app. `tests/Talkto.Core.Tests` xunit.
- `scripts/` engine setup, test audio, benchmark, e2e. `engine/` is gitignored (engine source, vcpkg, build output).
- Runtime data: `%LOCALAPPDATA%\talkto\` (db, audio, settings.json, logs, engine).

## Commands
- Build the engine: `pwsh scripts/engine-setup.ps1` (needs VS 2022 Build Tools, CMake 3.28+). Binaries land in `engine/build-engine/bin/Release`.
- Test audio: `powershell -File scripts/make-test-audio.ps1 -TextFile <txt> -Out <wav> [-Rate n]` (Windows PowerShell 5.1).
- Unit tests: `dotnet test --project tests/Talkto.Core.Tests` (global.json opts in to Microsoft.Testing.Platform; xunit v3).
- Build the app: `dotnet build src/Talkto.App -c Debug -p:Platform=x64`.
- Install (Native AOT publish, per-user, Start menu shortcut, model download): `pwsh scripts/install.ps1 [-Launch]`. The AOT link step needs the VS Installer folder on PATH (the script does it).
- Benchmarks: `dotnet run scripts/bench.cs` (engine), `pwsh scripts/resources.ps1` (idle/loaded RAM+CPU), `powershell -STA -File scripts/e2e.ps1` (hotkey -> paste; takes over keyboard and focus).
- `TALKTO_TEST_AUDIO=<wav>` makes the app use that file instead of the microphone (test hook).

## App notes
- Layout: `Services/` (hook, audio, engine host, paster, tray, controller, AppHost), `Views/` (pill, main window, pages). `AppHost` owns everything; `DictationController` is the pipeline.
- Native AOT gotchas hit so far: casting `Application.Resources[...]` results to `Brush` throws InvalidCast under AOT (declare brushes in XAML with ThemeResource instead); `await` is not allowed in an `unsafe` class (mark only the pointer methods unsafe); the JIT Debug build can hide AOT-only crashes, so smoke-test the published build after UI changes.
- Hotkey is a WH_KEYBOARD_LL hook (RegisterHotKey cannot do Ctrl+Win). Own injected keys carry `HotkeyHook.Marker` so the hook ignores them.
- The engine listens on a random port per launch and only the process the app started is trusted. Release builds only run the engine from `<app>\enginein\Release`.
- Pill (the "ink capsule", see DESIGN.md): a fixed transparent canvas window with the capsule drawn inside. Four things were needed to get it, all non-obvious: (1) `TransparentBackdrop` (a Windows.UI.Composition colour brush with alpha 0, which needs a Windows.System DispatcherQueue created through CoreMessaging) AND an empty `DwmEnableBlurBehindWindow` region, otherwise the canvas renders black; (2) `DWMWA_NCRENDERING_POLICY` off plus no DWM border or rounding; (3) a window region (`SetWindowRgn`) so everything outside the capsule is click-through, kept off the window's last pixel rows because DWM draws a faint line there; (4) `WS_EX_TOPMOST` set in the extended style itself, because `SetWindowPos(HWND_TOPMOST)` alone left this window non-topmost and a normal window then hid the capsule.
- The capsule is hidden when idle and animated by one `CompositionTarget.Rendering` loop that only runs while something moves. Position is stored as its bottom-centre anchor (`PillAnchorX/Y`).
- `StartupRegistration.AddAutostartArgument` only touches a Run entry that already points at the running exe, so a Debug build can never repoint the installed app's login entry.
- Rule from review: once the engine returned text, that text is saved even if a later step fails.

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

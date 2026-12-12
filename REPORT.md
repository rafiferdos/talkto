# talkto V1: test report

Measured on 2026-12-12 on the target PC: Windows 11, Ryzen 7 7700 (8 cores / 16 threads), 16 GB RAM, no dedicated GPU.
Every number below was measured, not estimated. Where something was **not** tested, it says so.

Repo: https://github.com/rafiferdos/talkto

## Summary

| Area | Result |
|---|---|
| Kitten-ASR engine on Windows CPU (multimodal.cpp) | **Builds and runs** from source. No fallback to kitten-asr-go needed |
| Native AOT | **Works** (`talkto.exe` 11.7 MB, 181 MB folder with the self-contained Windows App SDK) |
| Release startup (process start -> app ready, hotkey hook installed) | **126 ms** median over 10 launches (min 110, max 130; target < 1 s). The capsule is hidden at idle, so there is no "pill visible" moment to time any more |
| Release to text pasted, 9.9 s clip, Small | **1.24 s** median (1.22 to 1.29 s, 6 of 6 pasted), measured with the old pill |
| Release to text pasted, 9.9 s clip, Medium (the model now saved in your settings) | **3.32 s** median (3.22 to 3.35 s, 6 of 6 pasted) with the new capsule; the engine is 3.18 to 3.31 s of that and the paste follows it by about 7 ms, so the capsule adds no measurable delay |
| Idle (model unloaded) | **0.05 %** of one core, **63 MB** private / 108 MB working set (app), 124 MB including the engine router. Re-measured with the new capsule (hidden, render loop off): **0.00 %** over 20 s, 62 MB private / 106 MB working set |
| Model loaded | whole process tree **1.41 GB** working set |
| Model unload after idle | runner exited **302 s** after the last request (keep-alive 300 s) |
| Unit tests | **83 pass** (storage, word list, Markdown export, hotkeys, parser, engine client, settings, AI cleanup) |
| Paste into Notepad / Chrome / VS Code | **pass** (measured with the old pill; the paste path did not change) |
| Paste into a test window (new capsule) | **pass**, 6 of 6, clipboard restored 6 of 6 (5 text, 1 image) |
| Paste into Discord | **NOT TESTED** (see below) |

## 1. Engine: Small vs Medium (int4, Q4_K_M), TTS test clips

Script: `dotnet run scripts/bench.cs`. Full table: `docs/results/engine-bench.md`. Clips are Windows TTS (Zira), 58.9 s and 9.9 s, with known reference text. WER is computed after lowercasing and stripping punctuation and tags.

| | Small Enhanced int4 | Medium Enhanced int4 |
|---|---|---|
| 58.9 s clip, cold (includes model load) | 9.82 s | 18.46 s |
| 58.9 s clip, warm | 7.62 to 8.29 s | 15.70 to 15.81 s |
| 9.9 s clip, warm | 1.29 to 1.31 s | 3.00 to 3.09 s |
| Peak RAM, whole process tree (working set) | 1.71 GB | 2.99 GB |
| WER, 58.9 s clip | 0.6 % (1 word of 155) | 0.0 % |
| WER, 9.9 s clip | 11.5 % | 15.4 % |

- The 9.9 s WER comes from one phrase: "three o'clock" was written "3:00 clock" by both models. The rest was correct.
- TTS audio is cleaner than a real voice, so these accuracy figures are optimistic. They have **not** been checked with a real human voice.
- Small is fast enough that Medium is not worth twice the time and 1.3 GB more RAM for everyday dictation.
- AVX2, FMA, F16C, BMI2 are on; AVX-512 is not (the engine build doesn't enable it).

## 2. End to end: hotkey release to text pasted

Script: `scripts/e2e.ps1` (injects Ctrl+Win, holds 10 s, releases, reads the text from its own test window). Since 2026-12-13 the target is a window the script creates itself (`scripts/e2e-sink.ps1`), found by title and process id, with the foreground checked before any key is sent; the first version found Notepad by class name, which could have hit your own open Notepad. The microphone is replaced by the 9.9 s TTS clip through the `TALKTO_TEST_AUDIO` hook so the run is reproducible.

| Run | Clipboard before | Pasted | Release to text visible | Original clipboard restored |
|---|---|---|---|---|
| 1 to 5 | text | yes | 1217, 1225, 1242, 1260, 1293 ms | yes (5/5) |
| 6 | image | yes | 1263 ms | yes |

Median **1242 ms**. The app's own log agrees: audio 9855 ms, engine 1190 to 1245 ms, release-to-Ctrl+V 1194 to 1260 ms. About 96 % of the delay is the engine; the paste itself is about 5 ms.

## 3. Paste matrix

| App | Result | How |
|---|---|---|
| Notepad | **pass**, 6 runs (old pill) | an earlier version of `scripts/e2e.ps1` |
| Chrome | **pass** | a fresh Chrome window containing only a textarea; screenshot shows the dictated sentence |
| VS Code | **pass** | a fresh window with an empty untitled file (closed without saving); the grey italic text after it in the screenshot is VS Code's own AI suggestion |
| Discord | **NOT TESTED** | an "authorize Hermes Bot" dialog was open in the Discord window; I did not interact with it and did not send keys near it |
| Elevated (admin) apps | not tested | Windows blocks injected input into elevated windows; talkto would need to run as admin too |

- The Start menu did **not** open after releasing Ctrl+Win (checked in the screenshots taken right after release).
- Clipboard restore was verified for text and for an image. **Not verified:** HTML/rich content, file lists, and that dictations stay out of the Win+V history.

## 4. Resources and startup (installed Release AOT build)

Script: `scripts/resources.ps1`. Details: `docs/results/resources.md`.

| State | CPU (% of one core) | talkto working set / private | Whole tree (talkto + engine) |
|---|---|---|---|
| Idle, model not loaded (30 s) | 0.05 | 108 MB / 63 MB | 124 MB |
| Idle, model loaded (20 s) | 0 | 108 MB / 63 MB | 1,409 MB |
| 5 s after keep-alive unload | 0 | 71 MB / 63 MB | 85 MB |

- First request (cold model load + 9.9 s clip): 2.38 s.
- Main window open: 134 MB working set / 86 MB private. After closing it and waiting a few seconds: about 137 MB / 89 MB. The window's UI memory is mostly returned; the WinUI runtime stays loaded, so the app does not drop all the way back to 63 MB after you have opened it once.
- Startup, process start to pill visible: median **108.5 ms** over 10 launches (min 107, max 141). The first launch after an install is slower (about 300 ms, cold disk cache). The app is fully ready (hook installed, engine starting) about 120 ms after launch.
- Native AOT publish: 29 s, `talkto.exe` 11.7 MB.

## 5. Real microphone

Only a short smoke test was possible without a person speaking: the app recorded from the default microphone (`Microphone (Iriun Webcam)`) as **16,000 Hz, 1 channel, 16-bit**, warmed the model while recording, and correctly rejected a silent 3 s clip with "didn't hear anything".
**Not tested: dictating real speech with a real voice.** That is the first thing to try.

## 6. What works (verified)

- Global hold-to-talk hotkey (Ctrl+Win), no Start menu pop-up, pressing another key cancels (seen once in a log).
- Recording, local transcription, word-list pass, paste into the focused app, original clipboard restored (text, image).
- SQLite history with audio files; model unloads after 5 idle minutes; engine and model die with the app.
- Floating capsule (see "The new capsule" below): listening, transcribing, done (with the pasted words), error, and the launch hint all seen on screen on the Native AOT build, over a dark page and over a white window.
- Tray icon appears; left-click opens the main window; History, Word list and Settings pages render correctly (dark theme).
- Single instance; per-launch random engine port; install script with Start menu shortcut.

## 7. Not tested (do these yourself)

- Dictating with your real voice, accuracy with your accent and microphone.
- Discord, and any other app than Notepad, Chrome and VS Code.
- The capsule's **paused** state, reduced motion, high contrast, Narrator, a second monitor or other DPI scales (code only, not seen). Clicks passing through around the capsule (the region is set and the capsule floats without a rectangle, but a click-through test was blocked, see "The new capsule").
- Tray right-click menu (open, settings, pause, quit) and pause behaviour.
- Changing the shortcut with the recorder; Medium model switch; microphone picker.
- History with real entries: copy, delete, search, **Export to Markdown into your Obsidian vault** (the exporter is unit-tested, the UI flow is not).
- AI cleanup against a real API (only unit-tested against a fake server). Start with Windows toggle. Light theme.

## 8. Known issues and limits

- In one e2e attempt the first run was cancelled by a stray key press during the hold. That is the designed behaviour (any other key cancels, so Ctrl+Win+D still works). It did not recur in the following 11 runs.
- The tray menu is the classic Windows menu, not a Fluent flyout (not tested on screen).
- The old pill was not visible over a full-screen video player. The cause was found while building the new capsule: `SetWindowPos(HWND_TOPMOST)` alone never made the window topmost on this PC (a normal window above it hid the capsule). It now sets `WS_EX_TOPMOST` in the window style as well and is visible over a white window. **Not re-checked over a real full-screen video.**
- Dictations longer than 60 s are chunked by the engine (`max_chunk_sec=30`); the engine documents that long clips can lose repeated phrases. Recording stops at 10 minutes.
- English only. Medium model is download-on-demand (`multimodal pull kitten-asr-medium-enhanced:int4`), not installed by default.
- Memory after opening the main window once stays about 25 MB above a fresh start (WinUI runtime).
- The Kitten-ASR Windows CPU build is not documented upstream; our build script follows the engine's own packaging recipe plus three fixes (`/bigobj`, `kasr.dll` next to the exe, `lanes.json`). The engine repo is brand new (one commit when we built it).

## 9. Problems found and fixed during testing

- **AOT-only crash at startup**: casting `Application.Resources[...]` to `Brush` throws under Native AOT; the brushes are now declared in XAML. The JIT build had hidden it.
- Two independent code reviews found and I fixed: a transcript being thrown away if a later step failed, a paste landing while the next recording was held (would arrive as Win+Ctrl+V), a hung engine blocking dictation for 5 minutes, unsafe microphone access from two threads, the pill showing "Paused" after resuming, and a failed clipboard read wiping the user's clipboard.
- Security review: the engine now uses a random port per launch and only the process the app started; release builds never search parent folders for the engine.
- My test harness had two bugs (wrong `INPUT` struct size, a feed running 1.5x slower than real time); both fixed before the numbers above were taken. The e2e script no longer closes Notepad windows it did not open.

## 10. Commands

```powershell
# Build the speech engine (about 15 min; needs Visual Studio 2022 Build Tools, CMake 3.28+)
pwsh scripts\engine-setup.ps1

# Run only the engine (HTTP on 127.0.0.1:47821; models are loaded on first request, unloaded after 5 min idle)
$env:MULTIMODAL_RUNNER_DIR = "$PWD\engine\build-engine\bin\Release"
& "$PWD\engine\build-engine\bin\Release\multimodal.exe" serve --host 127.0.0.1 --port 47821 --keep-alive 5m --models kitten-asr-small-enhanced,kitten-asr-medium-enhanced
# download models once:   multimodal.exe pull kitten-asr-small-enhanced:int4   (and medium)
# transcribe a file:      curl.exe http://127.0.0.1:47821/v1/audio/transcriptions -F model=kitten-asr-small-enhanced:int4 -F file=@speech.wav -F response_format=verbose_json

# Build, install (Native AOT, per user, Start menu shortcut) and start the app
pwsh scripts\install.ps1 -Launch
# the app lives in %LOCALAPPDATA%\Programs\talkto, data in %LOCALAPPDATA%\talkto (log: logs\talkto.log)

# Tests and measurements
dotnet test --project tests\Talkto.Core.Tests
dotnet run scripts\bench.cs
pwsh scripts\resources.ps1
powershell -STA -File scripts\e2e.ps1      # takes over keyboard and focus for about 3 minutes
```

The engine on its own needs the requests to name the precision (`model=kitten-asr-small-enhanced:int4`); the default, bf16, is not downloaded.

## 11. The new capsule (2026-12-13)

You called the old floating pill bad (always-on-screen grey rectangle, tiny bars, stock spinner). It is replaced by an "ink capsule": a dark capsule that exists only while you dictate. Design: `DESIGN.md`. Direction and constraints: `PRODUCT.md`, `.impeccable/surfaces/`.

**Seen on screen on the Native AOT build** (frames about 100 ms apart, captured from the screen):
- Listening: coral dot, one white voice line with fading ends that follows the live level, timer after 2 s.
- Transcribing: capsule narrows, the line goes flat, a bright segment sweeps along it.
- Done: a drawn check and the first words that were pasted; holds 1.6 s; sinks away. Error: amber dot and "Didn't hear anything. Check your microphone." (silent clip), 3.2 s. Launch hint: "Hold Ctrl+Win to dictate", about 2.5 s after a manual start.
- Over a dark page and over a white window: the ink capsule reads on both. Nothing is on screen at idle.

**Numbers:** idle CPU 0.00 % (render loop is off while hidden); startup to ready 126 ms median; release-to-paste unchanged (see the summary); 96 unit tests pass (new: Waveform, PastePreview).

**Found and fixed while building it** (each cost a wrong first attempt):
- A transparent WinUI 3 window rendered solid black with a transparent composition brush alone. It also needs an empty `DwmEnableBlurBehindWindow` region.
- The window was never actually topmost (see known issues).
- A faint line along the bottom of the invisible window showed through; the click region is now kept clear of the bottom edge.
- Two reviews found: the second-launch signal name contained a TAB (my edit script), a click on the Paused capsule after an error opened History, a drag to a monitor with another scale saved the wrong spot, the invisible pre-warm window swallowed clicks for 250 ms, the timer was white on white in high contrast, state changes were not announced to Narrator, and the pasted-words preview was cut mid-word ("report t…", now "report…").
- A refresh of the login entry I added first would have pointed your Start-with-Windows entry at a Debug build while I tested; it now only edits an entry that already points at the running exe. I restored your entry right after seeing it.

**Not verified (do these yourself):**
- The **Paused** capsule and pause/resume from the tray. I could not reach the tray menu: my right-click landed on another app's tray icon and its menu ("Close / Always on top") is still open in the tray overflow and blocks focus. It is not talkto's. **Click elsewhere to dismiss it; do not click Close.**
- Click-through around the capsule (a `WindowFromPoint` test was ready but could not run for that reason).
- Narrator reading the state changes, reduced motion, high contrast, 125/150 % scaling or a second monitor, and the capsule over a real full-screen video.
- CPU while listening (needs a held hotkey; blocked for the same reason).
- No soft shadow: on a near-black window the capsule separates from the page by its 1 px hairline only.
- My test dictations went into your real History for a while; I removed exactly those rows (and their audio) and left your own dictations (ids 1 to 10).

# Product

<!-- impeccable:product-schema 1 -->

## Platform

adaptive

(Native Windows 11 desktop app: WinUI 3. Not iOS or Android; the "adaptive" value is the closest of the four allowed values and no mobile reference applies.)

## Users

One person at a Windows 11 PC (a developer who works across VS Code, Chrome, Discord and Obsidian) who wants to speak instead of type. They hold a hotkey, talk, release, and the text appears in whatever app has focus. They watch the screen, not the tool: the tool must never pull their eyes or their focus.

## Product Purpose

talkto is a lean, fully local hold-to-talk dictation app (an alternative to Wispr Flow). Speech-to-text runs on-device with Kitten-ASR. Every dictation is kept in a searchable history that can be exported to Markdown for Obsidian. Success: text lands in the focused app about 1.2 s after release, nothing leaves the machine, and idle cost is near zero.

## Notes (added 2026-12-13)

talkto is also a voice-first note taker in the spirit of Google Keep: a masonry grid of coloured cards (text, checklists, images, voice notes), pinned/archive/trash, labels, search, light and dark. A voice note keeps its audio and its annotated transcript (emotion, delivery, pauses, non-verbal sounds shown inline). Notes is the home screen of the main window; dictation into any other app is unchanged. Speech models are downloaded by the user from inside the app (the app ships none). Hands-free dictation: press the hotkey twice quickly and it keeps recording until the next press. Not in scope: reminders, sync, sharing, drag-to-reorder.

## Positioning

Local and private: no account, no cloud, no sync. Native (WinUI 3, Native AOT), not Electron.

## Capabilities and Constraints

- Hold a global hotkey (default Ctrl+Win, configurable), speak, release; text is pasted by clipboard + Ctrl+V and the original clipboard is restored.
- The floating indicator must never take focus (the paste would land in it) and must never block clicks on other windows.
- States the indicator must communicate: listening (with live mic level), transcribing, done (pasted), error, paused.
- English by default (other languages only where a downloaded model supports them). Excluded: meeting mode, system audio, speaker detection, TTS, sync, accounts.
- Recording limit 10 minutes; clips under 300 ms are ignored.

## Brand Commitments

Name: talkto (lowercase). Native Windows 11 feel in the main window (Fluent, Mica). The floating indicator may be its own object: user chose a dark "ink capsule" that is not the Wispr Flow look.

## Evidence on Hand

Real measured numbers are in REPORT.md. No user testimonials, no brand assets beyond the app icon at `src/Talkto.App/Assets/AppIcon.ico`.

## Product Principles

1. Disappear when not in use: nothing on screen unless the user is dictating (or has paused dictation).
2. Never steal focus, never block input.
3. Show the truth: what is happening and what landed, not decoration.
4. Cost nothing at idle: no timers or render loops while hidden.
5. Local first: no network except the optional AI cleanup the user turns on.

## Accessibility & Inclusion

Respect the Windows "Animation effects" setting (reduced motion), high contrast, and screen readers (state changes are announced through the window's automation name).

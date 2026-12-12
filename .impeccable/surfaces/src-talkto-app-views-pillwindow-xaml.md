---
version: 1
slug: "src-talkto-app-views-pillwindow-xaml"
primary_target: "src/Talkto.App/Views/PillWindow.xaml"
related_targets: []
---

# Surface: floating dictation pill

Mode: Operate (a status overlay the user glances at while doing something else).
Scope: `src/Talkto.App/Views/PillWindow.xaml(.cs)`.

Audience and task: someone mid-sentence in another app. They need to know, at a glance and without moving their eyes far, that the mic is live, that the app is working, and what landed.

Chosen direction (user-pinned, 2026-12-13): "ink capsule", bottom centre, nothing on screen when idle.

Unresolved: none.

## Direction contract

THESIS: The indicator is a small object of ink that exists only while you dictate. It grows out of nothing when you press the hotkey, one line carries your voice, and it sinks away after showing what it pasted. It refuses the always-visible grey rectangle with a hotkey label and a stock spinner.

OWN-WORLD: Dark ink (near-black, slightly blue) in both light and dark mode, because it is an overlay that must read over any app. A true capsule: corner radius is half the height. A 1 px low-contrast light hairline edge. One white 2 px voice line with ends fading to transparent. A coral recording dot, an amber warning dot, a drawn white check. Segoe UI Variable, 12 px, no icons from a font in the capsule. Recognisable with all text removed: a dark capsule holding a single fading line.

STORY: The user holds the hotkey and sees the capsule open and their voice moving as a line (the mic is live). On release the same line goes flat and a light runs along it (working). It then shows a check and the first words that were pasted (proof it landed), and sinks. If something fails, an amber dot and a plain sentence; clicking it opens History.

FIRST VIEWPORT: A 232x40 capsule centred horizontally, bottom of the work area, 56 px above the taskbar edge. Left: 6 px coral dot, slowly breathing. Centre: the voice line, about 150 px wide, amplitude follows the live level, newest on the right. Right: elapsed timer, appearing only after 2 s. No other chrome. The window around it is fully transparent and click-through.

FORM: Pill / Dynamic-notch-style capsule that morphs width between states with a critically damped spring (about 180 ms, slight overshoot on appear), position 1 of the user's chosen options. seed: none (unavailable)

FINISH: unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance

# Design

Visual decisions that are meant to last. The main window follows stock Windows 11 Fluent (WinUI 3, Mica, theme resources, light and dark). This file records the one custom surface: the floating **ink capsule**.

## The ink capsule (floating indicator)

**Idea:** a small object of dark ink that exists only while you dictate. It grows out of nothing when you hold the hotkey, one line carries your voice, and it sinks away after showing what it pasted. Nothing is on screen at idle (only a compact "Paused" capsule while dictation is paused).

### Material
| Token | Value | Use |
|---|---|---|
| Ink | `#14161C` (near-black, slightly blue) | capsule fill, the same in light and dark mode (it floats over any app) |
| Edge | `#33FFFFFF`, 1 px | hairline around the capsule |
| Text | `#F2FFFFFF` | the pasted words, messages |
| Dim | `#B3FFFFFF` | timer, paused text |
| Rec | `#FF6B5E` | recording dot |
| Warn | `#FFB84D` | error dot, timer in the last 30 s before the 10-minute limit |
| Line | white, 2 px, round caps, ends fade to transparent | the voice line |

- Corner radius is always half the height (a true capsule). Type is Segoe UI Variable 12 px; the timer uses tabular numerals. Icons are drawn shapes (the check draws itself), not font glyphs.
- High contrast swaps ink, edge, text, dot colours for the system colours (`HighContrast` theme dictionary in `PillWindow.xaml`).

### Sizes (DIP) and states
| State | Capsule | Content |
|---|---|---|
| Listening | 232 x 40 | coral dot (breathing), live voice line, timer fading in after 2 s |
| Transcribing | 168 x 40 | the line goes flat, a bright segment sweeps along it |
| Done | fits text, 112 to 340 x 40 | drawn check + first words pasted in quotes (or a note); holds 1.6 s |
| Error | fits text, up to 340 x 40 | amber dot + plain sentence; holds 3.2 s; click opens History |
| Hint | fits text | "Hold Ctrl+Win to dictate" for 2.5 s on a manual launch (not with `--autostart`) |
| Paused | fits text x 28 | two drawn bars + "Paused"; stays visible, costs no CPU |

Position: bottom centre of the monitor holding the foreground window, 56 px above the work-area edge, unless the user dragged it (the capsule's bottom-centre point is remembered).

### Motion
- Appear: rises 6 px, fades in, width springs open from 40 px. Dismiss: sinks 8 px, narrows, fades; the window then hides.
- Springs (stiffness 650, damping 40, about 4 % overshoot, about 200 ms) drive width, height and lift; opacity uses exponential smoothing (about 50 ms time constant).
- One render loop runs only while something moves or is timed; capped near 70 Hz.
- Reduced motion (Windows "Animation effects" off): sizes snap, no overshoot, no drifting or sweeping; transcribing shows the words "Transcribing…" instead of the sweep.

### Behaviour rules
- Never takes focus (`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`); always on top, re-asserted on every show.
- The window is a fixed 380 x 88 DIP transparent canvas; everything outside the capsule is click-through (window region).
- Same ink in both themes is deliberate: contrast against arbitrary app content matters more than matching the system theme.

## Notes (Keep-inspired, 2026-12-13)

**Idea:** Keep's calm paper cards, with one living object of glass and light (the orb) as the only drama.

- **Canvas** is flat: `#FFFFFF` light, `#202124` dark. Chrome (title bar, rail) is Mica. Type is Segoe UI Variable; icons are Segoe Fluent Icons.
- **Note colours** are stored by name and shown in their light or dark variant by theme (table in `Talkto.Core/Notes/NoteColors.cs`, enforced by a unit test: primary text at least 4.5:1 and secondary text at least 4.5:1 on every colour, in both themes). Secondary text is `#34373A` (light) and `#D2D5D9` (dark).
- **Cards** are 240 px wide masonry columns (1 to 6 by width), 8 px radius, 1 px border (needed on the default colour; the colours carry themselves), 12 px gap, 16 px inner padding (internal spacing never exceeds the gap rule for the grid: cards are denser than sections by design, like Keep). Hover lifts the card 2 px and reveals its toolbar; pinned notes sit in their own section above Others.
- **Editor** is a centred sheet (max 600 px) that the card grows into. Autosave. Esc closes.
- **Orb stage** is an ink panel (`#14161C`, the capsule's ink) in both themes, so the orb needs no light-theme variant. Default orb colour is an aurora teal (`#5CFFC8`, 14.3:1 on the ink), which doubles as the accent.
- **Tone in the text:** emotion and delivery spans are tinted highlights, emphasis is text weight, pauses and non-verbal sounds are small inline glyphs, the accent is one label. Cards show the dominant tone as a chip.
- **Motion:** card to editor (connected animation), masonry reflow (implicit offset animations), hover lift, pin and colour changes, checklist tick that draws itself, staggered first load, undo snackbar, orb intro. All UI motion under 300 ms, ease-out, transform/opacity only. Reduced motion (Windows "Animation effects" off) snaps everything and freezes the orb.
- **High contrast:** cards use system colours with a visible border.

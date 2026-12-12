namespace Talkto.Core.Hotkeys;

/// <summary>StartHandsFree = a double tap: recording keeps going after the keys are released, until the chord is pressed again.</summary>
public enum HotkeyAction { None, Start, Stop, Cancel, StartHandsFree }

/// <summary>A hold-to-talk chord: modifiers, optionally plus one main key. Modifier-only chords need at least two.</summary>
public sealed record Chord(bool Ctrl, bool Win, bool Alt, bool Shift, int Key)
{
    public const int VkShift = 0x10, VkCtrl = 0x11, VkAlt = 0x12, VkWin = 0x5B, VkEsc = 0x1B;
    public static Chord Default { get; } = new(true, true, false, false, 0);

    public bool UsesWin => Win;

    /// <summary>The normalised virtual keys that make up this chord.</summary>
    public IReadOnlySet<int> Keys
    {
        get
        {
            var s = new HashSet<int>();
            if (Ctrl) s.Add(VkCtrl);
            if (Win) s.Add(VkWin);
            if (Alt) s.Add(VkAlt);
            if (Shift) s.Add(VkShift);
            if (Key != 0) s.Add(Key);
            return s;
        }
    }

    /// <summary>Maps left/right modifier variants to one generic code.</summary>
    public static int Normalize(int vk) => vk switch
    {
        0xA0 or 0xA1 => VkShift,
        0xA2 or 0xA3 => VkCtrl,
        0xA4 or 0xA5 => VkAlt,
        0x5C => VkWin,
        _ => vk,
    };

    /// <summary>The chord formed by a set of pressed keys (left/right variants allowed); the first non-modifier key is the main key.</summary>
    public static Chord FromKeys(IEnumerable<int> pressed)
    {
        var keys = pressed.Select(Normalize).ToHashSet();
        var main = keys.FirstOrDefault(k => k is not (VkCtrl or VkWin or VkAlt or VkShift));
        return new Chord(keys.Contains(VkCtrl), keys.Contains(VkWin), keys.Contains(VkAlt), keys.Contains(VkShift), main);
    }

    public static Chord Parse(string text) =>
        TryParse(text, out var c) ? c : throw new FormatException($"'{text}' is not a valid shortcut.");

    public static bool TryParse(string? text, out Chord chord)
    {
        chord = Default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        bool ctrl = false, win = false, alt = false, shift = false; int key = 0, mods = 0;
        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": ctrl = true; mods++; break;
                case "win" or "windows": win = true; mods++; break;
                case "alt": alt = true; mods++; break;
                case "shift": shift = true; mods++; break;
                default:
                    if (key != 0 || KeyFromName(raw) is not { } k) return false;
                    key = k; break;
            }
        }
        if (key == 0 ? mods < 2 : mods < 1) return false;
        chord = new Chord(ctrl, win, alt, shift, key);
        return true;
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if (Ctrl) parts.Add("Ctrl");
        if (Win) parts.Add("Win");
        if (Alt) parts.Add("Alt");
        if (Shift) parts.Add("Shift");
        if (Key != 0) parts.Add(KeyName(Key));
        return string.Join('+', parts);
    }

    public static string KeyName(int vk) => vk switch
    {
        0x20 => "Space",
        >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x70 and <= 0x87 => "F" + (vk - 0x6F),
        _ => "0x" + vk.ToString("X2"),
    };

    private static int? KeyFromName(string n)
    {
        n = n.ToUpperInvariant();
        if (n == "SPACE") return 0x20;
        if (n.Length == 1 && (char.IsAsciiLetterUpper(n[0]) || char.IsAsciiDigit(n[0]))) return n[0];
        if (n.Length is 2 or 3 && n[0] == 'F' && int.TryParse(n.AsSpan(1), out var f) && f is >= 1 and <= 24) return 0x6F + f;
        return null;
    }
}

/// <summary>
/// Turns raw key up/down events into Start/Stop/Cancel for a hold-to-talk chord.
/// Starts only when exactly the chord's keys are down; any other key while active cancels
/// (so Ctrl+Win+D still switches desktops); after Stop/Cancel nothing starts until every chord key is released.
/// Hands-free: a tap (held under <see cref="TapMs"/>) followed by a second press within <see cref="DoubleTapGapMs"/>
/// starts a latched recording. While latched every other key is ignored (the user is working in another app) and
/// the chord has to be released once and then pressed again to stop. There is deliberately no Esc: one stray key
/// in another app must not throw away a long recording.
/// </summary>
public sealed class HotkeyStateMachine(Chord chord, Func<long>? nowMs = null)
{
    public const int TapMs = 300, DoubleTapGapMs = 450;

    private enum State { Idle, Active, WaitRelease, Latched }

    private readonly HashSet<int> _down = [];
    private readonly Func<long> _now = nowMs ?? (() => Environment.TickCount64);
    private State _state = State.Idle;
    private IReadOnlySet<int> _keys = chord.Keys;
    private long _pressedAt, _tappedAt;
    private bool _tapped, _armed;

    public Chord Chord
    {
        get;
        set { field = value; _keys = value.Keys; _state = State.Idle; _tapped = false; }
    } = chord;

    /// <summary>Turn double-tap hands-free off to get plain hold-to-talk only.</summary>
    public bool HandsFree { get; set; } = true;
    public bool IsActive => _state is State.Active or State.Latched;
    public bool IsLatched => _state == State.Latched;

    /// <summary>The recording ended some other way (a click on the capsule, the 10-minute limit, a lost mic): leave latched mode.</summary>
    public void EndLatched()
    {
        if (_state != State.Latched) return;
        _tapped = false;
        _state = _keys.Overlaps(_down) ? State.WaitRelease : State.Idle;
    }

    public HotkeyAction OnKey(int vk, bool down)
    {
        var k = Chord.Normalize(vk);
        var wasDown = _down.Contains(k);
        if (down) _down.Add(k); else _down.Remove(k);
        if (down && !_keys.Contains(k) && _state != State.Latched) _tapped = false; // another key between the taps: not a double tap

        switch (_state)
        {
            case State.Idle:
                if (down && !wasDown && _down.SetEquals(_keys))
                {
                    var now = _now();
                    if (HandsFree && _tapped && now - _tappedAt <= DoubleTapGapMs)
                    {
                        _tapped = false; _armed = false; _state = State.Latched; return HotkeyAction.StartHandsFree;
                    }
                    _pressedAt = now; _state = State.Active; return HotkeyAction.Start;
                }
                return HotkeyAction.None;

            case State.Active:
                if (down)
                {
                    if (wasDown || _keys.Contains(k)) return HotkeyAction.None;
                    _state = State.WaitRelease; _tapped = false; return HotkeyAction.Cancel;
                }
                if (_keys.Contains(k))
                {
                    var now = _now();
                    _tapped = now - _pressedAt < TapMs; _tappedAt = now;
                    _state = State.WaitRelease; return HotkeyAction.Stop;
                }
                return HotkeyAction.None;

            case State.Latched:
                if (!down && !_keys.Overlaps(_down)) _armed = true;   // everything let go once
                if (down && !wasDown && _armed && _down.SetEquals(_keys)) { _state = State.WaitRelease; return HotkeyAction.Stop; }
                return HotkeyAction.None;

            default: // WaitRelease
                if (!_keys.Overlaps(_down)) _state = State.Idle;
                return HotkeyAction.None;
        }
    }
}

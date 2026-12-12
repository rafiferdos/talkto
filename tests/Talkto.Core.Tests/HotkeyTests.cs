using Talkto.Core.Hotkeys;

namespace Talkto.Core.Tests;

public class HotkeyTests
{
    // Win32 virtual-key codes
    private const int LCtrl = 0xA2, RCtrl = 0xA3, LShift = 0xA0, LAlt = 0xA4, LWin = 0x5B, RWin = 0x5C, Space = 0x20, D = 0x44, F9 = 0x78;

    private static HotkeyStateMachine Machine(string chord = "Ctrl+Win") => new(Chord.Parse(chord));

    [Fact]
    public void Ctrl_then_Win_starts_and_releasing_either_stops()
    {
        var m = Machine();
        Assert.Equal(HotkeyAction.None, m.OnKey(LCtrl, true));
        Assert.Equal(HotkeyAction.Start, m.OnKey(LWin, true));
        Assert.True(m.IsActive);
        Assert.Equal(HotkeyAction.Stop, m.OnKey(LWin, false));
        Assert.False(m.IsActive);
        Assert.Equal(HotkeyAction.None, m.OnKey(LCtrl, false));
    }

    [Fact]
    public void Win_then_Ctrl_also_starts_and_Ctrl_release_stops()
    {
        var m = Machine();
        m.OnKey(LWin, true);
        Assert.Equal(HotkeyAction.Start, m.OnKey(LCtrl, true));
        Assert.Equal(HotkeyAction.Stop, m.OnKey(LCtrl, false));
    }

    [Fact]
    public void Right_hand_modifiers_count()
    {
        var m = Machine();
        m.OnKey(RCtrl, true);
        Assert.Equal(HotkeyAction.Start, m.OnKey(RWin, true));
    }

    [Fact]
    public void Key_repeat_does_not_restart()
    {
        var m = Machine();
        m.OnKey(LCtrl, true);
        Assert.Equal(HotkeyAction.Start, m.OnKey(LWin, true));
        Assert.Equal(HotkeyAction.None, m.OnKey(LWin, true));
        Assert.Equal(HotkeyAction.None, m.OnKey(LCtrl, true));
    }

    [Fact]
    public void Another_key_while_active_cancels_and_then_waits_for_full_release()
    {
        var m = Machine();
        m.OnKey(LCtrl, true); m.OnKey(LWin, true);
        Assert.Equal(HotkeyAction.Cancel, m.OnKey(D, true));
        Assert.False(m.IsActive);
        Assert.Equal(HotkeyAction.None, m.OnKey(D, false));
        Assert.Equal(HotkeyAction.None, m.OnKey(LWin, false));
        // Ctrl still held; pressing Win again must NOT start until everything was released
        Assert.Equal(HotkeyAction.None, m.OnKey(LWin, true));
        m.OnKey(LWin, false); m.OnKey(LCtrl, false);
        m.OnKey(LCtrl, true);
        Assert.Equal(HotkeyAction.Start, m.OnKey(LWin, true));
    }

    [Fact]
    public void Extra_key_held_before_the_chord_prevents_start()
    {
        var m = Machine();
        m.OnKey(D, true);
        m.OnKey(LCtrl, true);
        Assert.Equal(HotkeyAction.None, m.OnKey(LWin, true));
        Assert.False(m.IsActive);
    }

    [Fact]
    public void Extra_modifier_prevents_start()
    {
        var m = Machine();
        m.OnKey(LShift, true); m.OnKey(LCtrl, true);
        Assert.Equal(HotkeyAction.None, m.OnKey(LWin, true));
    }

    [Fact]
    public void Chord_with_a_main_key()
    {
        var m = Machine("Ctrl+Shift+Space");
        m.OnKey(LCtrl, true); m.OnKey(LShift, true);
        Assert.Equal(HotkeyAction.Start, m.OnKey(Space, true));
        Assert.Equal(HotkeyAction.Stop, m.OnKey(Space, false));
    }

    [Fact]
    public void Releasing_a_modifier_of_a_key_chord_stops()
    {
        var m = Machine("Alt+F9");
        m.OnKey(LAlt, true);
        Assert.Equal(HotkeyAction.Start, m.OnKey(F9, true));
        Assert.Equal(HotkeyAction.Stop, m.OnKey(LAlt, false));
    }

    [Fact]
    public void Changing_the_chord_resets_state()
    {
        var m = Machine();
        m.OnKey(LCtrl, true); m.OnKey(LWin, true);
        m.Chord = Chord.Parse("Alt+F9");
        Assert.False(m.IsActive);
        m.OnKey(LCtrl, false); m.OnKey(LWin, false);
        m.OnKey(LAlt, true);
        Assert.Equal(HotkeyAction.Start, m.OnKey(F9, true));
    }

    [Theory]
    [InlineData("Ctrl+Win")]
    [InlineData("Ctrl+Shift+Space")]
    [InlineData("Alt+F9")]
    [InlineData("Ctrl+Alt+D")]
    [InlineData("Win+Alt")]
    public void Parse_format_round_trips(string text) => Assert.Equal(text, Chord.Parse(text).ToString());

    [Fact]
    public void Parse_is_forgiving_about_case_and_spaces_and_order()
    {
        Assert.Equal("Ctrl+Win", Chord.Parse(" win + CTRL ").ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl")]
    [InlineData("D")]
    [InlineData("Ctrl+Banana")]
    [InlineData("Ctrl+D+F9")]
    public void Invalid_chords_are_rejected(string text)
    {
        Assert.False(Chord.TryParse(text, out _));
        Assert.Throws<FormatException>(() => Chord.Parse(text));
    }

    [Fact]
    public void FromKeys_builds_the_chord_from_pressed_keys_ignoring_left_right_and_extra_keys()
    {
        Assert.Equal("Ctrl+Win", Chord.FromKeys([LCtrl, RWin]).ToString());
        Assert.Equal("Ctrl+Shift+Space", Chord.FromKeys([RCtrl, LShift, Space]).ToString());
        Assert.Equal("Alt+F9", Chord.FromKeys([LAlt, F9]).ToString());
        Assert.Equal(0, Chord.FromKeys([LCtrl]).Key);
    }

    [Fact]
    public void Win_chords_are_flagged_so_the_start_menu_can_be_suppressed()
    {
        Assert.True(Chord.Parse("Ctrl+Win").UsesWin);
        Assert.False(Chord.Parse("Ctrl+Shift+Space").UsesWin);
    }
}

using Talkto.Core.Hotkeys;

namespace Talkto.Core.Tests;

public class HandsFreeTests
{
    private const int Ctrl = Chord.VkCtrl, Win = Chord.VkWin, A = 0x41, Esc = Chord.VkEsc;

    private long _t;
    private HotkeyStateMachine Machine() => new(Chord.Default, () => _t);

    private static HotkeyAction Press(HotkeyStateMachine m)
    {
        m.OnKey(Ctrl, true);
        return m.OnKey(Win, true);
    }

    private static HotkeyAction Release(HotkeyStateMachine m)
    {
        var a = m.OnKey(Win, false);
        var b = m.OnKey(Ctrl, false);
        return a != HotkeyAction.None ? a : b;
    }

    /// <summary>A quick tap: press, wait, release.</summary>
    private HotkeyAction Tap(HotkeyStateMachine m, int heldMs = 120)
    {
        Assert.Equal(HotkeyAction.Start, Press(m));
        _t += heldMs;
        return Release(m);
    }

    [Fact]
    public void A_normal_hold_is_unchanged_and_never_hands_free()
    {
        var m = Machine();
        Assert.Equal(HotkeyAction.Start, Press(m));
        _t += 900;
        Assert.Equal(HotkeyAction.Stop, Release(m));
        _t += 100;
        Assert.Equal(HotkeyAction.Start, Press(m)); // a second hold soon after a long one is just another hold
    }

    [Fact]
    public void Two_quick_taps_start_a_hands_free_recording_that_survives_release_and_other_keys()
    {
        var m = Machine();
        Assert.Equal(HotkeyAction.Stop, Tap(m));
        _t += 150;
        Assert.Equal(HotkeyAction.StartHandsFree, Press(m));
        Assert.True(m.IsLatched);
        _t += 80;
        Assert.Equal(HotkeyAction.None, Release(m));
        Assert.True(m.IsLatched);
        Assert.Equal(HotkeyAction.None, m.OnKey(A, true));
        Assert.Equal(HotkeyAction.None, m.OnKey(A, false));
        Assert.Equal(HotkeyAction.None, m.OnKey(Esc, true));   // no Esc discard
        Assert.Equal(HotkeyAction.None, m.OnKey(Esc, false));
        Assert.True(m.IsLatched);
    }

    [Fact]
    public void Pressing_the_chord_again_stops_it_and_the_release_does_nothing_and_a_new_hold_works()
    {
        var m = Machine();
        Tap(m); _t += 150; Press(m); Release(m);
        _t += 5000;
        Assert.Equal(HotkeyAction.Stop, Press(m));
        Assert.False(m.IsActive);
        Assert.Equal(HotkeyAction.None, Release(m));
        _t += 1000;
        Assert.Equal(HotkeyAction.Start, Press(m));
    }

    [Fact]
    public void Holding_the_second_press_does_not_stop_it_by_wiggling_one_key()
    {
        var m = Machine();
        Tap(m); _t += 150; Press(m);
        m.OnKey(Ctrl, false);                                   // still holding Win: not everything was let go
        Assert.Equal(HotkeyAction.None, m.OnKey(Ctrl, true));   // so this is not "pressed again"
        Assert.True(m.IsLatched);
    }

    [Fact]
    public void Releasing_the_two_keys_one_after_the_other_then_pressing_one_then_the_other_stops()
    {
        var m = Machine();
        Tap(m); _t += 150; Press(m); Release(m);
        Assert.Equal(HotkeyAction.None, m.OnKey(Win, true));    // half a chord is not a stop
        Assert.Equal(HotkeyAction.Stop, m.OnKey(Ctrl, true));
    }

    [Fact]
    public void A_slow_second_press_is_a_plain_hold()
    {
        var m = Machine();
        Tap(m); _t += HotkeyStateMachine.DoubleTapGapMs + 50;
        Assert.Equal(HotkeyAction.Start, Press(m));
        Assert.False(m.IsLatched);
    }

    [Fact]
    public void A_long_first_press_is_not_a_tap()
    {
        var m = Machine();
        Tap(m, heldMs: HotkeyStateMachine.TapMs + 1); _t += 100;
        Assert.Equal(HotkeyAction.Start, Press(m));
    }

    [Fact]
    public void Another_key_between_the_taps_cancels_the_double_tap()
    {
        var m = Machine();
        Tap(m); _t += 100;
        m.OnKey(A, true); m.OnKey(A, false);
        Assert.Equal(HotkeyAction.Start, Press(m));
    }

    [Fact]
    public void It_can_be_switched_off()
    {
        var m = Machine(); m.HandsFree = false;
        Tap(m); _t += 100;
        Assert.Equal(HotkeyAction.Start, Press(m));
        Assert.False(m.IsLatched);
    }

    [Fact]
    public void Ending_it_from_outside_frees_the_machine_for_the_next_press()
    {
        var m = Machine();
        Tap(m); _t += 100; Press(m); Release(m);
        m.EndLatched();
        Assert.False(m.IsActive);
        _t += 2000;
        Assert.Equal(HotkeyAction.Start, Press(m));
    }

    [Fact]
    public void Ending_it_from_outside_while_the_keys_are_down_waits_for_their_release()
    {
        var m = Machine();
        Tap(m); _t += 100; Press(m);
        m.EndLatched();
        Assert.Equal(HotkeyAction.None, Release(m));
        _t += 2000;
        Assert.Equal(HotkeyAction.Start, Press(m));
    }

    [Fact]
    public void Three_quick_taps_do_not_chain_into_a_second_hands_free_recording()
    {
        var m = Machine();
        Tap(m); _t += 100; Press(m); Release(m);   // latched
        _t += 100;
        Assert.Equal(HotkeyAction.Stop, Press(m)); // third tap stops it
        Release(m); _t += 100;
        Assert.Equal(HotkeyAction.Start, Press(m)); // the stop was not a tap-release, so no new double tap
    }
}

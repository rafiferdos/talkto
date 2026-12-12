using Talkto.Core.Orb;

namespace Talkto.Core.Tests;

public class OrbDynamicsTests
{
    private static OrbDynamics Run(OrbMode mode, float level, double seconds, bool reduced = false, OrbDynamics? d = null)
    {
        d ??= new OrbDynamics();
        for (double t = 0; t < seconds; t += 1.0 / 60) d.Step(1.0 / 60, mode, level, reduced);
        return d;
    }

    [Fact]
    public void The_intro_takes_about_two_seconds_and_stops_at_one()
    {
        var d = Run(OrbMode.Idle, 0, 1.1);
        Assert.InRange(d.Intro, 0.4, 0.6);
        Assert.Equal(1f, Run(OrbMode.Idle, 0, 3, d: d).Intro);
    }

    [Fact]
    public void Voice_raises_the_rim_quickly_and_lets_it_fall_slowly()
    {
        var d = Run(OrbMode.Listening, 0.5f, 0.15);
        Assert.True(d.Level > 0.8f, $"attack too slow: {d.Level}");
        float peak = d.Level;
        Run(OrbMode.Listening, 0f, 0.15, d: d);
        Assert.True(d.Level > peak * 0.4f, $"release too fast: {d.Level}");
        Run(OrbMode.Listening, 0f, 2, d: d);
        Assert.True(d.Level < 0.01f);
    }

    [Fact]
    public void Thinking_crackles_steadily_and_swirls_the_dust_and_idle_does_neither()
    {
        var thinking = Run(OrbMode.Thinking, 0, 3);
        Assert.InRange(thinking.Level, 0.3f, 0.45f);
        Assert.True(thinking.Swirl > 0.95f);
        var idle = Run(OrbMode.Idle, 0, 3);
        Assert.True(idle.Level < 0.01f && idle.Swirl < 0.01f);
    }

    [Fact]
    public void A_pulse_fades_away_by_itself_and_a_weaker_one_does_not_cut_a_stronger_one()
    {
        var d = new OrbDynamics();
        d.Pulse(1); d.Pulse(0.2f);
        Assert.Equal(1f, d.Surge);
        Run(OrbMode.Idle, 0, 3, d: d);
        Assert.True(d.Surge < 0.01f);
    }

    [Fact]
    public void The_colour_eases_to_the_detected_tone_and_back_without_jumping()
    {
        var d = new OrbDynamics();
        d.SetTone("Sad");
        d.Step(1.0 / 60, OrbMode.Idle, 0);
        Assert.InRange(d.Tint.B, OrbTone.Default.B + 0.001f, OrbTone.Tint("Sad").B - 0.1f); // one frame moves it only part of the way
        Run(OrbMode.Idle, 0, 3, d: d);
        Assert.Equal(OrbTone.Tint("Sad").B, d.Tint.B, 2);
        d.SetTone(null);
        Run(OrbMode.Idle, 0, 3, d: d);
        Assert.Equal(OrbTone.Default.R, d.Tint.R, 2);
    }

    [Fact]
    public void Unknown_and_calm_tones_use_the_default_and_real_tones_differ_from_it()
    {
        Assert.Equal(OrbTone.Default, OrbTone.Tint("Calm"));
        Assert.Equal(OrbTone.Default, OrbTone.Tint("nonsense"));
        Assert.Equal(OrbTone.Default, OrbTone.Tint(null));
        foreach (var t in new[] { "Happy", "Sad", "Angry", "Fearful", "Whispering" }) Assert.NotEqual(OrbTone.Default, OrbTone.Tint(t));
    }

    [Fact]
    public void Reduced_motion_skips_the_intro_and_calms_everything()
    {
        var d = Run(OrbMode.Listening, 1f, 1, reduced: true);
        Assert.Equal(1f, d.Intro);
        Assert.True(d.Level <= 0.31f);
        d.Pulse(1); d.Step(1.0 / 60, OrbMode.Thinking, 0, true);
        Assert.Equal(0f, d.Surge);
        Assert.Equal(0f, d.Swirl);
    }

    [Fact]
    public void A_stalled_frame_cannot_make_it_jump()
    {
        var d = new OrbDynamics();
        d.Step(30, OrbMode.Listening, 1f);   // the app was asleep for 30 s: the step is clamped
        Assert.True(d.Intro < 0.2f);
    }

    [Fact]
    public void Restart_plays_the_intro_again()
    {
        var d = Run(OrbMode.Idle, 0, 3);
        d.Restart();
        Assert.Equal(0f, d.Intro);
    }

    [Fact]
    public void The_hot_core_is_nearly_white_but_keeps_the_hue()
    {
        var h = OrbTone.Hot(new Rgb(1f, 0.3f, 0.3f));
        Assert.True(h.R >= 0.99f && h.G > 0.7f && h.B > 0.7f);
        Assert.True(h.R > h.G);
    }
}

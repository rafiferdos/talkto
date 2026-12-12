namespace Talkto.Core.Orb;

public enum OrbMode { Idle, Listening, Thinking }

/// <summary>An RGB colour with channels 0..1, as the GPU wants it.</summary>
public readonly record struct Rgb(float R, float G, float B)
{
    public static Rgb Lerp(Rgb a, Rgb b, float t) => new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);
}

/// <summary>The orb's colour for a tone the speech model detected. Everything else is the default aurora teal.</summary>
public static class OrbTone
{
    public static readonly Rgb Default = new(0.36f, 1.00f, 0.78f);

    public static Rgb Tint(string? tone) => tone switch
    {
        "Happy" => new(1.00f, 0.85f, 0.35f),
        "Excitement" => new(1.00f, 0.60f, 0.25f),
        "Surprised" => new(1.00f, 0.55f, 0.85f),
        "Angry" or "Shouting" => new(1.00f, 0.30f, 0.30f),
        "Annoyed" => new(1.00f, 0.45f, 0.30f),
        "Disgusted" => new(0.60f, 0.85f, 0.30f),
        "Fearful" => new(0.60f, 0.50f, 1.00f),
        "Sad" => new(0.35f, 0.55f, 1.00f),
        "Laughing" => new(0.80f, 1.00f, 0.40f),
        "Rushed" => new(1.00f, 0.75f, 0.30f),
        "Slow" => new(0.35f, 0.80f, 1.00f),
        "Whispering" => new(0.75f, 0.70f, 1.00f),
        _ => Default, // Calm, no tone, or anything unknown
    };

    /// <summary>The bright core colour of the rim: the tint pulled most of the way to white.</summary>
    public static Rgb Hot(Rgb tint) => Rgb.Lerp(tint, new Rgb(1, 1, 1), 0.75f);
}

/// <summary>
/// The orb's motion, apart from the drawing. Feed it the time step, the mode and the raw microphone level; read back the smoothed
/// numbers the shader uses. Pure maths so it can be tested: fast attack and slow release on the voice, an impulse that fades,
/// a colour that eases to the detected tone, and a stiller orb when the user turned animations off.
/// </summary>
public sealed class OrbDynamics
{
    private Rgb _targetTint = OrbTone.Default;

    /// <summary>0..1: how hard the rim crackles (voice-driven when listening, steady when thinking).</summary>
    public float Level { get; private set; }
    /// <summary>0..1: an impulse (a click, a finished transcript) that fades by itself.</summary>
    public float Surge { get; private set; }
    /// <summary>0..1: the intro (the rim unfolds, the dust is revealed top to bottom).</summary>
    public float Intro { get; private set; }
    /// <summary>0..1: how strongly the dust swirls (thinking).</summary>
    public float Swirl { get; private set; }
    public Rgb Tint { get; private set; } = OrbTone.Default;

    public const double IntroSeconds = 2.2;

    /// <summary>Plays the intro again (the orb has just appeared).</summary>
    public void Restart() { Intro = 0; Surge = 0; Level = 0; Swirl = 0; }

    public void Pulse(float amount = 1f) => Surge = MathF.Max(Surge, Math.Clamp(amount, 0f, 1f));

    /// <summary>Eases the colour toward a tone's tint; null goes back to the default.</summary>
    public void SetTone(string? tone) => _targetTint = OrbTone.Tint(tone);

    public void Step(double dt, OrbMode mode, float rawLevel, bool reducedMotion = false)
    {
        dt = Math.Clamp(dt, 0, 0.25);
        Intro = reducedMotion ? 1 : (float)Math.Min(1, Intro + dt / IntroSeconds);

        float target = mode switch
        {
            OrbMode.Listening => MathF.Sqrt(Math.Clamp(rawLevel * 3f, 0f, 1f)),
            OrbMode.Thinking => 0.38f,
            _ => 0f,
        };
        if (reducedMotion) target *= 0.3f;
        Level = Approach(Level, target, dt, target > Level ? 0.04 : 0.25);

        Surge = reducedMotion ? 0 : Approach(Surge, 0, dt, 0.5);
        Swirl = Approach(Swirl, mode == OrbMode.Thinking && !reducedMotion ? 1f : 0f, dt, 0.4);
        Tint = Rgb.Lerp(Tint, _targetTint, 1f - MathF.Exp((float)(-dt / 0.35)));
    }

    /// <summary>Exponential approach to a target with time constant tau (seconds), independent of the frame rate.</summary>
    private static float Approach(float value, float target, double dt, double tau) =>
        value + (target - value) * (1f - MathF.Exp((float)(-dt / tau)));
}

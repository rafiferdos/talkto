namespace Talkto.Core.Audio;

/// <summary>The voice line of the pill: a sine carrier whose height follows the recent microphone level.</summary>
public static class Waveform
{
    public const int PointCount = 48;
    private const float Waves = 5f;       // carrier cycles across the line
    private const float RestingLevel = 0.06f; // a faint ripple stays visible in silence, so the line never looks dead while recording

    /// <summary>
    /// Fills <paramref name="y"/> with offsets in -1..1 (0 is the centre line, to be scaled by half the line height).
    /// <paramref name="levels"/> is the level history (0..1), oldest first, one value per point; the newest is last.
    /// <paramref name="amplitude"/> (0..1) fades the whole line to flat. Both ends are always 0, so the line seems to come out of nothing.
    /// </summary>
    public static void Fill(ReadOnlySpan<float> levels, double phase, float amplitude, Span<float> y)
    {
        int n = y.Length;
        if (levels.Length != n) throw new ArgumentException("levels and y must have the same length");
        for (int i = 0; i < n; i++)
        {
            float t = n > 1 ? i / (float)(n - 1) : 0.5f;
            float taper = MathF.Sin(MathF.PI * t);
            float level = Math.Clamp(levels[i], 0f, 1f);
            float height = RestingLevel + (1f - RestingLevel) * level;
            y[i] = taper * height * Math.Clamp(amplitude, 0f, 1f) * MathF.Sin((float)phase + 2f * MathF.PI * Waves * t);
        }
    }
}

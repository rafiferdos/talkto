using Talkto.Core.Audio;

namespace Talkto.Core.Tests;

public class WaveformTests
{
    private static float[] Loud() => Enumerable.Repeat(1f, Waveform.PointCount).ToArray();

    [Fact]
    public void Both_ends_sit_on_the_centre_line()
    {
        var y = new float[Waveform.PointCount];
        Waveform.Fill(Loud(), 1.3, 1f, y);
        Assert.Equal(0f, y[0], 4);
        Assert.Equal(0f, y[^1], 4);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(2.0)]
    [InlineData(100.0)]
    public void Offsets_stay_within_minus_one_and_one(double phase)
    {
        var y = new float[Waveform.PointCount];
        Waveform.Fill(Loud(), phase, 1f, y);
        Assert.All(y, v => Assert.InRange(v, -1f, 1f));
        Assert.Contains(y, v => Math.Abs(v) > 0.5f); // a loud signal really draws a tall line
    }

    [Fact]
    public void Zero_amplitude_is_a_flat_line()
    {
        var y = new float[Waveform.PointCount];
        Waveform.Fill(Loud(), 0.7, 0f, y);
        Assert.All(y, v => Assert.Equal(0f, v));
    }

    [Fact]
    public void Silence_keeps_a_faint_ripple_and_louder_is_taller()
    {
        var quiet = new float[Waveform.PointCount]; var loud = new float[Waveform.PointCount];
        Waveform.Fill(new float[Waveform.PointCount], 1.0, 1f, quiet);
        Waveform.Fill(Loud(), 1.0, 1f, loud);
        Assert.Contains(quiet, v => v != 0f);
        Assert.True(loud.Max(Math.Abs) > quiet.Max(Math.Abs));
    }

    [Fact]
    public void Mismatched_lengths_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => Waveform.Fill(new float[3], 0, 1f, new float[Waveform.PointCount]));
    }
}

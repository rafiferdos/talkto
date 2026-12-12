using System.Buffers.Binary;
using System.Text;

namespace Talkto.Core.Audio;

/// <summary>16-bit mono PCM WAV files (what the speech engine takes).</summary>
public static class WavWriter
{
    public const int SampleRate = 16000;
    public const int HeaderSize = 44;
    /// <summary>16-bit mono: two bytes per sample.</summary>
    public const int BytesPerSecond = SampleRate * 2;

    public static byte[] Header(int dataBytes, int sampleRate = SampleRate)
    {
        var h = new byte[HeaderSize];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(h, 0);
        BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(4), 36 + dataBytes);
        Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(h, 8);
        BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(h.AsSpan(20), 1);              // PCM
        BinaryPrimitives.WriteInt16LittleEndian(h.AsSpan(22), 1);              // mono
        BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(24), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(28), sampleRate * 2); // byte rate
        BinaryPrimitives.WriteInt16LittleEndian(h.AsSpan(32), 2);              // block align
        BinaryPrimitives.WriteInt16LittleEndian(h.AsSpan(34), 16);
        Encoding.ASCII.GetBytes("data").CopyTo(h, 36);
        BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(40), dataBytes);
        return h;
    }

    public static byte[] ToWavBytes(ReadOnlySpan<byte> pcm16, int sampleRate = SampleRate)
    {
        var all = new byte[HeaderSize + pcm16.Length];
        Header(pcm16.Length, sampleRate).CopyTo(all, 0);
        pcm16.CopyTo(all.AsSpan(HeaderSize));
        return all;
    }

    public static void Write(string path, ReadOnlySpan<byte> pcm16, int sampleRate = SampleRate)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir) Directory.CreateDirectory(dir);
        File.WriteAllBytes(path, ToWavBytes(pcm16, sampleRate));
    }

    public static int DurationMs(int pcmBytes, int sampleRate = SampleRate) => (int)(pcmBytes * 1000L / (sampleRate * 2));
}

public static class AudioLevel
{
    /// <summary>Loudest sample in a 16-bit PCM buffer, 0..1.</summary>
    public static float Peak(ReadOnlySpan<byte> pcm16)
    {
        int max = 0;
        for (int i = 0; i + 1 < pcm16.Length; i += 2)
            max = Math.Max(max, Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(pcm16.Slice(i, 2))));
        return Math.Min(1f, max / 32768f);
    }
}

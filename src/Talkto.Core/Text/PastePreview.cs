namespace Talkto.Core.Text;

/// <summary>The first words of what was just pasted, as the capsule shows them (“Please remind me to send the…”).</summary>
public static class PastePreview
{
    public const int MaxLength = 46;

    public static string Of(string text)
    {
        var oneLine = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (oneLine.Length <= MaxLength) return "“" + oneLine + "”";
        // Cut at a word boundary (a preview ending in "report t…" reads as a mistake), and never in the middle of an emoji.
        int cut = oneLine.LastIndexOf(' ', MaxLength);
        if (cut < MaxLength / 2) cut = char.IsHighSurrogate(oneLine[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
        return "“" + oneLine[..cut].TrimEnd(' ', ',', '.', ';', ':') + "…”";
    }
}

using System.Text.RegularExpressions;

namespace Talkto.Core.Text;

public sealed record WordEntry(string Find, string Replace, long Id = 0);

/// <summary>Personal find-and-replace fixes applied after transcription.</summary>
public static class WordList
{
    public static string Apply(string text, IEnumerable<WordEntry> entries)
    {
        if (string.IsNullOrEmpty(text)) return text;
        // Longest first so "open ai" wins over "open".
        foreach (var e in entries.Where(e => !string.IsNullOrWhiteSpace(e.Find)).OrderByDescending(e => e.Find.Length))
        {
            // Word boundaries only where the find text itself starts/ends with a word character.
            var left = IsWordChar(e.Find[0]) ? @"(?<![\p{L}\p{N}_])" : "";
            var right = IsWordChar(e.Find[^1]) ? @"(?![\p{L}\p{N}_])" : "";
            var replacement = e.Replace;
            text = Regex.Replace(text, left + Regex.Escape(e.Find) + right, _ => replacement,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        return text;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
}

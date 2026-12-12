namespace Talkto.Core.Notes;

/// <summary>Keep-style note colours. A note stores the colour NAME; the theme decides which variant is shown.</summary>
public static class NoteColors
{
    public const string Default = "Default";

    public static readonly IReadOnlyList<string> Names =
        ["Default", "Red", "Orange", "Yellow", "Green", "Teal", "Blue", "DarkBlue", "Purple", "Pink", "Brown", "Gray"];

    private static readonly Dictionary<string, (string Light, string Dark)> Fill = new()
    {
        ["Default"] = ("#FFFFFF", "#202124"),
        ["Red"] = ("#F28B82", "#5C2B29"),
        ["Orange"] = ("#FBBC04", "#614A19"),
        ["Yellow"] = ("#FFF475", "#635D19"),
        ["Green"] = ("#CCFF90", "#345920"),
        ["Teal"] = ("#A7FFEB", "#16504B"),
        ["Blue"] = ("#CBF0F8", "#2D555E"),
        ["DarkBlue"] = ("#AECBFA", "#1E3A5F"),
        ["Purple"] = ("#D7AEFB", "#42275E"),
        ["Pink"] = ("#FDCFE8", "#5B2245"),
        ["Brown"] = ("#E6C9A8", "#442F19"),
        ["Gray"] = ("#E8EAED", "#3C3F43"),
    };

    public const string TextLight = "#202124", TextDark = "#E8EAED";
    public const string SecondaryLight = "#34373A", SecondaryDark = "#D2D5D9";

    public static bool IsKnown(string? name) => name != null && Fill.ContainsKey(name);

    /// <summary>The fill for a colour name in the given theme; unknown names fall back to Default.</summary>
    public static string Hex(string? name, bool dark)
    {
        var (l, d) = Fill.TryGetValue(name ?? "", out var v) ? v : Fill[Default];
        return dark ? d : l;
    }

    public static string Text(bool dark) => dark ? TextDark : TextLight;
    public static string Secondary(bool dark) => dark ? SecondaryDark : SecondaryLight;

    /// <summary>WCAG 2.x contrast ratio between two #RRGGBB colours.</summary>
    public static double Contrast(string a, string b)
    {
        var (hi, lo) = (Luminance(a), Luminance(b));
        if (hi < lo) (hi, lo) = (lo, hi);
        return (hi + 0.05) / (lo + 0.05);
    }

    private static double Luminance(string hex)
    {
        static double Lin(int c) { var s = c / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        int r = Convert.ToInt32(hex.Substring(1, 2), 16), g = Convert.ToInt32(hex.Substring(3, 2), 16), b = Convert.ToInt32(hex.Substring(5, 2), 16);
        return 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);
    }
}

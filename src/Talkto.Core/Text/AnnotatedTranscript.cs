using System.Text.RegularExpressions;

namespace Talkto.Core.Text;

public enum ToneKind { Text, Pause, Event }

/// <summary>One piece of an annotated transcript. Text pieces carry the emotion/delivery spans they sit in and an emphasis level 0 to 3.</summary>
public sealed record ToneToken(ToneKind Kind, string Text, string? Emotion = null, string? Delivery = null, int Emphasis = 0);

/// <summary>Kitten's annotated transcript ("[Sad][Whispering]I'm (sorry)[/Whispering][/Sad] [Pause_medium] [Accent='american-english']") as renderable tokens.</summary>
public sealed partial class AnnotatedTranscript
{
    public static readonly IReadOnlySet<string> Emotions = new HashSet<string>(StringComparer.Ordinal)
        { "Angry", "Annoyed", "Disgusted", "Excitement", "Fearful", "Happy", "Sad", "Surprised" };
    public static readonly IReadOnlySet<string> Deliveries = new HashSet<string>(StringComparer.Ordinal)
        { "Calm", "Laughing", "Rushed", "Shouting", "Slow", "Whispering" };
    public static readonly IReadOnlySet<string> Events = new HashSet<string>(StringComparer.Ordinal)
        { "Sigh", "Breath", "Chuckle", "Gasp", "Inhale", "Pant", "Laugh", "Exhale", "Hmm", "Clear_throat" };

    public IReadOnlyList<ToneToken> Tokens { get; }
    public string? Accent { get; }
    /// <summary>The tone that best describes the clip (an emotion first, then a delivery), or null when nothing stands out.</summary>
    public string? DominantTone { get; }
    /// <summary>True when the text carries any emotion, delivery, emphasis, pause or sound at all.</summary>
    public bool HasAnnotations { get; }

    private AnnotatedTranscript(List<ToneToken> tokens, string? accent, string? tone)
    {
        Tokens = tokens; Accent = accent; DominantTone = tone;
        HasAnnotations = tokens.Any(t => t.Kind != ToneKind.Text || t.Emotion != null || t.Delivery != null || t.Emphasis > 0);
    }

    /// <summary>The words only, as they were pasted (no tags).</summary>
    public string PlainText() => string.Concat(Tokens.Where(t => t.Kind == ToneKind.Text).Select(t => t.Text)).Trim();

    [GeneratedRegex(@"\[(/?)([A-Za-z_]+)(?:='([^']*)')?\]|(\({1,3})([^()\[\]\s]+)(\){1,3})|[^\[(]+|[\[(]")]
    private static partial Regex Piece();

    public static AnnotatedTranscript Parse(string? enriched)
    {
        var tokens = new List<ToneToken>();
        string? accent = null;
        var emotions = new Stack<string>(); var deliveries = new Stack<string>();
        var weight = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (Match m in Piece().Matches(enriched ?? ""))
        {
            if (m.Groups[2].Success)
            {
                var closing = m.Groups[1].Value == "/"; var name = m.Groups[2].Value;
                if (name == "Accent") { if (!closing) accent = m.Groups[3].Value; }
                else if (Emotions.Contains(name)) Toggle(emotions, name, closing);
                else if (Deliveries.Contains(name)) Toggle(deliveries, name, closing);
                else if (name.StartsWith("Pause", StringComparison.Ordinal)) { if (!closing) tokens.Add(new ToneToken(ToneKind.Pause, name.EndsWith("long", StringComparison.Ordinal) ? "long" : "medium")); }
                else if (Events.Contains(name)) { if (!closing) tokens.Add(new ToneToken(ToneKind.Event, name)); }
                else tokens.Add(new ToneToken(ToneKind.Text, m.Value, emotions.FirstOrDefault(), deliveries.FirstOrDefault())); // not ours: keep it visible
                continue;
            }
            int level = m.Groups[4].Success ? Math.Min(Math.Min(m.Groups[4].Length, m.Groups[6].Length), 3) : 0;
            var text = m.Groups[5].Success ? m.Groups[5].Value : m.Value;
            var emo = emotions.FirstOrDefault(); var del = deliveries.FirstOrDefault();
            tokens.Add(new ToneToken(ToneKind.Text, text, emo, del, level));
            int words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
            if (words > 0) { if (emo != null) weight[emo] = weight.GetValueOrDefault(emo) + words; if (del != null) weight[del] = weight.GetValueOrDefault(del) + words; }
        }
        return new AnnotatedTranscript(tokens, accent, Dominant(weight));
    }

    private static void Toggle(Stack<string> stack, string name, bool closing)
    {
        if (!closing) { stack.Push(name); return; }
        if (stack.Count > 0 && stack.Peek() == name) stack.Pop();
    }

    // A single word tagged "Calm" is noise, not a mood: it needs two words. Other tones count from one.
    private static string? Dominant(Dictionary<string, int> weight)
    {
        string? best = null; int bestScore = 0;
        foreach (var (tone, words) in weight)
        {
            if (tone == "Calm" && words < 2) continue;
            int score = words * (Emotions.Contains(tone) ? 3 : 1); // an emotion outranks a delivery of the same length
            if (score > bestScore) { best = tone; bestScore = score; }
        }
        return best;
    }
}

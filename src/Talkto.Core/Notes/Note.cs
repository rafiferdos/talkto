namespace Talkto.Core.Notes;

public enum NoteKind { Text, List }

/// <summary>Which notes a query returns (Keep's Notes / Archive / Trash).</summary>
public enum NoteView { Notes, Archive, Trash }

public sealed record NoteItem(long Id, string Text, bool Checked);

public sealed record Note(
    long Id, string Title, string Body, NoteKind Kind, string Color, bool Pinned, bool Archived,
    DateTime? TrashedUtc, DateTime CreatedUtc, DateTime UpdatedUtc,
    long? SourceDictationId, string? AudioPath, string? EnrichText, string? Tone,
    IReadOnlyList<NoteItem> Items, IReadOnlyList<string> Labels, IReadOnlyList<string> Images)
{
    /// <summary>A new, empty, unsaved note (Id 0).</summary>
    public static Note Blank(NoteKind kind = NoteKind.Text) => new(
        0, "", "", kind, NoteColors.Default, false, false, null, DateTime.UtcNow, DateTime.UtcNow,
        null, null, null, null, [], [], []);

    public bool IsEmpty => Title.Trim().Length == 0 && Body.Trim().Length == 0
        && Items.All(i => i.Text.Trim().Length == 0) && Images.Count == 0 && AudioPath == null;
}

public sealed record NoteFilter(NoteView View = NoteView.Notes, string? Search = null, string? Label = null, string? Color = null, bool? HasImages = null, bool? HasAudio = null, NoteKind? Kind = null);

using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Talkto.Core.Notes;
using Talkto.Core.Orb;
using Windows.UI;

namespace Talkto.App.Views.Notes;

internal static class Hex
{
    public static Color Parse(string hex) =>
        Color.FromArgb(0xFF, Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));

    public static SolidColorBrush Brush(string hex) => new(Parse(hex));
}

internal sealed class ItemVm(NoteItem item)
{
    public string Text => item.Text;
    public bool Checked => item.Checked;
    /// <summary>Segoe Fluent Icons: a box, or a ticked box.</summary>
    public string Glyph => item.Checked ? "" : "";
    public Windows.UI.Text.TextDecorations Decorations => item.Checked ? Windows.UI.Text.TextDecorations.Strikethrough : Windows.UI.Text.TextDecorations.None;
    public double TextOpacity => item.Checked ? 0.7 : 1;
}

/// <summary>What one card shows. Rebuilt from the stored note on every reload; only the theme brushes and the selection change in place.</summary>
internal sealed class NoteVm : INotifyPropertyChanged
{
    private const int MaxItemsOnCard = 8;

    private bool _selected;
    private SolidColorBrush _card = null!, _border = null!, _text = null!, _secondary = null!, _toolbar = null!;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(params string[] names) { foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n)); }

    /// <summary>How the card arrives: the first load staggers in, a card added later pops in, the rest are simply there.</summary>
    public enum Arrival { None, Stagger, Pop }
    public Arrival Entrance { get; set; }
    public int Index { get; set; }

    public Note Note { get; }
    public long Id => Note.Id;

    public NoteVm(Note note, bool dark)
    {
        Note = note;
        var items = note.Items.Where(i => i.Text.Trim().Length > 0).ToList();
        // Keep shows unticked items first and the ticked ones after them.
        Items = items.OrderBy(i => i.Checked).Take(MaxItemsOnCard).Select(i => new ItemVm(i)).ToList();
        MoreItems = Math.Max(0, items.Count - MaxItemsOnCard);
        var tint = OrbTone.Tint(note.Tone);
        ToneBrush = new SolidColorBrush(Color.FromArgb(0xFF, (byte)(tint.R * 255), (byte)(tint.G * 255), (byte)(tint.B * 255)));
        if (note.Images.Count > 0 && File.Exists(note.Images[0]))
        {   // decoded at about card width, so a big photo does not cost a big bitmap
            try { Thumb = new BitmapImage(new Uri(note.Images[0])) { DecodePixelWidth = 320 }; }
            catch (Exception e) when (e is UriFormatException or ArgumentException) { Thumb = null; }
        }
        ApplyTheme(dark);
    }

    public void ApplyTheme(bool dark)
    {
        _card = Hex.Brush(NoteColors.Hex(Note.Color, dark));
        _text = Hex.Brush(NoteColors.Text(dark));
        _secondary = Hex.Brush(NoteColors.Secondary(dark));
        // The white / dark default card needs an edge to stand on the page; the colours carry themselves.
        _border = Note.Color == NoteColors.Default ? Hex.Brush(dark ? "#5F6368" : "#E0E0E0") : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        _toolbar = Hex.Brush(dark ? "#E8EAED" : "#3C4043");
        Changed(nameof(CardBrush), nameof(BorderBrush), nameof(TextBrush), nameof(SecondaryBrush), nameof(ToolbarBrush));
    }

    public SolidColorBrush CardBrush => _card;
    public SolidColorBrush BorderBrush => _border;
    public SolidColorBrush TextBrush => _text;
    public SolidColorBrush SecondaryBrush => _secondary;
    public SolidColorBrush ToolbarBrush => _toolbar;

    public string Title => Note.Title;
    public bool HasTitle => Note.Title.Trim().Length > 0;

    public bool IsList => Note.Kind == NoteKind.List;
    public List<ItemVm> Items { get; }
    public int MoreItems { get; }
    public bool HasMore => MoreItems > 0;
    public string MoreText => $"+ {MoreItems} more";

    /// <summary>The text of a text note, trimmed for the card (the card itself clips to 12 lines).</summary>
    public string Body => Note.Kind == NoteKind.Text ? Note.Body : "";
    public bool HasBody => Body.Trim().Length > 0;

    public bool Pinned => Note.Pinned;
    public string PinGlyph => Note.Pinned ? "" : "";
    public string PinName => Note.Pinned ? "Unpin note" : "Pin note";

    public IReadOnlyList<string> Labels => Note.Labels.Take(3).ToList();
    public bool HasLabels => Note.Labels.Count > 0;

    public bool HasTone => !string.IsNullOrEmpty(Note.Tone);
    public string ToneText => Note.Tone ?? "";
    public SolidColorBrush ToneBrush { get; }
    public bool HasAudio => Note.AudioPath != null;
    public bool HasFooter => HasLabels || HasTone || HasAudio;

    public BitmapImage? Thumb { get; }
    public bool HasThumb => Thumb != null;

    public bool IsTrashed => Note.TrashedUtc != null;
    /// <summary>Notes in the trash can only be restored or deleted for good.</summary>
    public bool CanEdit => Note.TrashedUtc == null;
    public double PinOpacity => Note.Pinned ? 1 : 0;
    public bool IsArchived => Note.Archived;
    public string ArchiveGlyph => Note.Archived ? "" : "";   // unarchive / archive
    public string ArchiveName => Note.Archived ? "Unarchive" : "Archive";

    public bool IsSelected
    {
        get => _selected;
        set { if (_selected == value) return; _selected = value; Changed(nameof(IsSelected), nameof(SelectedOpacity), nameof(SelectionBorder)); }
    }
    public double SelectedOpacity => _selected ? 1 : 0;
    public Thickness SelectionBorder => _selected ? new Thickness(2) : new Thickness(1);

    /// <summary>Screen-reader name: title, or the first words, plus the kind.</summary>
    public string AutomationName
    {
        get
        {
            var lead = HasTitle ? Note.Title : (Items.FirstOrDefault()?.Text ?? Body);
            if (lead.Length > 60) lead = lead[..60];
            return (IsList ? "Checklist: " : "Note: ") + (lead.Length == 0 ? "empty" : lead) + (Note.Pinned ? ", pinned" : "");
        }
    }
}

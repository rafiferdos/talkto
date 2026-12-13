using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Talkto.Core.Orb;
using Talkto.Core.Text;
using Windows.UI;

namespace Talkto.App.Views.Notes;

/// <summary>Draws an annotated transcript: tinted words for emotion and delivery, weight for emphasis, glyphs for pauses and sounds, chips for the tones heard.</summary>
internal static class ToneRender
{
    public static void Fill(Paragraph para, Panel chips, TextBlock accentText, AnnotatedTranscript t, bool dark)
    {
        para.Inlines.Clear(); chips.Children.Clear();
        foreach (var tok in t.Tokens)
        {
            switch (tok.Kind)
            {
                case ToneKind.Pause:
                    para.Inlines.Add(new InlineUIContainer { Child = new FontIcon { Glyph = tok.Text == "long" ? "" : "", FontSize = tok.Text == "long" ? 14 : 11, Opacity = 0.65, Margin = new Thickness(3, 0, 3, 0) } });
                    break;
                case ToneKind.Event:
                    para.Inlines.Add(new InlineUIContainer
                    {
                        Child = new Border
                        {
                            CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 0, 7, 1), Margin = new Thickness(3, 0, 3, 0),
                            BorderThickness = new Thickness(1), BorderBrush = Hex.Brush(dark ? "#9AA0A6" : "#5F6368"),
                            Child = new TextBlock { Text = tok.Text.Replace('_', ' ').ToLowerInvariant(), FontSize = 12, FontStyle = Windows.UI.Text.FontStyle.Italic },
                        },
                    });
                    break;
                default:
                    AddText(para, tok);
                    break;
            }
        }
        foreach (var tone in t.Tokens.Where(x => x.Kind == ToneKind.Text).SelectMany(x => new[] { x.Emotion, x.Delivery }).Where(x => x != null).Distinct())
        {
            var tint = OrbTone.Tint(tone);
            chips.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(11), Padding = new Thickness(8, 2, 10, 3), BorderThickness = new Thickness(1), BorderBrush = Hex.Brush(dark ? "#9AA0A6" : "#5F6368"),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 6,
                    Children =
                    {
                        new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Fill = new SolidColorBrush(Color.FromArgb(0xFF, (byte)(tint.R * 255), (byte)(tint.G * 255), (byte)(tint.B * 255))) },
                        new TextBlock { Text = tone, FontSize = 12 },
                    },
                },
            });
        }
        accentText.Text = t.Accent is { Length: > 0 } a ? "Accent: " + a.Replace('-', ' ') : "";
        accentText.Visibility = accentText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Plain words as runs; words inside an emotion or delivery span get a tinted marker behind them; emphasis is weight.</summary>
    private static void AddText(Paragraph para, ToneToken tok)
    {
        var weight = tok.Emphasis switch { 1 => FontWeights.SemiBold, 2 => FontWeights.Bold, >= 3 => FontWeights.ExtraBold, _ => FontWeights.Normal };
        var tone = tok.Emotion ?? (tok.Delivery == "Calm" ? null : tok.Delivery);   // calm is the neutral voice: tinting every word of it would be noise
        if (tone == null)
        {
            para.Inlines.Add(new Run { Text = tok.Text, FontWeight = weight });
            return;
        }
        var tint = OrbTone.Tint(tone);
        var fill = new SolidColorBrush(Color.FromArgb(0x55, (byte)(tint.R * 255), (byte)(tint.G * 255), (byte)(tint.B * 255)));
        foreach (var word in SplitKeepingSpaces(tok.Text))
        {
            if (word.Trim().Length == 0) { para.Inlines.Add(new Run { Text = word }); continue; }
            para.Inlines.Add(new InlineUIContainer
            {
                Child = new Border { Background = fill, CornerRadius = new CornerRadius(4), Padding = new Thickness(3, 0, 3, 0), Child = new TextBlock { Text = word, FontWeight = weight, FontSize = 14 } },
            });
        }
    }

    private static IEnumerable<string> SplitKeepingSpaces(string s)
    {
        int start = 0;
        for (int i = 1; i <= s.Length; i++)
        {
            if (i == s.Length || char.IsWhiteSpace(s[i]) != char.IsWhiteSpace(s[i - 1])) { yield return s[start..i]; start = i; }
        }
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Talkto.Core.Notes;
using Windows.System;
using Windows.UI;

namespace Talkto.App.Views.Notes;

/// <summary>Flyouts built in code (colour swatches, label picker). Brushes are created here, never cast from resources (Native AOT).</summary>
internal static class NoteMenus
{
    public static string FriendlyColor(string name) => name == "DarkBlue" ? "Dark blue" : name;

    /// <summary>Twelve colour circles in two rows; the picked name goes to <paramref name="picked"/> and the flyout closes.</summary>
    public static void ShowColors(FrameworkElement anchor, bool dark, string? current, Action<string> picked)
    {
        var flyout = new Flyout();
        var grid = new Grid { RowSpacing = 8, ColumnSpacing = 8, Padding = new Thickness(4) };
        for (int c = 0; c < 6; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        int i = 0;
        foreach (var name in NoteColors.Names)
        {
            var swatch = new Border
            {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(17), IsTabStop = true, UseSystemFocusVisuals = true,
                Background = Hex.Brush(NoteColors.Hex(name, dark)), BorderThickness = new Thickness(name == current ? 2 : 1),
                BorderBrush = Hex.Brush(name == current ? (dark ? "#E8EAED" : "#202124") : (dark ? "#5F6368" : "#DADCE0")),
                Tag = name,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(swatch, FriendlyColor(name) + (name == current ? ", selected" : ""));
            ToolTipService.SetToolTip(swatch, FriendlyColor(name));
            if (name == current)
                swatch.Child = new FontIcon { Glyph = "", FontSize = 14, Foreground = Hex.Brush(dark ? "#E8EAED" : "#202124") };
            void Pick() { flyout.Hide(); picked(name); }
            swatch.Tapped += (_, _) => Pick();
            swatch.KeyDown += (_, e) => { if (e.Key is VirtualKey.Enter or VirtualKey.Space) { e.Handled = true; Pick(); } };
            Grid.SetRow(swatch, i / 6); Grid.SetColumn(swatch, i % 6);
            grid.Children.Add(swatch);
            i++;
        }
        flyout.Content = grid;
        flyout.ShowAt(anchor);
    }

    /// <summary>A checklist of every label (ticked if the note has it) plus a box to create one.</summary>
    public static void ShowLabels(FrameworkElement anchor, IReadOnlyList<string> all, IReadOnlyList<string> current, Action<IReadOnlyList<string>> changed)
    {
        var chosen = new List<string>(current);
        var flyout = new Flyout();
        var panel = new StackPanel { Spacing = 4, MinWidth = 220 };
        panel.Children.Add(new TextBlock { Text = "Label note", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });

        void AddRow(string label)
        {
            var box = new CheckBox { Content = label, IsChecked = chosen.Contains(label, StringComparer.OrdinalIgnoreCase) };
            box.Click += (_, _) =>
            {
                if (box.IsChecked == true) { if (!chosen.Contains(label, StringComparer.OrdinalIgnoreCase)) chosen.Add(label); }
                else chosen.RemoveAll(l => string.Equals(l, label, StringComparison.OrdinalIgnoreCase));
                changed(chosen.ToList());
            };
            panel.Children.Insert(panel.Children.Count - 1, box);
        }

        var entry = new TextBox { PlaceholderText = "Create label", MaxLength = 40 };
        void Create()
        {
            var name = entry.Text.Trim();
            if (name.Length == 0) return;
            entry.Text = "";
            if (!chosen.Contains(name, StringComparer.OrdinalIgnoreCase)) chosen.Add(name);
            AddRow(name);
            changed(chosen.ToList());
        }
        entry.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; Create(); } };
        panel.Children.Add(entry);
        foreach (var l in all.Concat(current).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(l => l, StringComparer.CurrentCultureIgnoreCase)) AddRow(l);

        flyout.Content = panel;
        flyout.ShowAt(anchor);
    }
}

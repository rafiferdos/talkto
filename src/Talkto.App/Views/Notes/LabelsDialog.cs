using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Talkto.Core.Notes;
using Windows.System;

namespace Talkto.App.Views.Notes;

/// <summary>Rename or delete labels (Keep's "Edit labels"). Deleting a label never deletes its notes.</summary>
internal static class LabelsDialog
{
    public static async Task ShowAsync(XamlRoot root, NoteStore notes)
    {
        var list = new StackPanel { Spacing = 6, MinWidth = 320 };
        var message = new TextBlock { Foreground = Hex.Brush("#D93025"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

        void Rebuild()
        {
            list.Children.Clear();
            var labels = notes.GetLabels();
            if (labels.Count == 0) list.Children.Add(new TextBlock { Text = "No labels yet. Add one from a note's label button.", TextWrapping = TextWrapping.Wrap, Opacity = 0.7 });
            foreach (var label in labels)
            {
                var current = label;
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var box = new TextBox { Text = label, MaxLength = 40 };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, "Label name");
                void Commit()
                {
                    var name = box.Text.Trim();
                    if (name.Length == 0 || name == current) { box.Text = current; return; }
                    try { notes.RenameLabel(current, name); current = name; message.Visibility = Visibility.Collapsed; }
                    catch (ArgumentException ex) { message.Text = ex.Message; message.Visibility = Visibility.Visible; box.Text = current; }
                }
                box.LostFocus += (_, _) => Commit();
                box.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; Commit(); } };
                var delete = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 } };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(delete, "Delete label " + label);
                delete.Click += (_, _) => { notes.DeleteLabel(current); Rebuild(); };
                Grid.SetColumn(delete, 1);
                row.Children.Add(box); row.Children.Add(delete);
                list.Children.Add(row);
            }
        }
        Rebuild();

        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(list); content.Children.Add(message);
        await new ContentDialog { XamlRoot = root, Title = "Edit labels", Content = new ScrollViewer { Content = content, MaxHeight = 360 }, CloseButtonText = "Done", DefaultButton = ContentDialogButton.Close }.ShowAsync();
    }
}

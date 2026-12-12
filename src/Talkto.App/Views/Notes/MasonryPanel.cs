using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Talkto.Core.Notes;
using Windows.Foundation;

namespace Talkto.App.Views.Notes;

/// <summary>
/// Keep's card grid: columns of cards, each card joining the shortest column. The maths is <see cref="Masonry"/> (tested);
/// this only measures the cards at the column width and puts them where it says.
/// shortcut: no virtualisation (every card is realised), fine to about a thousand notes; page the list if that ever matters.
/// </summary>
internal sealed partial class MasonryPanel : Panel
{
    private double[] _heights = [];
    private (int Columns, double ColumnWidth, double Left) _cols;

    /// <summary>True for list view: one column. Shared by every grid (it is one setting).</summary>
    public static bool SingleColumn { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? 1000 : availableSize.Width;
        _cols = Masonry.Columns(width, SingleColumn ? 1 : 6);
        _heights = new double[Children.Count];
        for (int i = 0; i < Children.Count; i++)
        {
            Children[i].Measure(new Size(_cols.ColumnWidth, double.PositiveInfinity));
            _heights[i] = Children[i].DesiredSize.Height;
        }
        return new Size(width, Masonry.Pack(_heights, _cols.Columns).Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var pack = Masonry.Pack(_heights, _cols.Columns);
        for (int i = 0; i < Children.Count && i < pack.Items.Count; i++)
        {
            var item = pack.Items[i];
            Children[i].Arrange(new Rect(_cols.Left + item.Column * (_cols.ColumnWidth + Masonry.Gap), item.Y, _cols.ColumnWidth, _heights[i]));
        }
        return finalSize;
    }
}

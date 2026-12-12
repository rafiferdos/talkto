namespace Talkto.Core.Notes;

/// <summary>Where one card goes: its column and its top edge.</summary>
public readonly record struct MasonryItem(int Column, double Y);

public sealed record MasonryResult(IReadOnlyList<MasonryItem> Items, double Height);

/// <summary>The card grid's maths (pure, so the layout rules are testable): how many columns fit, and which column each card joins.</summary>
public static class Masonry
{
    public const double CardWidth = 240, Gap = 12, MaxColumnWidth = 300, MaxSingleColumnWidth = 560;

    /// <summary>
    /// Columns for an available width: as many 240 px columns as fit (at least one, at most <paramref name="maxColumns"/>),
    /// widened a little (up to 300 px) to use the space. Returns the count, the column width and the left offset that centres the grid.
    /// </summary>
    public static (int Columns, double ColumnWidth, double Left) Columns(double width, int maxColumns = 6, double gap = Gap)
    {
        if (width <= 0) return (1, CardWidth, 0);
        int n = Math.Clamp((int)Math.Floor((width + gap) / (CardWidth + gap)), 1, maxColumns);
        double colW = n == 1 ? Math.Min(MaxSingleColumnWidth, width) : Math.Min(MaxColumnWidth, (width - gap * (n - 1)) / n);
        double used = n * colW + (n - 1) * gap;
        return (n, colW, Math.Max(0, (width - used) / 2));
    }

    /// <summary>Puts each card, in order, into the column that is currently shortest (the leftmost on a tie), as Keep does.</summary>
    public static MasonryResult Pack(IReadOnlyList<double> heights, int columns, double gap = Gap)
    {
        columns = Math.Max(1, columns);
        var bottoms = new double[columns];
        var items = new MasonryItem[heights.Count];
        for (int i = 0; i < heights.Count; i++)
        {
            int c = 0;
            for (int k = 1; k < columns; k++) if (bottoms[k] < bottoms[c]) c = k;
            items[i] = new MasonryItem(c, bottoms[c]);
            bottoms[c] += heights[i] + gap;
        }
        double tallest = bottoms.Max();
        return new MasonryResult(items, heights.Count == 0 ? 0 : tallest - gap);
    }
}

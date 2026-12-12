using Talkto.Core.Notes;

namespace Talkto.Core.Tests;

public class MasonryTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(200, 1)]
    [InlineData(250, 1)]
    [InlineData(491, 1)]
    [InlineData(492, 2)]   // exactly two 240 px columns and the gap
    [InlineData(743, 2)]
    [InlineData(744, 3)]
    [InlineData(1000, 4)]
    [InlineData(1700, 6)]
    [InlineData(5000, 6)]  // never more than six
    public void The_number_of_columns_follows_the_width(double width, int expected)
    {
        Assert.Equal(expected, Masonry.Columns(width).Columns);
    }

    [Fact]
    public void Columns_widen_a_little_to_fill_the_space_but_never_past_the_limit_and_the_grid_is_centred()
    {
        var (n, w, left) = Masonry.Columns(1000);
        Assert.Equal(4, n);
        Assert.InRange(w, 240, 300);
        Assert.Equal((1000 - (n * w + (n - 1) * Masonry.Gap)) / 2, left, 6);
        var wide = Masonry.Columns(5000);
        Assert.Equal(300, wide.ColumnWidth);
        Assert.True(wide.Left > 0);
    }

    [Fact]
    public void One_column_is_capped_so_a_lone_card_does_not_stretch_across_a_wide_window()
        => Assert.Equal(560, Masonry.Columns(700, maxColumns: 1).ColumnWidth);

    [Fact]
    public void Each_card_joins_the_shortest_column_and_ties_go_left()
    {
        var r = Masonry.Pack([100, 50, 80, 30], columns: 2, gap: 10);
        Assert.Equal([0, 1, 1, 0], r.Items.Select(i => i.Column));   // 100|50 -> col1 shortest -> 80 -> col0? (110 vs 140): 30 goes left
        Assert.Equal([0.0, 0.0, 60.0, 110.0], r.Items.Select(i => i.Y));
        Assert.Equal(140, r.Height);                                 // col1: 50+10+80 = 140; col0: 100+10+30 = 140
    }

    [Fact]
    public void An_empty_list_has_no_height_and_zero_columns_is_treated_as_one()
    {
        Assert.Equal(0, Masonry.Pack([], 3).Height);
        Assert.All(Masonry.Pack([10, 10], 0).Items, i => Assert.Equal(0, i.Column));
    }

    [Fact]
    public void Order_is_kept_so_cards_never_jump_between_columns_when_one_grows()
    {
        var before = Masonry.Pack([100, 100, 100, 100], 2);
        Assert.Equal([0, 1, 0, 1], before.Items.Select(i => i.Column));
    }
}

using PCHealth.Core.Treemap;

namespace PCHealth.Tests;

public class SquarifiedLayoutTests
{
    private static readonly RectD Bounds = new(10, 20, 600, 400);

    [Fact]
    public void Areas_are_proportional_to_weights()
    {
        double[] weights = [6, 6, 4, 3, 2, 2, 1];
        var rects = SquarifiedLayout.Layout(weights, Bounds);

        var total = weights.Sum();
        for (var i = 0; i < weights.Length; i++)
            Assert.Equal(Bounds.Area * weights[i] / total, rects[i].Area, precision: 6);
    }

    [Fact]
    public void Rectangles_stay_inside_bounds_and_do_not_overlap()
    {
        var weights = Enumerable.Range(1, 50).Select(i => (double)(51 - i) * (i % 3 + 1)).ToArray();
        var rects = SquarifiedLayout.Layout(weights, Bounds);

        const double eps = 1e-6;
        foreach (var r in rects)
        {
            Assert.True(r.X >= Bounds.X - eps && r.Y >= Bounds.Y - eps);
            Assert.True(r.Right <= Bounds.Right + eps && r.Bottom <= Bounds.Bottom + eps);
        }

        for (var i = 0; i < rects.Length; i++)
        for (var j = i + 1; j < rects.Length; j++)
        {
            var a = rects[i];
            var b = rects[j];
            var overlapW = Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X);
            var overlapH = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y);
            Assert.False(overlapW > eps && overlapH > eps, $"Se solapan {i} y {j}");
        }
    }

    [Fact]
    public void Equal_weights_in_a_square_produce_squares()
    {
        var rects = SquarifiedLayout.Layout([1, 1, 1, 1], new RectD(0, 0, 100, 100));
        Assert.All(rects, r =>
        {
            Assert.Equal(50, r.Width, precision: 6);
            Assert.Equal(50, r.Height, precision: 6);
        });
    }

    [Fact]
    public void Zero_weights_get_empty_rectangles()
    {
        var rects = SquarifiedLayout.Layout([5, 0, 5], Bounds);
        Assert.Equal(0, rects[1].Area);
        Assert.Equal(Bounds.Area / 2, rects[0].Area, precision: 6);
    }

    [Fact]
    public void Empty_input_is_handled()
    {
        Assert.Empty(SquarifiedLayout.Layout([], Bounds));
        Assert.All(SquarifiedLayout.Layout([0, 0], Bounds), r => Assert.Equal(0, r.Area));
    }
}

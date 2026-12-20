using DetailConverter.Core.Model;
using DetailConverter.Core.Processing;

namespace DetailConverter.Core.Tests;

public class CleanupTests
{
    private static readonly StrokeStyle Thin = new(0.13, Rgb.Black, null);

    private static DetailDrawing With(params Segment[] segs)
    {
        var d = new DetailDrawing();
        d.Segments.AddRange(segs);
        return d;
    }

    [Fact]
    public void Duplicates_are_removed()
    {
        var d = With(new Segment(new(0, 0), new(10, 0), Thin), new Segment(new(10, 0), new(0, 0), Thin));
        var r = SegmentCleanup.Run(d);
        Assert.Single(d.Segments);
        Assert.Equal(1, r.RemovedDuplicates);
    }

    [Fact]
    public void Collinear_touching_pieces_are_joined()
    {
        var d = With(new Segment(new(0, 0), new(5, 0), Thin), new Segment(new(5, 0), new(10, 0), Thin), new Segment(new(9, 0), new(12, 0), Thin));
        SegmentCleanup.Run(d);
        var s = Assert.Single(d.Segments);
        Assert.Equal(12, s.Length, 6);
    }

    [Fact]
    public void Pieces_with_different_widths_are_not_joined()
    {
        var d = With(new Segment(new(0, 0), new(5, 0), Thin), new Segment(new(5, 0), new(10, 0), Thin with { WidthMm = 0.5 }));
        SegmentCleanup.Run(d);
        Assert.Equal(2, d.Segments.Count);
    }

    [Fact]
    public void Exploded_dashes_are_rebuilt_as_one_dashed_line()
    {
        var segs = Enumerable.Range(0, 10).Select(i => new Segment(new(i * 4.0, 2), new(i * 4.0 + 3, 2), Thin)).ToArray();
        var d = With(segs);
        var r = SegmentCleanup.Run(d);
        var s = Assert.Single(d.Segments);
        Assert.Equal(1, r.DashedLinesRebuilt);
        Assert.NotNull(s.Style.Dash);
        Assert.Equal(3, s.Style.Dash!.Lengths[0], 2);
        Assert.Equal(1, s.Style.Dash.Lengths[1], 2);
        Assert.Equal(39, s.Length, 6);
    }

    [Fact]
    public void Irregular_pieces_stay_separate()
    {
        var d = With(
            new Segment(new(0, 0), new(3, 0), Thin),
            new Segment(new(4, 0), new(4.5, 0), Thin),
            new Segment(new(9, 0), new(15, 0), Thin));
        SegmentCleanup.Run(d);
        Assert.Equal(3, d.Segments.Count);
        Assert.All(d.Segments, s => Assert.Null(s.Style.Dash));
    }
}

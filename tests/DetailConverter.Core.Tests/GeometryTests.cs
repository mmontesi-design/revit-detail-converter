using DetailConverter.Core.Geometry;
using DetailConverter.Core.Model;

namespace DetailConverter.Core.Tests;

public class GeometryTests
{
    private static List<List<Pt>> Square(double size) =>
        new() { new() { new(0, 0), new(size, 0), new(size, size), new(0, size) } };

    [Fact]
    public void Segment_crossing_polygon_is_cut_at_the_boundary()
    {
        var pieces = GeometryUtils.ClipSegmentToPolygon(new Pt(-5, 5), new Pt(15, 5), Square(10));
        var (a, b) = Assert.Single(pieces);
        Assert.Equal(0, a.X, 6);
        Assert.Equal(10, b.X, 6);
    }

    [Fact]
    public void Segment_outside_polygon_is_removed()
    {
        Assert.Empty(GeometryUtils.ClipSegmentToPolygon(new Pt(20, 0), new Pt(30, 10), Square(10)));
    }

    [Fact]
    public void Segment_through_a_hole_is_split_in_two()
    {
        var region = Square(10);
        region.Add(new() { new(4, 4), new(6, 4), new(6, 6), new(4, 6) });
        var pieces = GeometryUtils.ClipSegmentToPolygon(new Pt(0, 5), new Pt(10, 5), region);
        Assert.Equal(2, pieces.Count);
        Assert.Equal(4, pieces[0].B.X, 6);
        Assert.Equal(6, pieces[1].A.X, 6);
    }

    [Fact]
    public void Liang_Barsky_clips_to_rectangle()
    {
        var a = new Pt(-10, 5);
        var b = new Pt(20, 5);
        Assert.True(GeometryUtils.ClipSegmentToRect(ref a, ref b, new RectMm(0, 0, 10, 10)));
        Assert.Equal(0, a.X, 6);
        Assert.Equal(10, b.X, 6);
    }

    [Fact]
    public void Matrix_scale_factor_gives_line_width_scale()
    {
        var m = new Matrix(72 / 25.4, 0, 0, 72 / 25.4, 10, 20);
        Assert.Equal(72 / 25.4, m.ScaleFactor, 6);
    }
}

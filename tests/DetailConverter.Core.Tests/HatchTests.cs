using DetailConverter.Core.Geometry;
using DetailConverter.Core.Model;
using DetailConverter.Core.Processing;

namespace DetailConverter.Core.Tests;

public class HatchTests
{
    private static readonly StrokeStyle Contour = new(0.25, Rgb.Black, null);
    private static readonly StrokeStyle Hatch = new(0.10, Rgb.Black, null);

    /// <summary>Lines at the given angle, trimmed to an axis-aligned rectangle, all in one stroke path.</summary>
    private static IEnumerable<Segment> HatchLines(RectMm r, double angleDeg, double spacing, int pathId)
    {
        var a = angleDeg * Math.PI / 180;
        var u = new Pt(Math.Cos(a), Math.Sin(a));
        var n = new Pt(-Math.Sin(a), Math.Cos(a));
        var corners = new[] { new Pt(r.MinX, r.MinY), new Pt(r.MaxX, r.MinY), new Pt(r.MaxX, r.MaxY), new Pt(r.MinX, r.MaxY) };
        var oMin = corners.Min(c => c.Dot(n));
        var oMax = corners.Max(c => c.Dot(n));
        var diag = Math.Sqrt(r.Width * r.Width + r.Height * r.Height);
        for (var o = Math.Ceiling(oMin / spacing) * spacing; o <= oMax; o += spacing)
        {
            var mid = n * o;
            var p = mid - u * (diag * 2);
            var q = mid + u * (diag * 2);
            if (GeometryUtils.ClipSegmentToRect(ref p, ref q, r) && p.DistanceTo(q) > 0.05)
                yield return new Segment(p, q, Hatch) { PathId = pathId };
        }
    }

    private static IEnumerable<Segment> Rectangle(RectMm r, int pathId) => new[]
    {
        new Segment(new(r.MinX, r.MinY), new(r.MaxX, r.MinY), Contour) { PathId = pathId },
        new Segment(new(r.MaxX, r.MinY), new(r.MaxX, r.MaxY), Contour) { PathId = pathId },
        new Segment(new(r.MaxX, r.MaxY), new(r.MinX, r.MaxY), Contour) { PathId = pathId },
        new Segment(new(r.MinX, r.MaxY), new(r.MinX, r.MinY), Contour) { PathId = pathId },
    };

    [Fact]
    public void Single_family_hatch_is_recognised_and_bounded_by_its_contour()
    {
        var area = new RectMm(10, 10, 40, 30);
        var d = new DetailDrawing { Extent = new RectMm(0, 0, 100, 100) };
        d.Segments.AddRange(Rectangle(area, 1));
        d.Segments.AddRange(HatchLines(area, 45, 3, 2));

        var report = HatchDetector.Run(d);

        var h = Assert.Single(d.Hatches);
        Assert.Equal(1, report.Hatches);
        Assert.Equal("45/3.00", h.Signature);
        Assert.Equal(4, d.Segments.Count); // only the contour is left
        var b = h.Bounds;
        Assert.Equal(10, b.MinX, 1);
        Assert.Equal(40, b.MaxX, 1);
        Assert.Equal(10, b.MinY, 1);
        Assert.Equal(30, b.MaxY, 1);
        Assert.False(h.IsInsulationBand);
    }

    [Fact]
    public void Cross_hatched_long_band_is_insulation()
    {
        var band = new RectMm(10, 10, 18, 110); // 8 mm wide, 100 mm long
        var d = new DetailDrawing { Extent = new RectMm(0, 0, 200, 200) };
        d.Segments.AddRange(Rectangle(band, 1));
        var lines = HatchLines(band, 45, 3, 2).Concat(HatchLines(band, 135, 3, 2)).ToList();
        d.Segments.AddRange(lines);

        HatchDetector.Run(d);

        var h = Assert.Single(d.Hatches);
        Assert.Equal("45/3.00+135/3.00", h.Signature);
        Assert.True(h.IsInsulationBand);
        Assert.Equal(8, h.BandWidthMm, 1);
        Assert.Equal(100, h.BandStart.DistanceTo(h.BandEnd), 1);
        Assert.Equal(14, h.BandStart.X, 1);
    }

    [Fact]
    public void Ordinary_lines_are_not_hatches()
    {
        var d = new DetailDrawing { Extent = new RectMm(0, 0, 100, 100) };
        d.Segments.Add(new Segment(new(0, 0), new(50, 0), Hatch) { PathId = 1 });
        d.Segments.Add(new Segment(new(0, 7), new(20, 7), Hatch) { PathId = 1 });
        d.Segments.Add(new Segment(new(5, 30), new(5, 60), Hatch) { PathId = 1 });
        HatchDetector.Run(d);
        Assert.Empty(d.Hatches);
        Assert.Equal(3, d.Segments.Count);
    }

    [Fact]
    public void Band_with_lines_across_it_is_insulation()
    {
        var band = new RectMm(10, 10, 15, 80); // 5 mm wide, 70 mm long, horizontal lines every 1 mm
        var d = new DetailDrawing { Extent = new RectMm(0, 0, 200, 200) };
        d.Segments.AddRange(Rectangle(band, 1));
        d.Segments.AddRange(HatchLines(band, 0, 1, 2));

        HatchDetector.Run(d);

        var h = Assert.Single(d.Hatches);
        Assert.True(h.IsInsulationBand);
        Assert.Equal(5, h.BandWidthMm, 1);
    }

    [Fact]
    public void Square_with_lines_is_not_insulation()
    {
        var area = new RectMm(10, 10, 30, 30);
        var d = new DetailDrawing { Extent = new RectMm(0, 0, 200, 200) };
        d.Segments.AddRange(Rectangle(area, 1));
        d.Segments.AddRange(HatchLines(area, 0, 1, 2));
        HatchDetector.Run(d);
        Assert.False(Assert.Single(d.Hatches).IsInsulationBand);
    }
}

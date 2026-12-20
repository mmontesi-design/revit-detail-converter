using DetailConverter.Core.Raster;
using Xunit;

public class RasterTests
{
    private static (int W, int H, byte[] R) Canvas(int w, int h)
    {
        var px = new byte[w * h];
        Array.Fill(px, (byte)255);
        return (w, h, px);
    }

    [Fact]
    public void Lines_and_solid_are_vectorised_with_scale()
    {
        var (w, h, px) = Canvas(400, 300);
        // 1 px horizontal line at y=50 from x=20..380, 3 px vertical line at x=200, solid 40x40 block.
        for (var x = 20; x <= 380; x++) px[50 * w + x] = 0;
        for (var y = 80; y <= 280; y++) for (var x = 199; x <= 201; x++) px[y * w + x] = 0;
        for (var y = 100; y < 140; y++) for (var x = 40; x < 80; x++) px[y * w + x] = 0;

        var (d, r) = RasterVectorReader.Read(w, h, px, px, px, new RasterReadOptions { MmPerPixel = 0.5, ReadText = false });

        Assert.Equal(1, r.SolidRegions);
        var horizontal = d.Segments.Where(s => Math.Abs(s.A.Y - s.B.Y) < 1e-6).OrderByDescending(s => s.Length).First();
        Assert.InRange(horizontal.Length, 175, 185);                // 360 px * 0.5 mm
        Assert.InRange(horizontal.A.Y, (300 - 50.5) * 0.5 - 0.5, (300 - 50.5) * 0.5 + 0.5);
        var vertical = d.Segments.Where(s => Math.Abs(s.A.X - s.B.X) < 1e-6).OrderByDescending(s => s.Length).First();
        Assert.InRange(vertical.Length, 95, 105);
        Assert.True(vertical.Style.WidthMm > horizontal.Style.WidthMm);
    }

    [Fact]
    public void Distance_transform_measures_line_half_width()
    {
        var m = new Bitmap8(20, 20);
        for (var y = 0; y < 20; y++) for (var x = 8; x <= 12; x++) m[x, y] = 1;
        var dt = RasterOps.DistanceTransform(m);
        Assert.Equal(3f, dt[10 * 20 + 10]);
        Assert.Equal(1f, dt[10 * 20 + 8]);
    }
}

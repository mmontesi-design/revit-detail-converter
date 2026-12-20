using DetailConverter.Core.Model;
using DetailConverter.Core.Pdf;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

namespace DetailConverter.Core.Tests;

public class PdfReaderTests
{
    private const double MmToPt = 72 / 25.4;

    private static string BuildPdf()
    {
        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(297 * MmToPt, 210 * MmToPt);
        page.DrawLine(new PdfPoint(10 * MmToPt, 10 * MmToPt), new PdfPoint(110 * MmToPt, 10 * MmToPt), 0.5 * MmToPt);
        page.DrawLine(new PdfPoint(10 * MmToPt, 50 * MmToPt), new PdfPoint(10 * MmToPt, 150 * MmToPt), 0.13 * MmToPt);
        page.DrawRectangle(new PdfPoint(200 * MmToPt, 100 * MmToPt), 20 * MmToPt, 10 * MmToPt, 0.25 * MmToPt, fill: true);
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        page.AddText("Beton C30/37", 10, new PdfPoint(150 * MmToPt, 20 * MmToPt), font);
        var path = Path.Combine(Path.GetTempPath(), $"dc-test-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    [Fact]
    public void Reads_lines_with_widths_in_mm()
    {
        var path = BuildPdf();
        try
        {
            var (d, report) = PdfVectorReader.Read(path, new PdfReadOptions());
            Assert.Equal(297, report.PageWidthMm, 1);
            var bottom = d.Segments.Single(s => Math.Abs(s.A.Y - 10) < 0.01 && Math.Abs(s.B.Y - 10) < 0.01 && s.Length > 99);
            Assert.Equal(0.5, bottom.Style.WidthMm, 2);
            Assert.Equal(100, bottom.Length, 2);
            Assert.Contains(d.Segments, s => Math.Abs(s.Style.WidthMm - 0.13) < 0.005 && Math.Abs(s.Length - 100) < 0.01);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Reads_text_lines()
    {
        var path = BuildPdf();
        try
        {
            var (d, _) = PdfVectorReader.Read(path, new PdfReadOptions());
            var t = Assert.Single(d.Texts);
            Assert.Equal("Beton C30/37", t.Text);
            Assert.Equal(150, t.Origin.X, 1);
            Assert.Equal(10 * 25.4 / 72, t.FontSizeMm, 2);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Crop_keeps_only_the_area()
    {
        var path = BuildPdf();
        try
        {
            var (d, _) = PdfVectorReader.Read(path, new PdfReadOptions { CropMm = new RectMm(0, 0, 60, 60) });
            Assert.Empty(d.Texts);
            Assert.All(d.Segments, s => Assert.True(s.A.X <= 60.001 && s.B.X <= 60.001 && s.A.Y <= 60.001 && s.B.Y <= 60.001));
            Assert.Contains(d.Segments, s => Math.Abs(s.Length - 50) < 0.01); // bottom line cut at x = 60
        }
        finally { File.Delete(path); }
    }
}

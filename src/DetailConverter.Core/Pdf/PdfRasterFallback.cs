using DetailConverter.Core.Model;
using DetailConverter.Core.Raster;
using UglyToad.PdfPig;

namespace DetailConverter.Core.Pdf;

/// <summary>
/// Scanned PDFs contain one big picture instead of vectors. This reads the largest image of a page and
/// vectorises it with <see cref="RasterVectorReader"/>, placing the result where the image sits on the page.
/// </summary>
public static class PdfRasterFallback
{
    private const double PtToMm = 25.4 / 72.0;

    /// <summary>True when the page holds at least one image covering a good part of it.</summary>
    public static bool HasLargeImage(string path, int pageNumber)
    {
        using var doc = PdfDocument.Open(path);
        var page = doc.GetPage(Math.Clamp(pageNumber, 1, doc.NumberOfPages));
        var pageArea = page.CropBox.Bounds.Width * page.CropBox.Bounds.Height;
        return page.GetImages().Any(i => i.BoundingBox.Width * i.BoundingBox.Height > 0.1 * pageArea);
    }

    /// <param name="options">Raster options. <see cref="RasterReadOptions.CropMm"/> is in page mm, like for vector PDFs;
    /// the scale (mm per pixel) comes from the size of the image on the page.</param>
    public static (DetailDrawing Drawing, RasterReadReport Report)? Read(string path, int pageNumber, RasterReadOptions options)
    {
        using var doc = PdfDocument.Open(path);
        var page = doc.GetPage(Math.Clamp(pageNumber, 1, doc.NumberOfPages));
        var box = page.CropBox.Bounds;
        var img = page.GetImages().OrderByDescending(i => i.BoundingBox.Width * i.BoundingBox.Height).FirstOrDefault();
        if (img == null || img.WidthInSamples <= 0) return null;

        byte[]? bytes = null;
        if (img.TryGetPng(out var png)) bytes = png;
        else
        {
            var raw = img.RawBytes.ToArray();
            if (raw.Length > 2 && raw[0] == 0xFF && raw[1] == 0xD8) bytes = raw; // JPEG (DCTDecode)
        }
        if (bytes == null) return null;

        // Image position on the page (mm from the lower-left of the crop box).
        var left = (img.BoundingBox.Left - box.Left) * PtToMm;
        var bottom = (img.BoundingBox.Bottom - box.Bottom) * PtToMm;
        var o = new RasterReadOptions
        {
            MmPerPixel = img.BoundingBox.Width * PtToMm / img.WidthInSamples,
            ReadFills = options.ReadFills,
            ReadText = options.ReadText,
            InkThreshold = options.InkThreshold,
            MinFillAreaMm2 = options.MinFillAreaMm2,
            TextRecognizer = options.TextRecognizer,
            CropMm = options.CropMm is { } c ? new RectMm(c.MinX - left, c.MinY - bottom, c.MaxX - left, c.MaxY - bottom) : null,
        };
        var (drawing, report) = RasterVectorReader.Read(bytes, o);
        drawing.Translate(new Pt(left, bottom));
        drawing.SourceName = Path.GetFileName(path);
        drawing.PageNumber = page.Number;
        return (drawing, report);
    }
}

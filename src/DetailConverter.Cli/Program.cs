using System.Globalization;
using DetailConverter.Core.Model;
using DetailConverter.Core.Pdf;
using DetailConverter.Core.Processing;
using DetailConverter.Core.Raster;

// Developer tool: reads a PDF page like the Revit add-in does and writes a report and an SVG preview.
// Usage: detailconv <file.pdf> [--page N] [--crop x,y,w,h (mm from lower-left)] [--svg out.svg] [--by-class]

if (args.Length == 0)
{
    Console.WriteLine("Usage: detailconv <file.pdf> [--page N] [--crop x,y,w,h] [--svg out.svg] [--by-class] [--no-cleanup]");
    return 1;
}

var options = new PdfReadOptions();
string? svgPath = null;
var byClass = false;
var cleanup = true;
for (var i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--page": options.PageNumber = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--crop":
            var v = args[++i].Split(',').Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            options.CropMm = new RectMm(v[0], v[1], v[0] + v[2], v[1] + v[3]);
            break;
        case "--svg": svgPath = args[++i]; break;
        case "--by-class": byClass = true; break;
        case "--no-cleanup": cleanup = false; break;
    }
}

var sw = System.Diagnostics.Stopwatch.StartNew();
DetailDrawing drawing;
var isImage = new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tga" }.Contains(Path.GetExtension(args[0]).ToLowerInvariant());
HatchOptions hatchOptions = new();
if (isImage)
{
    var ro = new RasterReadOptions { CropMm = options.CropMm };
    for (var i = 1; i < args.Length; i++)
    {
        if (args[i] == "--paper-width") ro.PaperWidthMm = double.Parse(args[++i], CultureInfo.InvariantCulture);
        if (args[i] == "--ink") ro.InkThreshold = int.Parse(args[++i], CultureInfo.InvariantCulture);
    }
    if (args.Contains("--ocr")) ro.TextRecognizer = new TesseractCli();
    RasterReadReport rr;
    (drawing, rr) = RasterVectorReader.Read(args[0], ro);
    Console.WriteLine($"Image {rr.WidthPx} x {rr.HeightPx} px = {rr.PaperWidthMm:0} x {rr.PaperHeightMm:0} mm ({rr.MmPerPixel:0.###} mm/px, x{rr.Upscale}), read in {sw.ElapsedMilliseconds} ms");
    Console.WriteLine($"  dots {rr.Dots}, text lines {rr.TextLines} (recognised {rr.TextRecognized}), solids {rr.SolidRegions}, grey areas {rr.GreyRegions}, chains {rr.SkeletonChains}, hatch candidate groups {rr.HatchCandidateGroups}");
    foreach (var w in rr.Warnings.Distinct()) Console.WriteLine("  ! " + w);
    hatchOptions = RasterVectorReader.HatchOptionsForRaster();
}
else
{
    PdfReadReport report;
    (drawing, report) = PdfVectorReader.Read(args[0], options);
    Console.WriteLine($"Page {drawing.PageNumber}/{report.PageCount}: {report.PageWidthMm:0} x {report.PageHeightMm:0} mm, read in {sw.ElapsedMilliseconds} ms");
    Console.WriteLine($"  stroke ops {report.StrokeOperations}, fill ops {report.FillOperations}, clip ops {report.ClipOperations}, letters {report.Letters}, ignored XObjects {report.IgnoredXObjects}");
}
Console.WriteLine($"  raw: {drawing.Segments.Count} segments, {drawing.Fills.Count} fills, {drawing.Texts.Count} text lines");

var hatches = !args.Contains("--no-hatches");
if (hatches)
{
    sw.Restart();
    var h = HatchDetector.Run(drawing, hatchOptions);
    Console.WriteLine($"  hatches ({sw.ElapsedMilliseconds} ms): {h.Hatches} areas from {h.Groups} stroke groups, {h.InsulationBands} insulation bands, {h.SegmentsReplaced} segments replaced");
    foreach (var kv in h.Signatures.OrderByDescending(k => k.Value).Take(15)) Console.WriteLine($"     {kv.Key,-40} x{kv.Value}");
}

if (cleanup)
{
    sw.Restart();
    var c = SegmentCleanup.Run(drawing);
    Console.WriteLine($"  cleanup ({sw.ElapsedMilliseconds} ms): short -{c.RemovedShort}, duplicates -{c.RemovedDuplicates}, merged {c.MergedCollinear}, dashed rebuilt {c.DashedLinesRebuilt} -> {c.Output} segments");
}

Console.WriteLine("Line classes (width mm | colour | dash | count | length mm):");
foreach (var l in StyleSummary.Lines(drawing).Take(25))
    Console.WriteLine($"  {l.WidthMm,5:0.00} | {l.Color.Hex} | {l.Dash?.Key ?? "solid",-12} | {l.Count,6} | {l.TotalLengthMm,9:0}");
Console.WriteLine("Fill colours: " + string.Join(", ", StyleSummary.Fills(drawing).Take(10).Select(f => $"{f.Color.Hex} x{f.Count}")));
Console.WriteLine("Text heights (cap mm): " + string.Join(", ", StyleSummary.Texts(drawing).Take(10).Select(t => $"{t.HeightMm:0.0} x{t.Count}")));
foreach (var t in drawing.Texts.Take(8)) Console.WriteLine($"  text '{t.Text}' h={t.HeightMm} rot={t.RotationDeg} at {t.Origin}");

if (svgPath != null)
{
    File.WriteAllText(svgPath, SvgExporter.Export(drawing, byClass));
    Console.WriteLine("SVG written to " + svgPath);
}
return 0;

/// <summary>OCR through the tesseract command line (developer machines only).</summary>
sealed class TesseractCli : ITextRecognizer
{
    public string? Recognize(Bitmap8 img) => Run(img, "--psm 7", tsv: false);

    public IReadOnlyList<OcrWord> FindWords(Bitmap8 img)
    {
        var tsv = Run(img, "--psm 11 tsv", tsv: true) ?? "";
        var words = new List<OcrWord>();
        foreach (var line in tsv.Split('\n').Skip(1))
        {
            var c = line.Split('\t');
            if (c.Length < 12 || c[0] != "5" || string.IsNullOrWhiteSpace(c[11])) continue;
            var inv = CultureInfo.InvariantCulture;
            words.Add(new OcrWord(c[11], int.Parse(c[6]), int.Parse(c[7]), int.Parse(c[8]), int.Parse(c[9]),
                double.Parse(c[10], inv), $"{c[2]}/{c[3]}/{c[4]}"));
        }
        return words;
    }

    private static string? Run(Bitmap8 img, string args, bool tsv)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "dc-ocr-" + Guid.NewGuid().ToString("N") + ".pgm");
        using (var f = File.Create(tmp))
        {
            f.Write(System.Text.Encoding.ASCII.GetBytes($"P5\n{img.Width} {img.Height}\n255\n"));
            f.Write(img.Data);
        }
        var psi = new System.Diagnostics.ProcessStartInfo("tesseract", $"{tmp} - -l eng+deu {args}")
        { RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = System.Diagnostics.Process.Start(psi)!;
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        File.Delete(tmp);
        return tsv ? text : text.Trim();
    }
}

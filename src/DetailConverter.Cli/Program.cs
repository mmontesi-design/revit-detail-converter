using System.Globalization;
using DetailConverter.Core.Model;
using DetailConverter.Core.Pdf;
using DetailConverter.Core.Processing;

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
var (drawing, report) = PdfVectorReader.Read(args[0], options);
Console.WriteLine($"Page {drawing.PageNumber}/{report.PageCount}: {report.PageWidthMm:0} x {report.PageHeightMm:0} mm, read in {sw.ElapsedMilliseconds} ms");
Console.WriteLine($"  stroke ops {report.StrokeOperations}, fill ops {report.FillOperations}, clip ops {report.ClipOperations}, letters {report.Letters}, ignored XObjects {report.IgnoredXObjects}");
Console.WriteLine($"  raw: {drawing.Segments.Count} segments, {drawing.Fills.Count} fills, {drawing.Texts.Count} text lines");

var hatches = !args.Contains("--no-hatches");
if (hatches)
{
    sw.Restart();
    var h = HatchDetector.Run(drawing);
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

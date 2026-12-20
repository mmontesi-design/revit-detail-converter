using System.Diagnostics;
using System.Text;
using DialogResult = System.Windows.Forms.DialogResult;
using View = Autodesk.Revit.DB.View;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using DetailConverter.Core.Mapping;
using DetailConverter.Core.Model;
using DetailConverter.Core.Pdf;
using DetailConverter.Core.Processing;
using DetailConverter.Core.Raster;
using DetailConverter.Revit.Services;
using DetailConverter.Revit.UI;

namespace DetailConverter.Revit.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class ImportPdfCommand : IExternalCommand
{
    private const int LargeImportThreshold = 20000;

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var uiDoc = commandData.Application.ActiveUIDocument;
        if (uiDoc == null) { message = "Open a project first."; return Result.Failed; }
        var doc = uiDoc.Document;
        if (doc.IsFamilyDocument) { message = "Open a project, not a family."; return Result.Failed; }

        var activeView = doc.ActiveView;
        var activeViewAllowed = CanHostDetails(activeView);

        var settings = ImportSettings.Load(AppPaths.LastImportFile);
        using (var dialog = new ImportDialog(settings, activeViewAllowed))
        {
            if (dialog.ShowDialog() != DialogResult.OK) return Result.Cancelled;
        }
        settings.Save(AppPaths.LastImportFile);

        // 1. Read and clean the PDF or image.
        var sw = Stopwatch.StartNew();
        DetailDrawing drawing;
        string sourceInfo;
        CleanupReport cleanupReport;
        HatchReport? hatchReport = null;
        var notes = new List<string>();
        var crop = settings.UseCrop
            ? new RectMm(settings.CropX, settings.CropY, settings.CropX + settings.CropWidth, settings.CropY + settings.CropHeight)
            : (RectMm?)null;
        TesseractRecognizer? ocr = null;
        try
        {
            var isRaster = settings.IsImage;
            HatchOptions hatchOptions = new() { DetectInsulation = settings.InsulationFromBands };
            if (!isRaster)
            {
                var readOptions = new PdfReadOptions
                {
                    PageNumber = settings.Page,
                    ReadFills = settings.ImportFills,
                    ReadText = settings.ImportTexts,
                    CropMm = crop,
                };
                PdfReadReport readReport;
                (drawing, readReport) = PdfVectorReader.Read(settings.PdfPath, readOptions);
                sourceInfo = $"Source: {drawing.SourceName}, page {drawing.PageNumber} of {readReport.PageCount} ({readReport.PageWidthMm:0} × {readReport.PageHeightMm:0} mm), vector PDF";
                if (readReport.IgnoredXObjects > 0) notes.Add($"Embedded objects not read yet: {readReport.IgnoredXObjects}");

                // A scan: no vectors, one big picture.
                if (drawing.Segments.Count < 20 && drawing.Fills.Count < 5 && PdfRasterFallback.HasLargeImage(settings.PdfPath, settings.Page))
                {
                    ocr = CreateOcr(settings, notes);
                    var scan = PdfRasterFallback.Read(settings.PdfPath, settings.Page, RasterOptions(settings, crop, ocr));
                    if (scan is { } sc)
                    {
                        drawing = sc.Drawing;
                        sourceInfo = $"Source: {drawing.SourceName}, page {drawing.PageNumber}, scanned PDF ({RasterInfo(sc.Report)})";
                        notes.AddRange(sc.Report.Warnings.Distinct());
                        hatchOptions = RasterVectorReader.HatchOptionsForRaster();
                        hatchOptions.DetectInsulation = settings.InsulationFromBands;
                        isRaster = true;
                    }
                }
            }
            else
            {
                ocr = CreateOcr(settings, notes);
                var options = RasterOptions(settings, crop, ocr);
                options.PaperWidthMm = settings.PaperWidthMm;
                var (d, rr) = RasterVectorReader.Read(settings.PdfPath, options);
                drawing = d;
                sourceInfo = $"Source: {drawing.SourceName}, image ({RasterInfo(rr)})";
                notes.AddRange(rr.Warnings.Distinct());
                hatchOptions = RasterVectorReader.HatchOptionsForRaster();
                hatchOptions.DetectInsulation = settings.InsulationFromBands;
            }

            if (settings.RecognizeHatches)
                hatchReport = HatchDetector.Run(drawing, hatchOptions);
            cleanupReport = SegmentCleanup.Run(drawing, new CleanupOptions { DetectExplodedDashes = settings.RebuildDashes });
        }
        catch (Exception ex)
        {
            message = "Could not read the file: " + ex.Message;
            return Result.Failed;
        }
        finally
        {
            ocr?.Dispose();
        }
        var readMs = sw.ElapsedMilliseconds;

        if (drawing.Segments.Count == 0 && drawing.Fills.Count == 0 && drawing.Texts.Count == 0 && drawing.Hatches.Count == 0)
        {
            TaskDialog.Show("Import Detail",
                "Nothing to import was found in this page or area.");
            return Result.Cancelled;
        }

        var total = drawing.Segments.Count + drawing.Fills.Count + drawing.Texts.Count + drawing.Hatches.Count;
        if (total > LargeImportThreshold)
        {
            var td = new TaskDialog("Import Detail")
            {
                MainInstruction = $"This will create about {total:N0} elements.",
                MainContent = "That is a lot for one detail view. Consider limiting the import to the area of a single detail.\n\nContinue anyway?",
                CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                DefaultButton = TaskDialogResult.No,
            };
            if (td.Show() != TaskDialogResult.Yes) return Result.Cancelled;
        }

        // 2. Write to Revit.
        var profile = MappingProfile.Load(AppPaths.MappingFile);
        if (!settings.InsulationFromBands) profile.InsulationFromCrossHatchBands = false;
        WriteReport writeReport;
        View target;
        sw.Restart();
        using (var group = new TransactionGroup(doc, "Import Detail"))
        {
            group.Start();
            using (var tx = new Transaction(doc, "Import Detail"))
            {
                var failureOptions = tx.GetFailureHandlingOptions();
                failureOptions.SetFailuresPreprocessor(new WarningSwallower());
                tx.SetFailureHandlingOptions(failureOptions);
                tx.Start();

                target = settings.NewDraftingView || !activeViewAllowed
                    ? CreateDraftingView(doc, drawing, settings.Scale)
                    : activeView;

                var writer = new DetailWriter(doc, target, profile, new WriteOptions
                {
                    Scale = settings.Scale,
                    Lines = settings.ImportLines,
                    Fills = settings.ImportFills,
                    Texts = settings.ImportTexts,
                    Hatches = settings.RecognizeHatches,
                });
                writeReport = writer.Write(drawing);

                if (tx.Commit() != TransactionStatus.Committed)
                {
                    group.RollBack();
                    message = "Revit could not commit the import.";
                    return Result.Failed;
                }
            }
            group.Assimilate();
        }
        var writeMs = sw.ElapsedMilliseconds;

        // New classes found in this PDF are appended to mapping.json, ready to be renamed to office styles.
        try { profile.Save(AppPaths.MappingFile); } catch { /* not fatal */ }

        if (target.Id != activeView.Id) uiDoc.ActiveView = target;

        var summary = BuildSummary(sourceInfo, notes, cleanupReport, hatchReport, writeReport, readMs, writeMs);
        try { File.WriteAllText(AppPaths.LogFile, summary); } catch { /* not fatal */ }

        new TaskDialog("Import Detail")
        {
            MainInstruction = $"Imported {writeReport.Lines:N0} lines, {writeReport.Hatches:N0} hatches, {writeReport.Insulations:N0} insulations, {writeReport.Fills:N0} solid fills, {writeReport.Texts:N0} texts.",
            MainContent = summary,
        }.Show();
        return Result.Succeeded;
    }

    private static bool CanHostDetails(View view) =>
        !view.IsTemplate && view.ViewType is ViewType.DraftingView or ViewType.Detail or ViewType.Section
            or ViewType.FloorPlan or ViewType.CeilingPlan or ViewType.Elevation or ViewType.Legend;

    private static View CreateDraftingView(Document doc, DetailDrawing drawing, int scale)
    {
        var type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
            .First(t => t.ViewFamily == ViewFamily.Drafting);
        var view = ViewDrafting.Create(doc, type.Id);
        view.Scale = scale;

        var isPdf = Path.GetExtension(drawing.SourceName).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
        var baseName = $"Detail {Path.GetFileNameWithoutExtension(drawing.SourceName)}" + (isPdf ? $" p{drawing.PageNumber}" : "");
        var existing = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Select(v => v.Name).ToHashSet();
        var name = baseName;
        for (var i = 2; existing.Contains(name); i++) name = $"{baseName} ({i})";
        view.Name = name;
        return view;
    }

    private static RasterReadOptions RasterOptions(ImportSettings settings, RectMm? crop, ITextRecognizer? ocr) => new()
    {
        CropMm = crop,
        ReadFills = settings.ImportFills,
        ReadText = settings.ImportTexts,
        TextRecognizer = settings.ImportTexts ? ocr : null,
    };

    private static TesseractRecognizer? CreateOcr(ImportSettings settings, List<string> notes)
    {
        if (!settings.ImportTexts || !settings.UseOcr) return null;
        var engine = TesseractRecognizer.TryCreate(out var problem);
        if (engine == null) notes.Add("OCR not available, texts are placed as \"?\": " + problem);
        return engine;
    }

    private static string RasterInfo(RasterReadReport r) =>
        $"{r.WidthPx} × {r.HeightPx} px = {r.PaperWidthMm:0} × {r.PaperHeightMm:0} mm, {25.4 / r.MmPerPixel:0} dpi; " +
        $"texts {r.TextLines + Math.Max(0, r.TextRecognized - r.TextLines)} (read {r.TextRecognized}), solid areas {r.SolidRegions}, grey areas {r.GreyRegions}";

    private static string BuildSummary(string sourceInfo, List<string> notes, CleanupReport c, HatchReport? h, WriteReport w, long readMs, long writeMs)
    {
        var sb = new StringBuilder();
        sb.AppendLine(sourceInfo);
        sb.AppendLine($"Read {readMs} ms, write {writeMs} ms");
        sb.AppendLine($"Cleanup: {c.Input:N0} raw segments → {c.Output:N0} (duplicates −{c.RemovedDuplicates}, tiny −{c.RemovedShort}, joined {c.MergedCollinear}, dashed lines rebuilt {c.DashedLinesRebuilt})");
        if (h != null)
            sb.AppendLine($"Hatches: {h.Hatches} recognised ({h.InsulationBands} insulation bands), replacing {h.SegmentsReplaced:N0} lines");
        if (w.HatchesFailed > 0) sb.AppendLine($"Hatches that Revit refused (kept as lines): {w.HatchesFailed}");
        if (w.LinesSkippedShort > 0) sb.AppendLine($"Lines too short for Revit: {w.LinesSkippedShort}");
        if (w.LinesIgnoredColor > 0) sb.AppendLine($"Lines skipped by colour: {w.LinesIgnoredColor}");
        if (w.FillsSkippedWhite > 0) sb.AppendLine($"White fills skipped: {w.FillsSkippedWhite}");
        if (w.FillsFailed > 0) sb.AppendLine($"Fills that Revit refused (invalid boundary): {w.FillsFailed}");
        if (w.TextsFailed > 0) sb.AppendLine($"Texts that failed: {w.TextsFailed}");
        foreach (var n in notes) sb.AppendLine(n);
        if (w.CreatedStyles.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Created:");
            foreach (var s in w.CreatedStyles) sb.AppendLine("  " + s);
        }
        foreach (var m in w.Messages.Distinct()) sb.AppendLine(m);
        sb.AppendLine();
        sb.AppendLine("To use office styles, edit mapping.json (button \"Mapping Folder\") and import again.");
        return sb.ToString();
    }
}

/// <summary>Deletes warnings (e.g. overlapping lines) so a large import is not interrupted.</summary>
internal sealed class WarningSwallower : IFailuresPreprocessor
{
    public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
    {
        foreach (var f in accessor.GetFailureMessages())
        {
            if (f.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(f);
        }
        return FailureProcessingResult.Continue;
    }
}

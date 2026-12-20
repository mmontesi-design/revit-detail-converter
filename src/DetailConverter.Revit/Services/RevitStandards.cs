using Autodesk.Revit.DB;

namespace DetailConverter.Revit.Services;

/// <summary>Reads the drafting standards available in a Revit document.</summary>
public sealed class RevitStandards
{
    private const double FeetToMm = 304.8;

    public required List<LineStyleInfo> LineStyles { get; init; }
    public required List<NamedInfo> LinePatterns { get; init; }
    public required List<FillPatternInfo> FillPatterns { get; init; }
    public required List<FilledRegionTypeInfo> FilledRegionTypes { get; init; }
    public required List<TextTypeInfo> TextTypes { get; init; }
    public required List<NamedInfo> DimensionTypes { get; init; }
    public required List<DetailItemInfo> DetailItems { get; init; }
    public required int InsulationInstances { get; init; }
    public required string DocumentTitle { get; init; }
    public required string RevitVersion { get; init; }

    public static RevitStandards Read(Document doc)
    {
        var linePatternNames = new FilteredElementCollector(doc).OfClass(typeof(LinePatternElement))
            .Cast<LinePatternElement>().ToDictionary(p => p.Id, p => p.Name);

        string PatternName(ElementId id) =>
            id == LinePatternElement.GetSolidPatternId() ? "Solid" :
            linePatternNames.TryGetValue(id, out var n) ? n : "";

        var lines = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
        var lineStyles = new List<LineStyleInfo>();
        foreach (Category sub in lines.SubCategories)
        {
            var color = sub.LineColor;
            lineStyles.Add(new LineStyleInfo(
                sub.Name,
                sub.GetLineWeight(GraphicsStyleType.Projection) ?? 0,
                PatternName(sub.GetLinePatternId(GraphicsStyleType.Projection)),
                color.IsValid ? $"#{color.Red:X2}{color.Green:X2}{color.Blue:X2}" : ""));
        }

        var linePatterns = new FilteredElementCollector(doc).OfClass(typeof(LinePatternElement))
            .Cast<LinePatternElement>()
            .Select(p => new NamedInfo(p.Name, string.Join(" ", p.GetLinePattern().GetSegments()
                .Select(s => $"{s.Type}:{s.Length * FeetToMm:0.##}"))))
            .ToList();

        var fillPatterns = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement))
            .Cast<FillPatternElement>()
            .Select(p =>
            {
                var fp = p.GetFillPattern();
                return new FillPatternInfo(p.Name, fp.Target.ToString(), fp.IsSolidFill, fp.GridCount,
                    fp.GridCount > 0 ? string.Join("; ", fp.GetFillGrids().Select(g =>
                        $"angle {g.Angle * 180 / Math.PI:0.#} offset {g.Offset * FeetToMm:0.###}")) : "");
            })
            .ToList();

        var fillPatternNames = fillPatterns.Count > 0
            ? new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).ToDictionary(e => e.Id, e => e.Name)
            : new Dictionary<ElementId, string>();
        string FillName(ElementId id) => fillPatternNames.TryGetValue(id, out var n) ? n : "";
        static string Hex(Color c) => c.IsValid ? $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}" : "";

        var regionTypes = new FilteredElementCollector(doc).OfClass(typeof(FilledRegionType))
            .Cast<FilledRegionType>()
            .Select(t => new FilledRegionTypeInfo(
                t.Name,
                FillName(t.ForegroundPatternId), Hex(t.ForegroundPatternColor),
                FillName(t.BackgroundPatternId), Hex(t.BackgroundPatternColor),
                t.LineWeight, t.IsMasking))
            .ToList();

        var textTypes = new FilteredElementCollector(doc).OfClass(typeof(TextNoteType))
            .Cast<TextNoteType>()
            .Select(t => new TextTypeInfo(
                t.Name,
                Math.Round((t.get_Parameter(BuiltInParameter.TEXT_SIZE)?.AsDouble() ?? 0) * FeetToMm, 2),
                t.get_Parameter(BuiltInParameter.TEXT_FONT)?.AsString() ?? "",
                t.get_Parameter(BuiltInParameter.TEXT_WIDTH_SCALE)?.AsDouble() ?? 1.0))
            .ToList();

        var dimTypes = new FilteredElementCollector(doc).OfClass(typeof(DimensionType))
            .Cast<DimensionType>()
            .Where(t => t.StyleType == DimensionStyleType.Linear)
            .Select(t => new NamedInfo(t.Name, ""))
            .ToList();

        var detailItems = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol))
            .OfCategory(BuiltInCategory.OST_DetailComponents)
            .Cast<FamilySymbol>()
            .Select(s => new DetailItemInfo(s.FamilyName, s.Name))
            .OrderBy(d => d.Family).ThenBy(d => d.Type)
            .ToList();

        var insulation = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_InsulationLines)
            .WhereElementIsNotElementType().GetElementCount();

        return new RevitStandards
        {
            LineStyles = lineStyles.OrderBy(l => l.Name).ToList(),
            LinePatterns = linePatterns.OrderBy(p => p.Name).ToList(),
            FillPatterns = fillPatterns.OrderBy(p => p.Name).ToList(),
            FilledRegionTypes = regionTypes.OrderBy(r => r.Name).ToList(),
            TextTypes = textTypes.OrderBy(t => t.SizeMm).ToList(),
            DimensionTypes = dimTypes.OrderBy(d => d.Name).ToList(),
            DetailItems = detailItems,
            InsulationInstances = insulation,
            DocumentTitle = doc.Title,
            RevitVersion = doc.Application.VersionNumber,
        };
    }
}

public sealed record LineStyleInfo(string Name, int Pen, string Pattern, string Color);
public sealed record NamedInfo(string Name, string Details);
public sealed record FillPatternInfo(string Name, string Target, bool IsSolid, int Grids, string GridSummary);
public sealed record FilledRegionTypeInfo(string Name, string ForegroundPattern, string ForegroundColor, string BackgroundPattern, string BackgroundColor, int LineWeight, bool IsMasking);
public sealed record TextTypeInfo(string Name, double SizeMm, string Font, double WidthFactor);
public sealed record DetailItemInfo(string Family, string Type);

using Autodesk.Revit.DB;
using DetailConverter.Core.Mapping;
using DetailConverter.Core.Model;

namespace DetailConverter.Revit.Services;

public sealed class WriteOptions
{
    /// <summary>Drawing scale denominator, e.g. 5 for 1:5.</summary>
    public int Scale { get; set; } = 5;
    public bool Lines { get; set; } = true;
    public bool Fills { get; set; } = true;
    public bool Texts { get; set; } = true;
    public bool Hatches { get; set; } = true;
}

public sealed class WriteReport
{
    public int Lines { get; set; }
    public int LinesSkippedShort { get; set; }
    public int LinesIgnoredColor { get; set; }
    public int Fills { get; set; }
    public int FillsSkippedWhite { get; set; }
    public int FillsFailed { get; set; }
    public int Texts { get; set; }
    public int TextsFailed { get; set; }
    public int Hatches { get; set; }
    public int HatchesFailed { get; set; }
    public int Insulations { get; set; }
    public List<string> CreatedStyles { get; } = new();
    public List<string> Messages { get; } = new();
}

/// <summary>
/// Writes a <see cref="DetailDrawing"/> into a Revit view as native detail elements.
/// Must be called inside an open transaction.
/// </summary>
public sealed class DetailWriter
{
    private const double MmToFeet = 1.0 / 304.8;

    private readonly Document _doc;
    private readonly View _view;
    private readonly MappingProfile _profile;
    private readonly WriteOptions _options;
    private readonly WriteReport _report = new();

    private readonly Dictionary<string, GraphicsStyle> _lineStyleCache = new();
    private readonly Dictionary<string, ElementId> _fillTypeCache = new();
    private readonly Dictionary<double, ElementId> _textTypeCache = new();

    private readonly XYZ _origin;
    private readonly XYZ _right;
    private readonly XYZ _up;
    private RectMm _extent;

    public DetailWriter(Document doc, View view, MappingProfile profile, WriteOptions options)
    {
        _doc = doc;
        _view = view;
        _profile = profile;
        _options = options;

        if (view is ViewDrafting)
        {
            _origin = XYZ.Zero;
            _right = XYZ.BasisX;
            _up = XYZ.BasisY;
        }
        else
        {
            _origin = view.Origin;
            _right = view.RightDirection;
            _up = view.UpDirection;
        }
    }

    public WriteReport Write(DetailDrawing drawing)
    {
        _extent = drawing.Extent;
        if (_options.Fills) WriteFills(drawing);

        var extraLines = new List<DetailConverter.Core.Model.Segment>();
        if (_options.Hatches && drawing.Hatches.Count > 0)
        {
            var tolerance = _doc.Application.ShortCurveTolerance;
            var hatchWriter = new HatchWriter(_doc, _view, _profile, _report, ToModel, _options.Scale);
            var keep = hatchWriter.Write(drawing.Hatches, loop => BuildLoop(loop, tolerance), GetInvisibleLineStyleId());
            hatchWriter.Finish();
            extraLines.AddRange(keep.SelectMany(h => h.SourceLines));
        }
        else
        {
            extraLines.AddRange(drawing.Hatches.SelectMany(h => h.SourceLines));
        }
        drawing.Segments.AddRange(extraLines);

        if (_options.Lines) WriteLines(drawing);
        if (_options.Texts) WriteTexts(drawing);
        return _report;
    }

    /// <summary>Paper mm (relative to the lower-left of the extent) to model coordinates.</summary>
    private XYZ ToModel(Pt p)
    {
        var x = (p.X - _extent.MinX) * _options.Scale * MmToFeet;
        var y = (p.Y - _extent.MinY) * _options.Scale * MmToFeet;
        return _origin + _right * x + _up * y;
    }

    // ---------------------------------------------------------------- lines

    private void WriteLines(DetailDrawing drawing)
    {
        var tolerance = _doc.Application.ShortCurveTolerance;
        foreach (var group in drawing.Segments.GroupBy(s => s.Style.Key))
        {
            var style = group.First().Style;
            if (_profile.IsIgnored(style.Color))
            {
                _report.LinesIgnoredColor += group.Count();
                continue;
            }

            GraphicsStyle graphicsStyle;
            try
            {
                graphicsStyle = GetLineStyle(style);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                _report.Messages.Add($"Line style for {style.Key} could not be created ({ex.Message}); using <Thin Lines>.");
                graphicsStyle = FindLineStyle("<Thin Lines>") ?? FindLineStyle("Thin Lines")!;
            }
            var batch = new CurveArray();
            foreach (var s in group)
            {
                var a = ToModel(s.A);
                var b = ToModel(s.B);
                if (a.DistanceTo(b) < tolerance)
                {
                    _report.LinesSkippedShort++;
                    continue;
                }
                batch.Append(Line.CreateBound(a, b));
                if (batch.Size >= 2000) Flush(batch, graphicsStyle);
            }
            Flush(batch, graphicsStyle);
        }
    }

    private void Flush(CurveArray batch, GraphicsStyle style)
    {
        if (batch.Size == 0) return;
        var created = _doc.Create.NewDetailCurveArray(_view, batch);
        foreach (DetailCurve c in created)
        {
            c.LineStyle = style;
            _report.Lines++;
        }
        batch.Clear();
    }

    private GraphicsStyle GetLineStyle(StrokeStyle style)
    {
        if (_lineStyleCache.TryGetValue(style.Key, out var cached)) return cached;

        var rule = _profile.FindLine(style);
        var name = rule?.LineStyle;
        GraphicsStyle? result = null;
        if (!string.IsNullOrWhiteSpace(name))
        {
            result = FindLineStyle(name!);
            if (result == null) _report.Messages.Add($"Line style '{name}' from mapping.json not found; using an automatic style.");
        }

        if (result == null)
        {
            name = _profile.AutoLineStyleName(style);
            result = FindLineStyle(name) ?? CreateLineStyle(name, style);
            if (rule == null)
            {
                _profile.LineRules.Add(new LineRule
                {
                    WidthMm = style.WidthClass,
                    Color = style.Color.Hex,
                    Dash = style.Dash?.Key ?? "solid",
                    LineStyle = name,
                });
            }
        }

        _lineStyleCache[style.Key] = result;
        return result;
    }

    private GraphicsStyle? FindLineStyle(string name)
    {
        var lines = _doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
        foreach (Category sub in lines.SubCategories)
        {
            if (string.Equals(sub.Name, name, StringComparison.OrdinalIgnoreCase))
                return sub.GetGraphicsStyle(GraphicsStyleType.Projection);
        }
        return null;
    }

    private GraphicsStyle CreateLineStyle(string name, StrokeStyle style)
    {
        var lines = _doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
        var sub = _doc.Settings.Categories.NewSubcategory(lines, name);
        sub.SetLineWeight(_profile.PenFor(style.WidthMm), GraphicsStyleType.Projection);
        sub.LineColor = new Color(style.Color.R, style.Color.G, style.Color.B);
        sub.SetLinePatternId(style.Dash != null ? GetLinePattern(style.Dash) : LinePatternElement.GetSolidPatternId(), GraphicsStyleType.Projection);
        _report.CreatedStyles.Add("Line style: " + name);
        return sub.GetGraphicsStyle(GraphicsStyleType.Projection);
    }

    private ElementId GetLinePattern(DashPattern dash)
    {
        var name = _profile.AutoLinePatternName(dash);
        var existing = LinePatternElement.GetLinePatternElementByName(_doc, name);
        if (existing != null) return existing.Id;

        // Revit rejects patterns with very short dashes or spaces. Try the measured pattern with a
        // minimum length first, then a coarser version, and fall back to a solid line.
        foreach (var minMm in new[] { 0.8, 1.6 })
        {
            try
            {
                var pattern = new LinePattern(name);
                pattern.SetSegments(BuildSegments(dash, minMm));
                var element = LinePatternElement.Create(_doc, pattern);
                _report.CreatedStyles.Add($"Line pattern: {name}");
                return element.Id;
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException)
            {
                // Try the next, coarser variant.
            }
        }

        _report.Messages.Add($"Dash pattern {dash.Key} mm could not be created in Revit; those lines use a solid pattern.");
        return LinePatternElement.GetSolidPatternId();
    }

    private static List<LinePatternSegment> BuildSegments(DashPattern dash, double minMm)
    {
        var segments = new List<LinePatternSegment>();
        for (var i = 0; i < dash.Lengths.Count; i++)
        {
            var mm = dash.Lengths[i];
            if (i % 2 == 0)
            {
                // Very short dashes are drawn as dots (length 0), like in dash-dot patterns.
                segments.Add(mm < 0.5
                    ? new LinePatternSegment(LinePatternSegmentType.Dot, 0)
                    : new LinePatternSegment(LinePatternSegmentType.Dash, Math.Max(mm, minMm) * MmToFeet));
            }
            else
            {
                segments.Add(new LinePatternSegment(LinePatternSegmentType.Space, Math.Max(mm, minMm) * MmToFeet));
            }
        }
        // A pattern must start with a dash and end with a space.
        if (segments.Count % 2 == 1)
            segments.Add(new LinePatternSegment(LinePatternSegmentType.Space, Math.Max(dash.Lengths[^1], minMm) * MmToFeet));
        if (segments[0].Type == LinePatternSegmentType.Dot)
            segments[0] = new LinePatternSegment(LinePatternSegmentType.Dash, minMm * MmToFeet);
        return segments;
    }

    // ---------------------------------------------------------------- fills

    private void WriteFills(DetailDrawing drawing)
    {
        var invisible = GetInvisibleLineStyleId();
        var tolerance = _doc.Application.ShortCurveTolerance;

        foreach (var fill in drawing.Fills)
        {
            if (_profile.SkipWhiteFills && fill.Color.IsWhite)
            {
                _report.FillsSkippedWhite++;
                continue;
            }

            try
            {
                var loops = new List<CurveLoop>();
                foreach (var loop in fill.Loops)
                {
                    var cl = BuildLoop(loop, tolerance);
                    if (cl != null) loops.Add(cl);
                }
                if (loops.Count == 0) { _report.FillsFailed++; continue; }

                var region = FilledRegion.Create(_doc, GetFillType(fill.Color), _view.Id, loops);
                if (invisible != ElementId.InvalidElementId) region.SetLineStyleId(invisible);
                _report.Fills++;
            }
            catch (Exception)
            {
                // Typically self-intersecting or overlapping loops; they are reported, not fatal.
                _report.FillsFailed++;
            }
        }
    }

    private CurveLoop? BuildLoop(List<Pt> loop, double tolerance)
    {
        // Drop points that would make edges shorter than Revit accepts.
        var pts = new List<XYZ>();
        foreach (var p in loop)
        {
            var m = ToModel(p);
            if (pts.Count == 0 || pts[^1].DistanceTo(m) >= tolerance) pts.Add(m);
        }
        while (pts.Count > 2 && pts[^1].DistanceTo(pts[0]) < tolerance) pts.RemoveAt(pts.Count - 1);
        if (pts.Count < 3) return null;

        var cl = new CurveLoop();
        for (var i = 0; i < pts.Count; i++)
            cl.Append(Line.CreateBound(pts[i], pts[(i + 1) % pts.Count]));
        return cl;
    }

    private ElementId GetFillType(Rgb color)
    {
        if (_fillTypeCache.TryGetValue(color.Hex, out var id)) return id;

        var types = new FilteredElementCollector(_doc).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>().ToList();
        var rule = _profile.FindFill(color);
        FilledRegionType? type = null;
        if (rule != null)
        {
            type = types.FirstOrDefault(t => string.Equals(t.Name, rule.FilledRegionType, StringComparison.OrdinalIgnoreCase));
            if (type == null) _report.Messages.Add($"Filled region type '{rule.FilledRegionType}' from mapping.json not found; using an automatic type.");
        }

        if (type == null)
        {
            var name = _profile.AutoFillTypeName(color);
            type = types.FirstOrDefault(t => t.Name == name);
            if (type == null)
            {
                type = (FilledRegionType)types[0].Duplicate(name);
                type.ForegroundPatternId = GetSolidFillPatternId();
                type.ForegroundPatternColor = new Color(color.R, color.G, color.B);
                type.BackgroundPatternId = ElementId.InvalidElementId;
                type.IsMasking = false;
                _report.CreatedStyles.Add("Filled region type: " + name);
            }
            if (rule == null) _profile.FillRules.Add(new FillRule { Color = color.Hex, FilledRegionType = name });
        }

        _fillTypeCache[color.Hex] = type.Id;
        return type.Id;
    }

    private ElementId GetSolidFillPatternId()
    {
        var solid = new FilteredElementCollector(_doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>()
            .FirstOrDefault(p => p.GetFillPattern().IsSolidFill);
        return solid?.Id ?? ElementId.InvalidElementId;
    }

    private ElementId GetInvisibleLineStyleId()
    {
        var invisibleCategoryId = new ElementId(BuiltInCategory.OST_InvisibleLines);
        foreach (var id in FilledRegion.GetValidLineStyleIdsForFilledRegion(_doc))
        {
            if (_doc.GetElement(id) is GraphicsStyle gs && gs.GraphicsStyleCategory?.Id == invisibleCategoryId)
                return id;
        }
        return ElementId.InvalidElementId;
    }

    // ---------------------------------------------------------------- texts

    private void WriteTexts(DetailDrawing drawing)
    {
        foreach (var t in drawing.Texts)
        {
            try
            {
                var opts = new TextNoteOptions(GetTextType(t.HeightMm))
                {
                    HorizontalAlignment = HorizontalTextAlignment.Left,
                    Rotation = t.RotationDeg * Math.PI / 180,
                };

                // Revit places a text note by the top-left corner of its box: move up from the baseline
                // by roughly one line height, along the text's own up direction.
                var rad = t.RotationDeg * Math.PI / 180;
                var upPaper = new Pt(-Math.Sin(rad), Math.Cos(rad)) * (t.FontSizeMm * 0.95);
                var position = ToModel(t.Origin + upPaper);
                TextNote.Create(_doc, _view.Id, position, t.Text, opts);
                _report.Texts++;
            }
            catch (Exception)
            {
                _report.TextsFailed++;
            }
        }
    }

    private ElementId GetTextType(double heightMm)
    {
        var key = Math.Round(heightMm, 1);
        if (_textTypeCache.TryGetValue(key, out var id)) return id;

        var types = new FilteredElementCollector(_doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>().ToList();
        var rule = _profile.FindText(heightMm);
        TextNoteType? type = null;
        if (rule != null)
        {
            type = types.FirstOrDefault(t => string.Equals(t.Name, rule.TextNoteType, StringComparison.OrdinalIgnoreCase));
            if (type == null) _report.Messages.Add($"Text type '{rule.TextNoteType}' from mapping.json not found; using the closest size.");
        }

        if (type == null)
        {
            // Closest existing size; prefer Arial-family fonts on ties.
            type = types
                .OrderBy(t => Math.Abs(SizeMm(t) - key))
                .ThenBy(t => (t.get_Parameter(BuiltInParameter.TEXT_FONT)?.AsString() ?? "").Contains("Arial") ? 0 : 1)
                .First();
            if (rule == null) _profile.TextRules.Add(new TextRule { HeightMm = key, TextNoteType = type.Name });
        }

        _textTypeCache[key] = type.Id;
        return type.Id;
    }

    private static double SizeMm(TextNoteType t) =>
        (t.get_Parameter(BuiltInParameter.TEXT_SIZE)?.AsDouble() ?? 0) * 304.8;
}

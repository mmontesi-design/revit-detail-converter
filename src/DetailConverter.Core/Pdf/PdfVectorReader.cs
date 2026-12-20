using System.Globalization;
using System.Text;
using DetailConverter.Core.Geometry;
using DetailConverter.Core.Model;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Graphics.Operations;
using UglyToad.PdfPig.Graphics.Operations.General;
using UglyToad.PdfPig.Graphics.Operations.PathConstruction;
using UglyToad.PdfPig.Graphics.Operations.SpecialGraphicsState;

namespace DetailConverter.Core.Pdf;

public sealed class PdfReadOptions
{
    /// <summary>1-based page number.</summary>
    public int PageNumber { get; set; } = 1;

    /// <summary>Optional crop rectangle in paper mm, measured from the lower-left corner of the page.</summary>
    public RectMm? CropMm { get; set; }

    public bool ReadText { get; set; } = true;
    public bool ReadFills { get; set; } = true;

    /// <summary>Maximum chord deviation when flattening curves, paper mm.</summary>
    public double CurveToleranceMm { get; set; } = 0.05;
}

public sealed class PdfReadReport
{
    public int StrokeOperations { get; set; }
    public int FillOperations { get; set; }
    public int ClipOperations { get; set; }
    public int IgnoredXObjects { get; set; }
    public int Letters { get; set; }
    public double PageWidthMm { get; set; }
    public double PageHeightMm { get; set; }
    public int PageCount { get; set; }
}

/// <summary>
/// Reads the vector content of one PDF page into a <see cref="DetailDrawing"/>.
/// It interprets the content stream itself (instead of PdfPig's high-level paths) so that it can
/// track the transformation matrix for true line widths and keep the clip paths that bound hatches.
/// </summary>
public sealed class PdfVectorReader
{
    private const double PtToMm = 25.4 / 72.0;

    public static (DetailDrawing Drawing, PdfReadReport Report) Read(string path, PdfReadOptions options)
    {
        using var doc = PdfDocument.Open(path);
        var report = new PdfReadReport { PageCount = doc.NumberOfPages };
        var page = doc.GetPage(Math.Clamp(options.PageNumber, 1, doc.NumberOfPages));
        var reader = new PdfVectorReader(page, options, report);
        var drawing = reader.Run();
        drawing.SourceName = Path.GetFileName(path);
        drawing.PageNumber = page.Number;
        return (drawing, report);
    }

    /// <summary>Page size in mm and page count, without reading the content.</summary>
    public static (double WidthMm, double HeightMm, int PageCount) GetPageInfo(string path, int pageNumber)
    {
        using var doc = PdfDocument.Open(path);
        var page = doc.GetPage(Math.Clamp(pageNumber, 1, doc.NumberOfPages));
        var box = page.CropBox.Bounds;
        return (box.Width * PtToMm, box.Height * PtToMm, doc.NumberOfPages);
    }

    private readonly Page _page;
    private readonly PdfReadOptions _options;
    private readonly PdfReadReport _report;
    private readonly DetailDrawing _drawing = new();
    private readonly double _originX;
    private readonly double _originY;

    private GraphicsState _state = new();
    private readonly Stack<GraphicsState> _stack = new();

    // Current path under construction, already in paper mm.
    private readonly List<List<Pt>> _subpaths = new();
    private readonly List<bool> _closed = new();
    private List<Pt>? _current;
    private int _curveCounter;
    private readonly List<int> _pendingCurveIds = new();
    private bool? _pendingClipEvenOdd;

    private PdfVectorReader(Page page, PdfReadOptions options, PdfReadReport report)
    {
        _page = page;
        _options = options;
        _report = report;
        var box = page.CropBox.Bounds;
        _originX = box.Left;
        _originY = box.Bottom;
        report.PageWidthMm = box.Width * PtToMm;
        report.PageHeightMm = box.Height * PtToMm;
    }

    private DetailDrawing Run()
    {
        foreach (var op in _page.Operations)
            Handle(op);

        if (_options.ReadText)
            ReadText();

        var extent = new RectMm(0, 0, _report.PageWidthMm, _report.PageHeightMm);
        if (_options.CropMm is { IsEmpty: false } crop)
        {
            ApplyCrop(crop);
            extent = crop;
        }
        _drawing.Extent = extent;
        return _drawing;
    }

    private Pt ToMm(double x, double y)
    {
        var (tx, ty) = _state.Ctm.Transform(x, y);
        return new Pt((tx - _originX) * PtToMm, (ty - _originY) * PtToMm);
    }

    private void Handle(IGraphicsStateOperation op)
    {
        switch (op)
        {
            case Push:
                _stack.Push(_state.Clone());
                return;
            case Pop:
                if (_stack.Count > 0) _state = _stack.Pop();
                return;
            case ModifyCurrentTransformationMatrix cm:
                var v = cm.Value;
                _state.Ctm = new Matrix(v[0], v[1], v[2], v[3], v[4], v[5]).Multiply(_state.Ctm);
                return;
            case SetLineWidth w:
                _state.LineWidth = w.Width;
                return;
            case SetLineDashPattern d:
                _state.Dash = d.Pattern.Array.Count == 0 ? null : d.Pattern.Array.ToArray();
                _state.DashScale = _state.Ctm.ScaleFactor;
                return;
            case BeginNewSubpath m:
                _current = new List<Pt> { ToMm(m.X, m.Y) };
                _subpaths.Add(_current);
                _closed.Add(false);
                return;
            case AppendStraightLineSegment l:
                EnsureCurrent();
                _current!.Add(ToMm(l.X, l.Y));
                return;
            case AppendDualControlPointBezierCurve c:
                AppendCurve(ToMm(c.X1, c.Y1), ToMm(c.X2, c.Y2), ToMm(c.X3, c.Y3));
                return;
            case AppendStartControlPointBezierCurve v2:
                // 'v': first control point equals the current point.
                EnsureCurrent();
                AppendCurve(_current![^1], ToMm(v2.X2, v2.Y2), ToMm(v2.X3, v2.Y3));
                return;
            case AppendEndControlPointBezierCurve y:
                // 'y': second control point equals the end point.
                var end = ToMm(y.X3, y.Y3);
                AppendCurve(ToMm(y.X1, y.Y1), end, end);
                return;
            case AppendRectangle re:
                var p0 = ToMm(re.LowerLeftX, re.LowerLeftY);
                var p1 = ToMm(re.LowerLeftX + re.Width, re.LowerLeftY);
                var p2 = ToMm(re.LowerLeftX + re.Width, re.LowerLeftY + re.Height);
                var p3 = ToMm(re.LowerLeftX, re.LowerLeftY + re.Height);
                _current = new List<Pt> { p0, p1, p2, p3 };
                _subpaths.Add(_current);
                _closed.Add(true);
                _current = new List<Pt> { p0 };
                _subpaths.Add(_current);
                _closed.Add(false);
                return;
            case CloseSubpath:
                CloseCurrent();
                return;
            case InvokeNamedXObject:
                _report.IgnoredXObjects++;
                return;
        }

        switch (op.Operator)
        {
            // Clip: applies at the next path-painting operator.
            case "W": _pendingClipEvenOdd = false; return;
            case "W*": _pendingClipEvenOdd = true; return;

            // Path painting.
            case "S": Paint(stroke: true, fill: false, close: false, evenOdd: false); return;
            case "s": Paint(stroke: true, fill: false, close: true, evenOdd: false); return;
            case "f":
            case "F": Paint(stroke: false, fill: true, close: true, evenOdd: false); return;
            case "f*": Paint(stroke: false, fill: true, close: true, evenOdd: true); return;
            case "B": Paint(stroke: true, fill: true, close: false, evenOdd: false); return;
            case "B*": Paint(stroke: true, fill: true, close: false, evenOdd: true); return;
            case "b": Paint(stroke: true, fill: true, close: true, evenOdd: false); return;
            case "b*": Paint(stroke: true, fill: true, close: true, evenOdd: true); return;
            case "n": Paint(stroke: false, fill: false, close: false, evenOdd: false); return;

            // Colours.
            case "G": _state.StrokeColor = ParseColor(op, 1) ?? _state.StrokeColor; return;
            case "g": _state.FillColor = ParseColor(op, 1) ?? _state.FillColor; return;
            case "RG": _state.StrokeColor = ParseColor(op, 3) ?? _state.StrokeColor; return;
            case "rg": _state.FillColor = ParseColor(op, 3) ?? _state.FillColor; return;
            case "K": _state.StrokeColor = ParseColor(op, 4) ?? _state.StrokeColor; return;
            case "k": _state.FillColor = ParseColor(op, 4) ?? _state.FillColor; return;
            case "SC":
            case "SCN": _state.StrokeColor = ParseColor(op, 0) ?? _state.StrokeColor; return;
            case "sc":
            case "scn": _state.FillColor = ParseColor(op, 0) ?? _state.FillColor; return;
        }
    }

    private void EnsureCurrent()
    {
        if (_current != null) return;
        _current = new List<Pt> { new(0, 0) };
        _subpaths.Add(_current);
        _closed.Add(false);
    }

    private void AppendCurve(Pt c1, Pt c2, Pt end)
    {
        EnsureCurrent();
        var start = _current![^1];
        var id = ++_curveCounter;
        // Remember which point indices belong to a curve so the segments get a CurveId.
        var startIndex = _current.Count;
        foreach (var p in GeometryUtils.FlattenCubic(start, c1, c2, end, _options.CurveToleranceMm))
            _current.Add(p);
        _curveMarks.Add((_current, startIndex, _current.Count, id));
    }

    private readonly List<(List<Pt> Path, int From, int To, int Id)> _curveMarks = new();

    private void CloseCurrent()
    {
        if (_current == null) return;
        var idx = _subpaths.IndexOf(_current);
        if (idx >= 0) _closed[idx] = true;
        // A new subpath starts at the same point.
        var start = _current[0];
        _current = new List<Pt> { start };
        _subpaths.Add(_current);
        _closed.Add(false);
    }

    private void Paint(bool stroke, bool fill, bool close, bool evenOdd)
    {
        if (close && _current != null)
        {
            var idx = _subpaths.IndexOf(_current);
            if (idx >= 0) _closed[idx] = true;
        }

        if (stroke)
        {
            _report.StrokeOperations++;
            EmitStroke();
        }

        if (fill && _options.ReadFills)
        {
            _report.FillOperations++;
            EmitFill(evenOdd);
        }

        if (_pendingClipEvenOdd is { } clipEvenOdd)
        {
            _report.ClipOperations++;
            AddClip(clipEvenOdd);
            _pendingClipEvenOdd = null;
        }

        _subpaths.Clear();
        _closed.Clear();
        _curveMarks.Clear();
        _current = null;
    }

    private StrokeStyle CurrentStrokeStyle()
    {
        var scale = _state.Ctm.ScaleFactor;
        var widthMm = _state.LineWidth * scale * PtToMm;
        DashPattern? dash = null;
        if (_state.Dash is { Length: > 0 } d && d.Any(x => x > 0))
            dash = new DashPattern(d.Select(x => Math.Round(x * _state.DashScale * PtToMm, 2)).ToArray());
        return new StrokeStyle(Math.Round(widthMm, 3), _state.StrokeColor, dash);
    }

    private void EmitStroke()
    {
        var style = CurrentStrokeStyle();
        var clipChain = _state.Clips;
        var innermost = clipChain.Count > 0 ? clipChain[^1] : -1;

        for (var s = 0; s < _subpaths.Count; s++)
        {
            var pts = _subpaths[s];
            if (pts.Count < 2) continue;
            var n = _closed[s] ? pts.Count : pts.Count - 1;
            for (var i = 0; i < n; i++)
            {
                var a = pts[i];
                var b = pts[(i + 1) % pts.Count];
                if (a.DistanceTo(b) < 1e-4) continue;
                var curveId = CurveIdFor(pts, i + 1);
                foreach (var (ca, cb) in ClipToChain(a, b, clipChain))
                {
                    _drawing.Segments.Add(new Segment(ca, cb, style)
                    {
                        ClipId = innermost,
                        CurveId = curveId,
                        PathId = _report.StrokeOperations,
                    });
                }
            }
        }
    }

    private int CurveIdFor(List<Pt> path, int pointIndex)
    {
        foreach (var m in _curveMarks)
        {
            if (ReferenceEquals(m.Path, path) && pointIndex >= m.From && pointIndex < m.To)
                return m.Id;
        }
        return 0;
    }

    private IEnumerable<(Pt, Pt)> ClipToChain(Pt a, Pt b, List<int> chain)
    {
        IEnumerable<(Pt, Pt)> pieces = new[] { (a, b) };
        foreach (var id in chain)
        {
            var clip = _drawing.Clips[id];
            var next = new List<(Pt, Pt)>();
            foreach (var (pa, pb) in pieces)
            {
                var segBounds = RectMm.FromPoints(new[] { pa, pb });
                if (!clip.Bounds.Inflate(1e-6).Intersects(segBounds)) continue;
                if (clip.IsAxisAlignedRectangle)
                {
                    if (clip.Bounds.Inflate(1e-6).ContainsRect(segBounds)) { next.Add((pa, pb)); continue; }
                    var x = pa;
                    var y = pb;
                    if (GeometryUtils.ClipSegmentToRect(ref x, ref y, clip.Bounds)) next.Add((x, y));
                    continue;
                }
                next.AddRange(GeometryUtils.ClipSegmentToPolygon(pa, pb, clip.Loops));
            }
            pieces = next;
        }
        return pieces;
    }

    private void EmitFill(bool evenOdd)
    {
        var area = new FillArea
        {
            Color = _state.FillColor,
            EvenOdd = evenOdd,
            ClipId = _state.Clips.Count > 0 ? _state.Clips[^1] : -1,
        };
        foreach (var loop in _subpaths)
        {
            var clean = GeometryUtils.RemoveClosingDuplicate(loop);
            if (clean.Count >= 3 && Math.Abs(GeometryUtils.SignedArea(clean)) > 1e-4)
                area.Loops.Add(clean);
        }
        if (area.Loops.Count > 0) _drawing.Fills.Add(area);
    }

    private void AddClip(bool evenOdd)
    {
        var region = new ClipRegion { Id = _drawing.Clips.Count, EvenOdd = evenOdd };
        foreach (var loop in _subpaths)
        {
            var clean = GeometryUtils.RemoveClosingDuplicate(loop);
            if (clean.Count >= 3) region.Loops.Add(clean);
        }
        if (region.Loops.Count == 0) return;
        region.Bounds = RectMm.FromPoints(region.Loops.SelectMany(l => l));
        region.IsAxisAlignedRectangle = region.Loops.Count == 1 && GeometryUtils.IsAxisAlignedRectangle(region.Loops[0]);
        _drawing.Clips.Add(region);
        // Clips are intersected with the existing clip; the chain is a copy so q/Q restores it.
        _state.Clips = new List<int>(_state.Clips) { region.Id };
    }

    private static Rgb? ParseColor(IGraphicsStateOperation op, int expected)
    {
        using var ms = new MemoryStream();
        op.Write(ms);
        var text = Encoding.ASCII.GetString(ms.ToArray());
        var nums = new List<double>();
        foreach (var token in text.Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                nums.Add(d);
        }
        var count = expected > 0 ? expected : nums.Count;
        return count switch
        {
            1 when nums.Count >= 1 => Rgb.FromUnit(nums[0], nums[0], nums[0]),
            3 when nums.Count >= 3 => Rgb.FromUnit(nums[0], nums[1], nums[2]),
            4 when nums.Count >= 4 => Rgb.FromCmyk(nums[0], nums[1], nums[2], nums[3]),
            _ => null,
        };
    }

    private void ReadText()
    {
        var letters = _page.Letters;
        _report.Letters = letters.Count;
        TextItem? current = null;
        Pt lastEnd = default;
        double lastAngle = 0;
        var sb = new StringBuilder();

        void Flush()
        {
            if (current == null) return;
            current.Text = sb.ToString().Trim();
            if (current.Text.Length > 0) _drawing.Texts.Add(current);
            current = null;
            sb.Clear();
        }

        foreach (var letter in letters)
        {
            var start = new Pt((letter.StartBaseLine.X - _originX) * PtToMm, (letter.StartBaseLine.Y - _originY) * PtToMm);
            var end = new Pt((letter.EndBaseLine.X - _originX) * PtToMm, (letter.EndBaseLine.Y - _originY) * PtToMm);
            var emMm = letter.PointSize * PtToMm;
            var dir = end - start;
            var angle = dir.Length > 1e-6 ? Math.Atan2(dir.Y, dir.X) * 180 / Math.PI : lastAngle;

            if (string.IsNullOrWhiteSpace(letter.Value))
            {
                if (current != null) sb.Append(' ');
                if (dir.Length > 1e-6) lastEnd = end;
                continue;
            }

            var continues = false;
            if (current != null)
            {
                var gapVec = start - lastEnd;
                var rad = current.RotationDeg * Math.PI / 180;
                var along = gapVec.X * Math.Cos(rad) + gapVec.Y * Math.Sin(rad);
                var across = -gapVec.X * Math.Sin(rad) + gapVec.Y * Math.Cos(rad);
                var sameSize = Math.Abs(emMm - current.FontSizeMm) < 0.15 * current.FontSizeMm;
                var sameAngle = Math.Abs(NormalizeAngle(angle - current.RotationDeg)) < 2;
                continues = sameSize && sameAngle && Math.Abs(across) < 0.2 * emMm && along > -0.3 * emMm && along < 1.2 * emMm;
                if (continues && along > 0.22 * emMm && sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
            }

            if (!continues)
            {
                Flush();
                current = new TextItem
                {
                    Origin = start,
                    FontSizeMm = emMm,
                    HeightMm = Math.Round(emMm * 0.716, 2), // Helvetica/Arial cap height ratio.
                    RotationDeg = Math.Round(angle, 2),
                    FontName = CleanFontName(letter.FontName),
                    Color = ColorOf(letter),
                };
            }

            sb.Append(ExpandLigatures(letter.Value));
            lastEnd = end;
            lastAngle = angle;
        }
        Flush();
    }

    private static string ExpandLigatures(string value) => value switch
    {
        "\uFB00" => "ff",
        "\uFB01" => "fi",
        "\uFB02" => "fl",
        "\uFB03" => "ffi",
        "\uFB04" => "ffl",
        _ => value,
    };

    private static Rgb ColorOf(Letter letter)
    {
        try
        {
            var (r, g, b) = letter.Color.ToRGBValues();
            return Rgb.FromUnit(r, g, b);
        }
        catch
        {
            return Rgb.Black;
        }
    }

    private static string CleanFontName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        var plus = name.IndexOf('+');
        return plus >= 0 ? name[(plus + 1)..] : name;
    }

    private static double NormalizeAngle(double a)
    {
        while (a > 180) a -= 360;
        while (a < -180) a += 360;
        return a;
    }

    private void ApplyCrop(RectMm crop)
    {
        var segs = new List<Segment>(_drawing.Segments.Count);
        foreach (var s in _drawing.Segments)
        {
            var a = s.A;
            var b = s.B;
            if (!GeometryUtils.ClipSegmentToRect(ref a, ref b, crop)) continue;
            if (a.DistanceTo(b) < 1e-4) continue;
            s.A = a;
            s.B = b;
            segs.Add(s);
        }
        _drawing.Segments.Clear();
        _drawing.Segments.AddRange(segs);

        var fills = new List<FillArea>();
        foreach (var f in _drawing.Fills)
        {
            if (!f.Bounds.Intersects(crop)) continue;
            if (crop.ContainsRect(f.Bounds)) { fills.Add(f); continue; }
            var clipped = new FillArea { Color = f.Color, EvenOdd = f.EvenOdd, ClipId = f.ClipId };
            foreach (var loop in f.Loops)
            {
                var c = GeometryUtils.ClipLoopToRect(loop, crop);
                if (c.Count >= 3 && Math.Abs(GeometryUtils.SignedArea(c)) > 1e-4) clipped.Loops.Add(c);
            }
            if (clipped.Loops.Count > 0) fills.Add(clipped);
        }
        _drawing.Fills.Clear();
        _drawing.Fills.AddRange(fills);

        var texts = _drawing.Texts.Where(t => crop.Contains(t.Origin)).ToList();
        _drawing.Texts.Clear();
        _drawing.Texts.AddRange(texts);
    }

    private sealed class GraphicsState
    {
        public Matrix Ctm = Matrix.Identity;
        public double LineWidth = 1.0;
        public double[]? Dash;
        public double DashScale = 1.0;
        public Rgb StrokeColor = Rgb.Black;
        public Rgb FillColor = Rgb.Black;
        public List<int> Clips = new();

        public GraphicsState Clone() => (GraphicsState)MemberwiseClone();
    }
}

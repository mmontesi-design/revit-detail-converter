using DetailConverter.Core.Model;
using StbImageSharp;

namespace DetailConverter.Core.Raster;

/// <summary>A word found by an OCR engine on a whole page, in pixels of the image it was given.</summary>
public sealed record OcrWord(string Text, int X, int Y, int W, int H, double Confidence, string LineKey);

/// <summary>OCR engine used by the raster reader (Tesseract in the add-in, the tesseract CLI in tests).</summary>
public interface ITextRecognizer
{
    /// <summary>Text of one line image (dark text on white, horizontal), or null/empty.</summary>
    string? Recognize(Bitmap8 lineImage);

    /// <summary>All words on a page image with boxes and confidence (0-100). May return an empty list.</summary>
    IReadOnlyList<OcrWord> FindWords(Bitmap8 pageImage);
}

public sealed class RasterReadOptions
{
    /// <summary>Paper millimetres per source pixel. When 0, <see cref="PaperWidthMm"/> or 150 dpi is used.</summary>
    public double MmPerPixel { get; set; }

    /// <summary>Width of the whole image on paper (mm), e.g. 420 for an A3 landscape sheet.</summary>
    public double PaperWidthMm { get; set; }

    /// <summary>Area to read, in paper mm from the lower-left corner of the image.</summary>
    public RectMm? CropMm { get; set; }

    public bool ReadText { get; set; } = true;
    public bool ReadFills { get; set; } = true;

    /// <summary>Grey value (0-255) below which a pixel is ink. 0 = automatic.</summary>
    public int InkThreshold { get; set; }

    /// <summary>Grey areas smaller than this (paper mm²) are ignored.</summary>
    public double MinFillAreaMm2 { get; set; } = 12;

    /// <summary>Optional OCR engine. Without it, text positions are still found and the text is left empty.</summary>
    public ITextRecognizer? TextRecognizer { get; set; }
}

public sealed class RasterReadReport
{
    public int WidthPx { get; set; }
    public int HeightPx { get; set; }
    public double MmPerPixel { get; set; }
    public double PaperWidthMm { get; set; }
    public double PaperHeightMm { get; set; }
    public int Upscale { get; set; }
    public int InkThreshold { get; set; }
    public int Dots { get; set; }
    public int TextLines { get; set; }
    public int TextRecognized { get; set; }
    public int SolidRegions { get; set; }
    public int GreyRegions { get; set; }
    public int SkeletonChains { get; set; }
    public int HatchCandidateGroups { get; set; }
    public List<string> Warnings { get; } = new();
}

/// <summary>
/// Turns a raster image of a construction detail (scan, screenshot, JPG/PNG) into the same neutral
/// <see cref="DetailDrawing"/> that the PDF reader produces: lines with width classes, solid and grey
/// fills, text positions (optionally OCR) and dot clusters. Hatches are then recognised by the shared
/// <c>HatchDetector</c> because parallel hatch lines are grouped here into one "path" each.
/// </summary>
public sealed class RasterVectorReader
{
    /// <summary>Nominal pens assigned to the width classes, thinnest first.</summary>
    public static readonly double[] NominalPens = { 0.13, 0.25, 0.50, 0.70 };

    /// <summary>Hatch detector settings that tolerate the noise of vectorised raster lines.</summary>
    public static Processing.HatchOptions HatchOptionsForRaster() => new()
    {
        AngleToleranceDeg = 2.5,
        SpacingTolerance = 0.2,
        MinLinesSingleFamily = 5,
        MinCoverage = 0.8,
    };

    private readonly RasterReadOptions _o;
    private readonly RasterReadReport _r = new();
    private readonly DetailDrawing _d = new();

    // Working image (possibly up-scaled crop).
    private int _w, _h, _u;
    private int _ox, _oy, _srcW, _srcH;
    private double _mmpp;          // paper mm per *source* pixel
    private byte[] _gray = Array.Empty<byte>();
    private byte[] _bg = Array.Empty<byte>();
    private byte[] _cg = Array.Empty<byte>();   // crop at source resolution
    private int _cw, _ch;
    private byte[] _sr = Array.Empty<byte>(), _sg = Array.Empty<byte>(), _sb = Array.Empty<byte>();

    private RasterVectorReader(RasterReadOptions o) => _o = o;

    public static (DetailDrawing Drawing, RasterReadReport Report) Read(string path, RasterReadOptions? options = null)
    {
        var bytes = File.ReadAllBytes(path);
        var (d, r) = Read(bytes, options);
        d.SourceName = Path.GetFileName(path);
        return (d, r);
    }

    public static (DetailDrawing Drawing, RasterReadReport Report) Read(byte[] imageBytes, RasterReadOptions? options = null)
    {
        var img = ImageResult.FromMemory(imageBytes, ColorComponents.RedGreenBlue);
        var n = img.Width * img.Height;
        var r = new byte[n];
        var g = new byte[n];
        var b = new byte[n];
        for (var i = 0; i < n; i++)
        {
            r[i] = img.Data[i * 3];
            g[i] = img.Data[i * 3 + 1];
            b[i] = img.Data[i * 3 + 2];
        }
        return Read(img.Width, img.Height, r, g, b, options);
    }

    /// <summary>Reads an image given as separate RGB channels (e.g. decoded by the host application).</summary>
    public static (DetailDrawing Drawing, RasterReadReport Report) Read(int width, int height, byte[] red, byte[] green, byte[] blue, RasterReadOptions? options = null)
    {
        var reader = new RasterVectorReader(options ?? new RasterReadOptions());
        reader.Run(width, height, red, green, blue);
        return (reader._d, reader._r);
    }

    /// <summary>Returns the image size in pixels without vectorising it.</summary>
    public static (int Width, int Height) GetSize(string path)
    {
        using var s = File.OpenRead(path);
        var info = ImageInfo.FromStream(s);
        return info is { } i ? (i.Width, i.Height) : (0, 0);
    }

    // ---------------------------------------------------------------- pipeline

    private void Run(int srcW, int srcH, byte[] red, byte[] green, byte[] blue)
    {
        _srcW = srcW;
        _srcH = srcH;
        _sr = red; _sg = green; _sb = blue;
        _mmpp = _o.MmPerPixel > 0 ? _o.MmPerPixel
              : _o.PaperWidthMm > 0 ? _o.PaperWidthMm / srcW
              : 25.4 / 150;
        if (_o.MmPerPixel <= 0 && _o.PaperWidthMm <= 0)
            _r.Warnings.Add("Image size on paper unknown: assumed 150 dpi. Set the paper width for a correct scale.");
        _r.WidthPx = srcW;
        _r.HeightPx = srcH;
        _r.MmPerPixel = _mmpp;
        _r.PaperWidthMm = srcW * _mmpp;
        _r.PaperHeightMm = srcH * _mmpp;

        // Crop (paper mm, origin lower-left) -> source pixels.
        int x0 = 0, y0 = 0, x1 = srcW, y1 = srcH;
        var extent = new RectMm(0, 0, srcW * _mmpp, srcH * _mmpp);
        if (_o.CropMm is { IsEmpty: false } crop)
        {
            x0 = Math.Clamp((int)Math.Floor(crop.MinX / _mmpp), 0, srcW - 1);
            x1 = Math.Clamp((int)Math.Ceiling(crop.MaxX / _mmpp), x0 + 1, srcW);
            y0 = Math.Clamp((int)Math.Floor(srcH - crop.MaxY / _mmpp), 0, srcH - 1);
            y1 = Math.Clamp((int)Math.Ceiling(srcH - crop.MinY / _mmpp), y0 + 1, srcH);
            extent = new RectMm(x0 * _mmpp, (srcH - y1) * _mmpp, x1 * _mmpp, (srcH - y0) * _mmpp);
        }
        _ox = x0;
        _oy = y0;
        _d.Extent = extent;

        int cw = x1 - x0, ch = y1 - y0;
        var gray = new byte[cw * ch];
        for (var y = 0; y < ch; y++)
            for (var x = 0; x < cw; x++)
            {
                var i = (y + y0) * srcW + x + x0;
                gray[y * cw + x] = (byte)Math.Round(0.299 * red[i] + 0.587 * green[i] + 0.114 * blue[i]);
            }

        // Small images are up-scaled so that one-pixel lines get a measurable width and smooth skeletons.
        var maxSide = Math.Max(cw, ch);
        _u = maxSide < 1400 ? 3 : maxSide < 3000 ? 2 : 1;
        _r.Upscale = _u;
        _cg = gray; _cw = cw; _ch = ch;
        _gray = _u > 1 ? RasterOps.Upscale(gray, cw, ch, _u, out _w, out _h) : gray;
        if (_u == 1) { _w = cw; _h = ch; }

        // Ink = clearly darker than the local background. The background is the brightest value nearby,
        // so thin anti-aliased lines and lines drawn over grey fills are found as well.
        var inkT = _o.InkThreshold > 0 ? _o.InkThreshold : 110;
        _r.InkThreshold = inkT;
        _bg = RasterOps.RankFilter(_gray, _w, _h, 3 * _u, max: true);
        const int Contrast = 45;

        var ink = new Bitmap8(_w, _h);
        for (var y = 0; y < _h; y++)
            for (var x = 0; x < _w; x++)
            {
                var i = y * _w + x;
                var v = _gray[i];
                if (v < inkT || _bg[i] - v > Contrast) { ink.Data[i] = 1; continue; }
                if (v < 215)
                {
                    // Coloured strokes (e.g. blue membranes) are ink even when they are light.
                    var (r, g, b) = SrcColor(x, y);
                    var sat = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
                    if (sat > 90) ink.Data[i] = 1;
                }
            }

        if (_o.ReadFills) ReadGreyFills(ink);
        RemoveDotsAndText(ink);
        if (_o.ReadFills) ExtractSolids(ink);
        TraceLines(ink);
    }

    // ---------------------------------------------------------------- helpers

    private double PxMm => _mmpp / _u;  // paper mm per working pixel

    private Pt ToMm(double x, double y) =>
        new((_ox + x / _u) * _mmpp, (_srcH - (_oy + y / _u)) * _mmpp);

    private (byte R, byte G, byte B) SrcColor(int wx, int wy)
    {
        var sx = Math.Clamp(_ox + wx / _u, 0, _srcW - 1);
        var sy = Math.Clamp(_oy + wy / _u, 0, _srcH - 1);
        var i = sy * _srcW + sx;
        return (_sr[i], _sg[i], _sb[i]);
    }

    private static Rgb Quantize(double r, double g, double b)
    {
        static byte Q(double v, int step) => (byte)Math.Clamp(Math.Round(v / step) * step, 0, 255);
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        if (max - min < 40)
        {
            var l = (r + g + b) / 3;
            if (l < 90) return Rgb.Black;
            var q = Q(l, 16);
            return new Rgb(q, q, q);
        }
        return new Rgb(Q(r, 32), Q(g, 32), Q(b, 32));
    }

    // ---------------------------------------------------------------- grey fills

    private void ReadGreyFills(Bitmap8 ink)
    {
        // Grey fill = flat (low local contrast) areas darker than paper white.
        var r0 = (int)Math.Ceiling(1.5 * _u);
        var lo = RasterOps.RankFilter(_gray, _w, _h, r0, max: false);
        var hi = RasterOps.RankFilter(_gray, _w, _h, r0, max: true);
        var grey = new Bitmap8(_w, _h);
        for (var i = 0; i < grey.Data.Length; i++)
            grey.Data[i] = (byte)(_gray[i] <= 236 && hi[i] - lo[i] < 28 ? 1 : 0);

        // Bridge the lines that cross a grey area, then drop thin left-overs (halos, light text).
        grey = RasterOps.Close(grey, 3.0 * _u);
        grey = RasterOps.Open(grey, 2.0 * _u);

        var labels = RasterOps.Label(grey, out var comps);
        var minArea = _o.MinFillAreaMm2 / (PxMm * PxMm);
        foreach (var c in comps)
        {
            if (c.Area < minArea) continue;
            if (c.Area > 0.6 * _w * _h) { _r.Warnings.Add("A grey background covering most of the image was ignored."); continue; }

            double sr = 0, sg = 0, sb = 0;
            var n = 0;
            for (var y = c.MinY; y <= c.MaxY; y += 2)
                for (var x = c.MinX; x <= c.MaxX; x += 2)
                {
                    var i = y * _w + x;
                    if (labels[i] != c.Label || ink.Data[i] != 0) continue;
                    var (r, g, b) = SrcColor(x, y);
                    sr += r; sg += g; sb += b; n++;
                }
            if (n == 0) continue;
            var color = Quantize(sr / n, sg / n, sb / n);
            if (color.IsWhite) continue;

            var fill = new FillArea { Color = color, EvenOdd = true };
            foreach (var loop in RasterOps.TraceRegion(labels, _w, _h, c.Label, c))
            {
                var pts = Simplified(loop, closed: true);
                if (pts.Count >= 3) fill.Loops.Add(pts);
            }
            if (fill.Loops.Count == 0) continue;
            _d.Fills.Add(fill);
            _r.GreyRegions++;
        }
    }

    private List<Pt> Simplified(List<(int X, int Y)> loop, bool closed)
    {
        var pts = loop.Select(p => ((double)p.X, (double)p.Y)).ToList();
        var simple = closed ? RasterOps.SimplifyClosed(pts, 0.8 * _u) : RasterOps.Simplify(pts, 0.8 * _u);
        // Corner coordinates: pixel corner (x, y) is at x - 0.5 in centre coordinates.
        return simple.Select(p => ToMm(p.X - 0.5, p.Y - 0.5)).ToList();
    }

    // ---------------------------------------------------------------- dots and text

    private void RemoveDotsAndText(Bitmap8 ink)
    {
        var labels = RasterOps.Label(ink, out var comps);
        _labels = labels;
        var pxmm = PxMm;
        var dotMax = Math.Max(2.0 * _u, 0.45 / pxmm);
        var letterMinH = Math.Max(3.0 * _u, 0.9 / pxmm);
        var letterMaxH = 5.0 / pxmm;

        var removed = new bool[comps.Count + 1];
        var letters = new List<Component>();
        foreach (var c in comps)
        {
            if (c.W <= dotMax && c.H <= dotMax)
            {
                removed[c.Label] = true;
                _r.Dots++;
                continue;
            }
            // Letters, or whole words when the letters touch. Thin lines fail the height test, line
            // drawings fail the ink-density test.
            var fillRatio = c.Area / (double)(c.W * c.H);
            if (c.H >= letterMinH && c.H <= letterMaxH && fillRatio > 0.12 && fillRatio < 0.8 && !IsBar(c, labels))
                letters.Add(c);
            else if (c.W >= letterMinH && c.W <= letterMaxH && c.H > c.W && fillRatio > 0.12 && fillRatio < 0.8 && !IsBar(c, labels))
                letters.Add(c); // letter (or word) of vertical text
        }

        var boxes = new List<(int X0, int Y0, int X1, int Y1)>();
        if (_o.ReadText)
        {
            foreach (var line in GroupLetters(letters, vertical: false).Concat(GroupLetters(letters.Where(l => !l.Used).ToList(), vertical: true)))
            {
                foreach (var c in line.Members) removed[c.Label] = true;
                AddText(line, labels);
                boxes.Add((line.MinX, line.MinY, line.MaxX, line.MaxY));
            }
        }

        for (var i = 0; i < ink.Data.Length; i++)
            if (labels[i] != 0 && removed[labels[i]]) ink.Data[i] = 0;

        if (_o.ReadText && _o.TextRecognizer != null) AddPageOcrText(ink, boxes);

        // Boxes that swallowed a frame or a symbol give implausibly tall text: use the usual size instead.
        if (_d.Texts.Count >= 3)
        {
            var med = _d.Texts.Select(t => t.HeightMm).OrderBy(v => v).ElementAt(_d.Texts.Count / 2);
            foreach (var t in _d.Texts.Where(t => t.HeightMm > 1.6 * med))
            {
                t.HeightMm = med;
                t.FontSizeMm = med / 0.716;
            }
        }
    }

    /// <summary>
    /// Runs OCR over the whole crop and adds confident words that the shape-based detection missed,
    /// typically text that touches a frame or a leader line. Their pixels are removed from the ink.
    /// </summary>
    private void AddPageOcrText(Bitmap8 ink, List<(int X0, int Y0, int X1, int Y1)> known)
    {
        // Enlarge so that 2.5 mm text gets ~28 px capitals.
        var k = Math.Clamp(28.0 / (2.5 / _mmpp), 2.0, 5.0);
        k = Math.Max(1.5, Math.Min(k, Math.Sqrt(12e6 / ((double)_cw * _ch)))); // keep OCR time reasonable
        var page = ScaledSharpened(0, 0, _cw - 1, _ch - 1, k, vertical: false);
        IReadOnlyList<OcrWord> words;
        try { words = _o.TextRecognizer!.FindWords(page); }
        catch (Exception ex) { _r.Warnings.Add("Page OCR failed: " + ex.Message); return; }

        var letterMinH = Math.Max(3.0 * _u, 0.9 / PxMm);
        var letterMaxH = 6.0 / PxMm;
        var accepted = new List<(OcrWord Word, int X0, int Y0, int X1, int Y1)>();
        foreach (var w in words)
        {
            var t = w.Text.Trim();
            if (w.Confidence < 70 || t.Length < 2 || !t.Any(char.IsLetterOrDigit)) continue;
            if (t.Count(char.IsLetterOrDigit) < t.Length * 0.5) continue;
            // Page pixels -> working pixels (page has a 20 px white border).
            int x0 = (int)((w.X - 20) / k * _u), y0 = (int)((w.Y - 20) / k * _u);
            int x1 = (int)((w.X + w.W - 20) / k * _u), y1 = (int)((w.Y + w.H - 20) / k * _u);
            var h = y1 - y0;
            if (h < letterMinH || h > letterMaxH) continue;
            var cx = (x0 + x1) / 2;
            var cy = (y0 + y1) / 2;
            if (known.Any(b => cx >= b.X0 - 2 && cx <= b.X1 + 2 && cy >= b.Y0 - 2 && cy <= b.Y1 + 2)) continue;
            accepted.Add((w, x0, y0, x1, y1));
        }

        foreach (var line in accepted.GroupBy(a => a.Word.LineKey))
        {
            var items = line.OrderBy(a => a.X0).ToList();
            int x0 = items.Min(a => a.X0), y0 = items.Min(a => a.Y0), x1 = items.Max(a => a.X1), y1 = items.Max(a => a.Y1);
            var cap = items.Select(a => a.Y1 - a.Y0).OrderBy(v => v).First() * 0.85;
            AddTextItem(string.Join(" ", items.Select(a => a.Word.Text.Trim())), x0, y0, x1, y1, cap, vertical: false);
            _r.TextRecognized++;

            // Remove the glyph pixels, keeping a 1 px margin so frames touching the box survive.
            var m = _u;
            foreach (var a in items)
                for (var y = Math.Max(0, a.Y0 + m); y <= Math.Min(_h - 1, a.Y1 - m); y++)
                    for (var x = Math.Max(0, a.X0 + m); x <= Math.Min(_w - 1, a.X1 - m); x++)
                        ink.Data[y * _w + x] = 0;
        }
    }

    /// <summary>True for a component that is essentially one straight bar or an L/T of bars (not text).</summary>
    private bool IsBar(Component c, int[] labels)
    {
        // Count ink rows/columns that are almost full: bars have them, text does not.
        var longSide = Math.Max(c.W, c.H);
        if (longSide < 4 * Math.Min(c.W, c.H)) return false;
        var full = 0;
        if (c.W >= c.H)
        {
            for (var y = c.MinY; y <= c.MaxY; y++)
            {
                var run = 0;
                for (var x = c.MinX; x <= c.MaxX; x++) if (labels[y * _w + x] == c.Label) run++;
                if (run > 0.8 * c.W) full++;
            }
        }
        else
        {
            for (var x = c.MinX; x <= c.MaxX; x++)
            {
                var run = 0;
                for (var y = c.MinY; y <= c.MaxY; y++) if (labels[y * _w + x] == c.Label) run++;
                if (run > 0.8 * c.H) full++;
            }
        }
        return full > 0;
    }

    private int[] _labels = Array.Empty<int>();

    /// <summary>A word has many separate strokes along its middle line; a frame or outline has two.</summary>
    private bool LooksLikeWord(Component c, bool vertical)
    {
        int runs = 0, best = 0;
        var len = vertical ? c.H : c.W;
        var hgt = vertical ? c.W : c.H;
        foreach (var f in new[] { 0.35, 0.5, 0.65 })
        {
            runs = 0;
            var prev = false;
            for (var k = 0; k < len; k++)
            {
                int x = vertical ? c.MinX + (int)(f * c.W) : c.MinX + k;
                int y = vertical ? c.MinY + k : c.MinY + (int)(f * c.H);
                var on = _labels[y * _w + x] == c.Label;
                if (on && !prev) runs++;
                prev = on;
            }
            best = Math.Max(best, runs);
        }
        return best >= Math.Max(3, 0.9 * len / Math.Max(1, hgt));
    }

    private sealed class TextLine
    {
        public List<Component> Members { get; } = new();
        public bool Vertical { get; init; }
        public int MinX => Members.Min(m => m.MinX);
        public int MinY => Members.Min(m => m.MinY);
        public int MaxX => Members.Max(m => m.MaxX);
        public int MaxY => Members.Max(m => m.MaxY);
    }

    private List<TextLine> GroupLetters(List<Component> letters, bool vertical)
    {
        // "Along" is the reading direction, "across" the letter height.
        double Along0(Component c) => vertical ? c.MinY : c.MinX;
        double Along1(Component c) => vertical ? c.MaxY : c.MaxX;
        double AcrossC(Component c) => vertical ? c.CenterX : c.CenterY;
        double Hgt(Component c) => vertical ? c.W : c.H;

        var sorted = letters.OrderBy(Along0).ToList();
        var parent = Enumerable.Range(0, sorted.Count).ToArray();
        int Find(int i) { while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; } return i; }

        for (var i = 0; i < sorted.Count; i++)
        {
            var a = sorted[i];
            var ha = Hgt(a);
            for (var j = i + 1; j < sorted.Count; j++)
            {
                var b = sorted[j];
                var gap = Along0(b) - Along1(a);
                if (gap > 1.3 * ha) break;
                var hb = Hgt(b);
                var ratio = Math.Max(ha, hb) / Math.Max(1, Math.Min(ha, hb));
                if (ratio > 2.2) continue;
                if (Math.Abs(AcrossC(a) - AcrossC(b)) > 0.45 * Math.Max(ha, hb)) continue;
                if (gap < -0.3 * ha) continue; // overlapping along the line: not neighbours in a word
                parent[Find(i)] = Find(j);
            }
        }

        var groups = new Dictionary<int, TextLine>();
        for (var i = 0; i < sorted.Count; i++)
        {
            var root = Find(i);
            if (!groups.TryGetValue(root, out var g)) groups[root] = g = new TextLine { Vertical = vertical };
            g.Members.Add(sorted[i]);
        }

        var result = new List<TextLine>();
        foreach (var g in groups.Values)
        {
            var length = vertical ? g.MaxY - g.MinY + 1 : g.MaxX - g.MinX + 1;
            var height = vertical ? g.MaxX - g.MinX + 1 : g.MaxY - g.MinY + 1;
            if (length < 1.2 * height) continue;
            // Vertical text needs letters that are wider than tall-ish; reject columns of horizontal letters.
            // A single wide component (a word whose letters touch) is accepted on its own.
            if (g.Members.Count < 2 && (length < 2.5 * height || !LooksLikeWord(g.Members[0], vertical))) continue;
            foreach (var m in g.Members) m.Used = true;
            result.Add(g);
        }
        return result;
    }

    private void AddText(TextLine line, int[] labels)
    {
        _r.TextLines++;
        int x0 = line.MinX, y0 = line.MinY, x1 = line.MaxX, y1 = line.MaxY;
        var heights = line.Members.Select(m => line.Vertical ? m.W : m.H).OrderBy(v => v).ToList();
        var capPx = heights[(int)(heights.Count * 0.75)];
        var capMm = capPx * PxMm;

        string? text = null;
        if (_o.TextRecognizer != null)
        {
            var pad = Math.Max(2, capPx / 2);
            var crop = CropForOcr(x0 - pad, y0 - pad, x1 + pad, y1 + pad, line.Vertical, capPx);
            try { text = _o.TextRecognizer.Recognize(crop)?.Trim(); }
            catch (Exception ex) { _r.Warnings.Add("OCR failed: " + ex.Message); }
            if (!string.IsNullOrWhiteSpace(text)) _r.TextRecognized++;
        }

        AddTextItem(string.IsNullOrWhiteSpace(text) ? "?" : text!, x0, y0, x1, y1, capPx, line.Vertical);
    }

    private void AddTextItem(string text, int x0, int y0, int x1, int y1, double capPx, bool vertical)
    {
        var capMm = capPx * PxMm;
        // Baseline origin: bottom-left of the box for horizontal text; vertical text reads bottom-up.
        var origin = vertical ? ToMm(x1 + 0.5, y1 + 0.5) : ToMm(x0 - 0.5, y1 + 0.5);
        _d.Texts.Add(new TextItem
        {
            Text = text,
            Origin = origin,
            HeightMm = Math.Round(capMm, 2),
            FontSizeMm = capMm / 0.716,
            RotationDeg = vertical ? 90 : 0,
            FontName = "",
            Color = Rgb.Black,
        });
    }

    /// <summary>
    /// Cuts a text line out of the source-resolution image, rotated upright, enlarged with bicubic
    /// interpolation to ~36 px letters and sharpened: this is what OCR engines read best.
    /// </summary>
    private Bitmap8 CropForOcr(int x0, int y0, int x1, int y1, bool vertical, int capPx)
    {
        // Working pixels -> source pixels of the crop.
        double sx0 = Math.Max(0, x0 / (double)_u), sy0 = Math.Max(0, y0 / (double)_u);
        double sx1 = Math.Min(_cw - 1, x1 / (double)_u), sy1 = Math.Min(_ch - 1, y1 / (double)_u);
        var capSrc = Math.Max(1.0, capPx / (double)_u);
        var k = Math.Clamp(36.0 / capSrc, 2, 8);
        return ScaledSharpened(sx0, sy0, sx1, sy1, k, vertical);
    }

    /// <summary>Source-resolution area enlarged k times (bicubic), sharpened, with a 20 px white border.</summary>
    private Bitmap8 ScaledSharpened(double sx0, double sy0, double sx1, double sy1, double k, bool vertical)
    {
        double bw = sx1 - sx0 + 1, bh = sy1 - sy0 + 1;
        double ow = vertical ? bh : bw, oh = vertical ? bw : bh;
        int W = (int)Math.Ceiling(ow * k), H = (int)Math.Ceiling(oh * k);
        var big = new byte[W * H];
        for (var oy = 0; oy < H; oy++)
            for (var ox = 0; ox < W; ox++)
            {
                double u = (ox + 0.5) / k - 0.5, v = (oy + 0.5) / k - 0.5;
                // Vertical text reads bottom-up: rotate the crop 90° clockwise to make it horizontal.
                var sx = vertical ? sx0 + v : sx0 + u;
                var sy = vertical ? sy1 - u : sy0 + v;
                big[oy * W + ox] = Bicubic(sx, sy);
            }

        // Unsharp mask: out = v + 1.5 (v - blur).
        var r = (int)Math.Max(1, k / 2);
        var blur = BoxBlur(BoxBlur(big, W, H, r), W, H, r);
        var outImg = new Bitmap8(W + 40, H + 40);
        Array.Fill(outImg.Data, (byte)255);
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                var i = y * W + x;
                var v = big[i] + 1.5 * (big[i] - blur[i]);
                outImg[x + 20, y + 20] = (byte)Math.Clamp(Math.Round(v), 0, 255);
            }
        return outImg;
    }

    private byte Bicubic(double x, double y)
    {
        var xi = (int)Math.Floor(x);
        var yi = (int)Math.Floor(y);
        double fx = x - xi, fy = y - yi;
        static double W(double t)
        {
            t = Math.Abs(t);
            const double a = -0.5;
            return t <= 1 ? (a + 2) * t * t * t - (a + 3) * t * t + 1 : t < 2 ? a * t * t * t - 5 * a * t * t + 8 * a * t - 4 * a : 0;
        }
        double sum = 0;
        for (var m = -1; m <= 2; m++)
        {
            var wy = W(m - fy);
            var py = Math.Clamp(yi + m, 0, _ch - 1);
            for (var n = -1; n <= 2; n++)
            {
                var px = Math.Clamp(xi + n, 0, _cw - 1);
                sum += _cg[py * _cw + px] * W(n - fx) * wy;
            }
        }
        return (byte)Math.Clamp(Math.Round(sum), 0, 255);
    }

    private static byte[] BoxBlur(byte[] src, int w, int h, int r)
    {
        var tmp = new byte[src.Length];
        var dst = new byte[src.Length];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                int s = 0, n = 0;
                for (var k = Math.Max(0, x - r); k <= Math.Min(w - 1, x + r); k++) { s += src[y * w + k]; n++; }
                tmp[y * w + x] = (byte)(s / n);
            }
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                int s = 0, n = 0;
                for (var k = Math.Max(0, y - r); k <= Math.Min(h - 1, y + r); k++) { s += tmp[k * w + x]; n++; }
                dst[y * w + x] = (byte)(s / n);
            }
        return dst;
    }

    // ---------------------------------------------------------------- solids

    private void ExtractSolids(Bitmap8 ink)
    {
        var dt = RasterOps.DistanceTransform(ink);
        // A region counts as solid when it is clearly thicker than the thickest pen (about 1.2 mm on paper).
        var r = Math.Max(2.5 * _u, 0.6 / PxMm);
        var core = new Bitmap8(_w, _h);
        var any = false;
        for (var i = 0; i < dt.Length; i++)
            if (dt[i] > r) { core.Data[i] = 1; any = true; }
        if (!any) return;

        var solid = RasterOps.Dilate(core, r + 0.5);
        for (var i = 0; i < solid.Data.Length; i++) solid.Data[i] = (byte)(solid.Data[i] != 0 && ink.Data[i] != 0 ? 1 : 0);

        var labels = RasterOps.Label(solid, out var comps);
        var minArea = 0.5 / (PxMm * PxMm);
        foreach (var c in comps)
        {
            if (c.Area < minArea) continue;
            double sr = 0, sg = 0, sb = 0;
            var n = 0;
            for (var y = c.MinY; y <= c.MaxY; y += 2)
                for (var x = c.MinX; x <= c.MaxX; x += 2)
                {
                    if (labels[y * _w + x] != c.Label) continue;
                    var (cr, cg, cb) = SrcColor(x, y);
                    sr += cr; sg += cg; sb += cb; n++;
                }
            var fill = new FillArea { Color = n > 0 ? Quantize(sr / n, sg / n, sb / n) : Rgb.Black, EvenOdd = true };
            foreach (var loop in RasterOps.TraceRegion(labels, _w, _h, c.Label, c))
            {
                var pts = Simplified(loop, closed: true);
                if (pts.Count >= 3) fill.Loops.Add(pts);
            }
            if (fill.Loops.Count == 0) continue;
            _d.Fills.Add(fill);
            _r.SolidRegions++;
        }

        // Remove the solid areas (slightly grown, to drop their anti-aliased fringe) from the line ink.
        var grown = RasterOps.Dilate(solid, 1.0 * _u);
        for (var i = 0; i < ink.Data.Length; i++) if (grown.Data[i] != 0) ink.Data[i] = 0;
    }

    // ---------------------------------------------------------------- lines

    private sealed class Chain
    {
        public List<(int X, int Y)> Pixels { get; } = new();
        public bool StartFree { get; set; }
        public bool EndFree { get; set; }
        public double WidthPx { get; set; }
        public Rgb Color { get; set; }
    }

    private void TraceLines(Bitmap8 ink)
    {
        var dt = RasterOps.DistanceTransform(ink);
        var skel = RasterOps.Thin(ink);
        var chains = TraceSkeleton(skel);
        _r.SkeletonChains = chains.Count;

        // Width and colour of every chain.
        foreach (var c in chains)
        {
            var widths = c.Pixels.Select(p => (double)dt[p.Y * _w + p.X]).OrderBy(v => v).ToList();
            var med = widths[widths.Count / 2];
            c.WidthPx = Math.Max(1.0, 2 * med - 1);
            double sr = 0, sg = 0, sb = 0;
            foreach (var p in c.Pixels)
            {
                var (r, g, b) = SrcColor(p.X, p.Y);
                sr += r; sg += g; sb += b;
            }
            var n = c.Pixels.Count;
            c.Color = Quantize(sr / n, sg / n, sb / n);
            if (c.Color.IsGray && c.Color.R < 140) c.Color = Rgb.Black;
        }

        // Prune spurs: short chains with a free end (skeleton artefacts at corners and line ends).
        chains = chains.Where(c =>
        {
            var free = c.StartFree || c.EndFree;
            var len = c.Pixels.Count;
            if (c.StartFree && c.EndFree) return len * PxMm >= 0.4;          // isolated short pieces
            return !free || len > Math.Max(2.0 * _u, 1.2 * c.WidthPx);
        }).ToList();

        var classOf = WidthClasses(chains);
        var tol = Math.Max(1.0, 0.7 * _u);
        var curveId = 0;
        var segments = new List<Segment>();
        foreach (var c in chains)
        {
            var pts = c.Pixels.Select(p => ((double)p.X, (double)p.Y)).ToList();
            var simple = RasterOps.Simplify(pts, tol);
            if (simple.Count < 2) continue;

            // Skeletons stop half a line width short of free ends: extend them back.
            var half = c.WidthPx / 2;
            if (c.StartFree) simple[0] = Extend(simple[1], simple[0], half);
            if (c.EndFree) simple[^1] = Extend(simple[^2], simple[^1], half);

            var style = new StrokeStyle(NominalPens[classOf(c.WidthPx)], c.Color, null);
            var smooth = simple.Count >= 4 && IsSmoothCurve(simple);
            var id = smooth ? ++curveId : 0;
            for (var i = 0; i + 1 < simple.Count; i++)
            {
                var a = ToMm(simple[i].X, simple[i].Y);
                var b = ToMm(simple[i + 1].X, simple[i + 1].Y);
                if (a.DistanceTo(b) < 0.05) continue;
                segments.Add(new Segment(a, b, style) { CurveId = id });
            }
        }

        segments = RasterLineTidy.Run(segments, PxMm * _u);
        for (var i = 0; i < segments.Count; i++) segments[i].PathId = i + 1;
        _r.HatchCandidateGroups = RasterLineTidy.GroupHatchCandidates(segments, PxMm * _u);
        _d.Segments.AddRange(segments);
    }

    private static (double X, double Y) Extend((double X, double Y) from, (double X, double Y) to, double by)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-9) return to;
        return (to.X + dx / len * by, to.Y + dy / len * by);
    }

    private static bool IsSmoothCurve(List<(double X, double Y)> pts)
    {
        // A polyline whose consecutive directions all change by less than ~50° and that turns in total
        // by more than 60° is a curve (arc, loop of insulation symbol) rather than a corner sequence.
        double total = 0;
        for (var i = 1; i + 1 < pts.Count; i++)
        {
            var a1 = Math.Atan2(pts[i].Y - pts[i - 1].Y, pts[i].X - pts[i - 1].X);
            var a2 = Math.Atan2(pts[i + 1].Y - pts[i].Y, pts[i + 1].X - pts[i].X);
            var d = a2 - a1;
            while (d > Math.PI) d -= 2 * Math.PI;
            while (d < -Math.PI) d += 2 * Math.PI;
            if (Math.Abs(d) > 50 * Math.PI / 180) return false;
            total += Math.Abs(d);
        }
        return total > 60 * Math.PI / 180;
    }

    /// <summary>Groups line widths (working pixels) into up to four classes, thinnest first.</summary>
    private Func<double, int> WidthClasses(List<Chain> chains)
    {
        // Thresholds in source pixels: anti-aliased one-pixel lines measure 1-1.5 px, two-pixel lines ~2-2.5 px.
        var t = new[] { 1.75 * _u, 2.75 * _u, 4.0 * _u };
        return w => w < t[0] ? 0 : w < t[1] ? 1 : w < t[2] ? 2 : 3;
    }

    private List<Chain> TraceSkeleton(Bitmap8 skel)
    {
        int w = skel.Width, h = skel.Height;
        var d = skel.Data;
        var chains = new List<Chain>();
        int[] dx8 = { 1, 1, 0, -1, -1, -1, 0, 1 };
        int[] dy8 = { 0, 1, 1, 1, 0, -1, -1, -1 };

        int Degree(int x, int y)
        {
            var n = 0;
            for (var k = 0; k < 8; k++) if (skel.Get(x + dx8[k], y + dy8[k])) n++;
            return n;
        }

        var isNode = new bool[w * h];
        for (var y = 1; y < h - 1; y++)
            for (var x = 1; x < w - 1; x++)
                if (d[y * w + x] != 0 && Degree(x, y) != 2) isNode[y * w + x] = true;

        var visited = new bool[w * h];          // for non-node pixels
        var usedStart = new HashSet<long>();    // node -> first pixel pairs already traced

        Chain Walk(int sx, int sy, int nx, int ny)
        {
            var c = new Chain();
            c.Pixels.Add((sx, sy));
            c.StartFree = isNode[sy * w + sx] && Degree(sx, sy) <= 1;
            int px = sx, py = sy, cx = nx, cy = ny;
            while (true)
            {
                c.Pixels.Add((cx, cy));
                var ci = cy * w + cx;
                if (isNode[ci])
                {
                    c.EndFree = Degree(cx, cy) <= 1;
                    usedStart.Add(((long)ci << 32) | (uint)(py * w + px));
                    break;
                }
                visited[ci] = true;
                // Next pixel: a neighbour that is not the previous one; prefer nodes, then 4-neighbours.
                int bx = -1, by = -1, bestScore = int.MinValue;
                for (var k = 0; k < 8; k++)
                {
                    int qx = cx + dx8[k], qy = cy + dy8[k];
                    if (!skel.Get(qx, qy) || (qx == px && qy == py)) continue;
                    var qi = qy * w + qx;
                    if (!isNode[qi] && visited[qi]) continue;
                    if (c.Pixels.Count > 2 && qx == sx && qy == sy) { bx = qx; by = qy; bestScore = int.MaxValue; break; }
                    var score = (isNode[qi] ? 10 : 0) + (k % 2 == 0 ? 1 : 0);
                    if (score > bestScore) { bestScore = score; bx = qx; by = qy; }
                }
                if (bx < 0) { c.EndFree = true; break; }
                if (bx == sx && by == sy) { c.Pixels.Add((sx, sy)); break; }
                px = cx; py = cy; cx = bx; cy = by;
            }
            return c;
        }

        for (var y = 1; y < h - 1; y++)
            for (var x = 1; x < w - 1; x++)
            {
                var i = y * w + x;
                if (!isNode[i]) continue;
                if (Degree(x, y) == 0) continue; // isolated pixel
                for (var k = 0; k < 8; k++)
                {
                    int nx = x + dx8[k], ny = y + dy8[k];
                    if (!skel.Get(nx, ny)) continue;
                    var ni = ny * w + nx;
                    if (isNode[ni])
                    {
                        // Two adjacent node pixels: a one-step chain, recorded once.
                        if (ni < i) continue;
                        continue; // junction clusters are bridged later by the tidy step
                    }
                    if (visited[ni]) continue;
                    if (usedStart.Contains(((long)i << 32) | (uint)ni)) continue;
                    chains.Add(Walk(x, y, nx, ny));
                }
            }

        // Closed loops without any node.
        for (var y = 1; y < h - 1; y++)
            for (var x = 1; x < w - 1; x++)
            {
                var i = y * w + x;
                if (d[i] == 0 || isNode[i] || visited[i]) continue;
                visited[i] = true;
                // Walk from x,y to one of its neighbours.
                for (var k = 0; k < 8; k++)
                {
                    int nx = x + dx8[k], ny = y + dy8[k];
                    if (skel.Get(nx, ny) && !visited[ny * w + nx])
                    {
                        var c = Walk(x, y, nx, ny);
                        c.StartFree = c.EndFree = false;
                        chains.Add(c);
                        break;
                    }
                }
            }
        return chains;
    }
}


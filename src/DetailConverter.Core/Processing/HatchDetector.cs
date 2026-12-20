using DetailConverter.Core.Geometry;
using DetailConverter.Core.Model;

namespace DetailConverter.Core.Processing;

public sealed class HatchOptions
{
    /// <summary>Minimum share of a clip group's segments that must belong to regular families.</summary>
    public double MinCoverage { get; set; } = 0.85;

    /// <summary>Minimum number of distinct parallel lines for a single family to count as a hatch.</summary>
    public int MinLinesSingleFamily { get; set; } = 3;

    public double AngleToleranceDeg { get; set; } = 1.0;

    /// <summary>Relative tolerance on line spacing.</summary>
    public double SpacingTolerance { get; set; } = 0.12;

    /// <summary>Hatch families with a period above this (paper mm) are not treated as hatches.</summary>
    public double MaxPeriodMm { get; set; } = 15;

    /// <summary>Recognise long cross-hatched bands as insulation.</summary>
    public bool DetectInsulation { get; set; } = true;
    public double InsulationMinAspect { get; set; } = 2.5;
}

public sealed class HatchReport
{
    public int Groups { get; set; }
    public int Hatches { get; set; }
    public int InsulationBands { get; set; }
    public int SegmentsReplaced { get; set; }
    public Dictionary<string, int> Signatures { get; } = new();
}

/// <summary>
/// Finds hatches: CAD programs export a hatch as parallel lines already trimmed to the hatched area.
/// The lines of one stroke operation are grouped; when nearly all of them form regular families of parallel,
/// equally spaced lines, the group is replaced by one <see cref="HatchArea"/>; its boundary is rebuilt from the line ends.
/// </summary>
public static class HatchDetector
{
    public static HatchReport Run(DetailDrawing drawing, HatchOptions? options = null)
    {
        options ??= new HatchOptions();
        var report = new HatchReport();
        var replaced = new HashSet<Segment>();

        // One hatch is normally drawn by one stroke operation (many separate line pieces).
        var groups = drawing.Segments
            .Where(s => s.CurveId == 0)
            .GroupBy(s => s.PathId);

        foreach (var g in groups)
        {
            report.Groups++;
            var segs = g.ToList();
            if (segs.Count < 3) continue;

            var families = new List<(HatchFamily Family, List<Segment> Members)>();
            foreach (var cluster in ClusterByAngle(segs, options.AngleToleranceDeg))
            {
                var fam = TryFamily(cluster, options);
                if (fam != null) families.Add((fam, cluster));
            }
            if (families.Count == 0 || families.Count > 3) continue;

            // A single family needs a few lines; with two families (cross hatch) two lines each are enough.
            var distinctLines = families.Sum(f => DistinctOffsets(f.Members, f.Family.AngleDeg).Count);
            if (families.Count == 1 && distinctLines < options.MinLinesSingleFamily) continue;
            if (distinctLines < 3) continue;

            var members = families.SelectMany(f => f.Members).ToList();
            if (members.Count < options.MinCoverage * segs.Count) continue;

            var loops = HatchBoundary.FromFamilies(families.Select(f => (f.Family, f.Members)).ToList(), drawing.Extent, NonHatchCandidates(drawing, g.Key));
            if (loops.Count == 0) continue;

            var dominant = members.GroupBy(m => m.Style.Key).OrderByDescending(x => x.Count()).First().First().Style;
            var hatch = new HatchArea
            {
                ClipId = -1,
                Color = dominant.Color,
                LineWidthMm = dominant.WidthMm,
                SourceSegments = members.Count,
            };
            hatch.Loops.AddRange(loops);
            hatch.SourceLines.AddRange(members);
            hatch.Families.AddRange(families.Select(f => f.Family).OrderBy(f => f.AngleDeg));

            if (options.DetectInsulation) ClassifyInsulation(hatch, options);

            drawing.Hatches.Add(hatch);
            foreach (var m in members) replaced.Add(m);
            report.Hatches++;
            if (hatch.IsInsulationBand) report.InsulationBands++;
            report.Signatures[hatch.Signature] = report.Signatures.GetValueOrDefault(hatch.Signature) + 1;
        }

        if (replaced.Count > 0)
        {
            drawing.Segments.RemoveAll(replaced.Contains);
            report.SegmentsReplaced = replaced.Count;
        }
        return report;
    }

    private static List<Segment> NonHatchCandidates(DetailDrawing d, int pathId) =>
        d.Segments.Where(s => s.PathId != pathId).ToList();

    private static double AngleOf(Segment s)
    {
        var d = s.B - s.A;
        var a = Math.Atan2(d.Y, d.X) * 180 / Math.PI;
        if (a < 0) a += 180;
        if (a >= 180) a -= 180;
        return a;
    }

    private static IEnumerable<List<Segment>> ClusterByAngle(List<Segment> segs, double tol)
    {
        var sorted = segs.Select(s => (Angle: AngleOf(s), Seg: s)).OrderBy(x => x.Angle).ToList();
        var clusters = new List<List<(double Angle, Segment Seg)>>();
        foreach (var item in sorted)
        {
            if (clusters.Count > 0 && item.Angle - clusters[^1][^1].Angle <= tol) clusters[^1].Add(item);
            else clusters.Add(new() { item });
        }
        // 0° and 180° are the same direction.
        if (clusters.Count > 1 && clusters[0][0].Angle + 180 - clusters[^1][^1].Angle <= tol)
        {
            clusters[0].AddRange(clusters[^1]);
            clusters.RemoveAt(clusters.Count - 1);
        }
        return clusters.Select(c => c.Select(x => x.Seg).ToList());
    }

    private static double MeanAngle(List<Segment> segs)
    {
        // Average on the doubled angle so 179° and 1° average to 0°.
        double sx = 0, sy = 0;
        foreach (var s in segs)
        {
            var r = AngleOf(s) * Math.PI / 90;
            sx += Math.Cos(r) * s.Length;
            sy += Math.Sin(r) * s.Length;
        }
        var a = Math.Atan2(sy, sx) * 90 / Math.PI;
        if (a < 0) a += 180;
        return a;
    }

    internal static List<double> DistinctOffsets(List<Segment> segs, double angleDeg)
    {
        var r = angleDeg * Math.PI / 180;
        var n = new Pt(-Math.Sin(r), Math.Cos(r));
        var offsets = segs.Select(s => ((s.A + s.B) * 0.5).Dot(n)).OrderBy(o => o).ToList();
        var distinct = new List<double>();
        foreach (var o in offsets)
        {
            if (distinct.Count == 0 || o - distinct[^1] > 0.03) distinct.Add(o);
        }
        return distinct;
    }

    private static HatchFamily? TryFamily(List<Segment> cluster, HatchOptions options)
    {
        var angle = MeanAngle(cluster);
        var offsets = DistinctOffsets(cluster, angle);
        if (offsets.Count < 2) return null;
        var diffs = offsets.Zip(offsets.Skip(1), (a, b) => b - a).ToList();
        var rounded = Math.Round(angle, 1);
        if (Math.Abs(rounded - 180) < 0.05) rounded = 0;

        // Single spacing: every gap is a whole multiple of the spacing (lines can be missing where the
        // area has holes or narrow parts). Take the largest spacing that explains the gaps, so that a
        // few near-duplicate lines do not produce a tiny spacing.
        var spacing = BestSpacing(diffs, options.SpacingTolerance);
        if (spacing > 0.15 && spacing <= options.MaxPeriodMm)
            return new HatchFamily(rounded, Math.Round(spacing, 2), 1, 0, Math.Round(offsets[0], 3));

        // Paired lines: gaps alternate between a short and a long value.
        if (diffs.Count >= 3)
        {
            var pairs = diffs.Zip(diffs.Skip(1), (a, b) => a + b).ToList();
            var period = Median(pairs);
            if (period > 0.3 && period <= options.MaxPeriodMm)
            {
                var phases = offsets.Select(o => Mod(o - offsets[0], period)).ToList();
                var tol = Math.Max(0.05, options.SpacingTolerance * period / 2);
                var nearZero = phases.Where(p => p < tol || period - p < tol).ToList();
                var others = phases.Where(p => p >= tol && period - p >= tol).ToList();
                if (others.Count > 0 && nearZero.Count + others.Count == phases.Count)
                {
                    var inner = Median(others);
                    var spread = others.Max() - others.Min();
                    if (spread < 2 * tol && nearZero.Count >= 2 && others.Count >= 2)
                        return new HatchFamily(rounded, Math.Round(period, 2), 2, Math.Round(inner, 2), Math.Round(offsets[0], 3));
                }
            }
        }
        return null;
    }

    private static double BestSpacing(List<double> diffs, double tol)
    {
        var best = 0.0;
        foreach (var c in diffs.Where(d => d > 0.15).Select(d => Math.Round(d, 2)).Distinct().OrderByDescending(d => d))
        {
            var ones = diffs.Where(d => Math.Abs(d / c - 1) < tol).ToList();
            var multiples = diffs.Count(d =>
            {
                var r = d / c;
                var k = Math.Round(r);
                return k >= 1 && k <= 4 && Math.Abs(r - k) < tol;
            });
            if (multiples >= 0.9 * diffs.Count && ones.Count >= Math.Max(1, 0.6 * diffs.Count))
            {
                best = ones.Average();
                break;
            }
        }
        return best;
    }

    private static double Mod(double a, double m) => ((a % m) + m) % m;

    private static double Median(List<double> v)
    {
        var s = v.OrderBy(x => x).ToList();
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }

    /// <summary>Removes duplicate and collinear points.</summary>
    public static List<Pt> Simplify(List<Pt> loop, double tol = 0.01)
    {
        var pts = new List<Pt>();
        foreach (var p in loop)
            if (pts.Count == 0 || pts[^1].DistanceTo(p) > tol) pts.Add(p);
        if (pts.Count > 1 && pts[0].DistanceTo(pts[^1]) <= tol) pts.RemoveAt(pts.Count - 1);

        var changed = true;
        while (changed && pts.Count > 3)
        {
            changed = false;
            for (var i = 0; i < pts.Count && pts.Count > 3; i++)
            {
                var a = pts[(i - 1 + pts.Count) % pts.Count];
                var b = pts[i];
                var c = pts[(i + 1) % pts.Count];
                var ab = b - a;
                var ac = c - a;
                var len = ac.Length;
                if (len < 1e-9 || Math.Abs(ab.Cross(ac)) / len < tol)
                {
                    pts.RemoveAt(i);
                    changed = true;
                    i--;
                }
            }
        }
        return pts;
    }

    /// <summary>
    /// Marks long rectangular bands as insulation when their hatch is a cross hatch at about 45° to the
    /// band axis, or a single family of lines across the band (ladder-like insulation symbol).
    /// </summary>
    private static void ClassifyInsulation(HatchArea hatch, HatchOptions options)
    {
        if (hatch.Loops.Count != 1 || hatch.Families.Count is < 1 or > 2) return;
        // Very fine textures (e.g. inside window profiles) are not insulation symbols.
        // Cross hatches finer than 1 mm and line textures finer than 0.5 mm are profile textures.
        var minPeriod = hatch.Families.Count == 2 ? 1.0 : 0.5;
        if (hatch.Families.Any(f => f.PeriodMm < minPeriod)) return;
        var loop = hatch.Loops[0];
        if (loop.Count < 4) return;

        // Band axis from the longest edge; the outline must nearly fill its oriented bounding box
        // (small notches from neighbouring lines are tolerated).
        var longest = Enumerable.Range(0, loop.Count)
            .Select(i => loop[(i + 1) % loop.Count] - loop[i])
            .OrderByDescending(e => e.Length)
            .First();
        var u = longest * (1.0 / longest.Length);
        var n = new Pt(-u.Y, u.X);
        double uMin = loop.Min(p => p.Dot(u)), uMax = loop.Max(p => p.Dot(u));
        double nMin = loop.Min(p => p.Dot(n)), nMax = loop.Max(p => p.Dot(n));
        var length = uMax - uMin;
        var boxWidth = nMax - nMin;
        if (boxWidth < 1e-6) return;
        var area = Math.Abs(GeometryUtils.SignedArea(loop));
        if (area < 0.85 * length * boxWidth) return;

        var axis = Math.Atan2(u.Y, u.X) * 180 / Math.PI;
        double width, center;
        if (hatch.Families.Count == 2)
        {
            var a0 = hatch.Families[0].AngleDeg;
            var a1 = hatch.Families[1].AngleDeg;
            if (Math.Abs(Math.Abs(a1 - a0) - 90) > 10) return;
            var rel = Mod(a0 - axis, 90);
            if (Math.Abs(rel - 45) > 12) return;
            width = area / length;
            center = (nMin + nMax) / 2;
        }
        else
        {
            // Lines across the band (ladder-like insulation symbol): the lines give the exact width.
            var rel = Mod(hatch.Families[0].AngleDeg - axis, 180);
            if (Math.Abs(rel - 90) > 8) return;
            var lengths = hatch.SourceLines.Select(l => l.Length).ToList();
            width = Median(lengths);
            center = Median(hatch.SourceLines.Select(l => ((l.A + l.B) * 0.5).Dot(n)).ToList());
            if (hatch.Families[0].PeriodMm > width / 2) return;
        }
        if (length / width < options.InsulationMinAspect) return;

        hatch.IsInsulationBand = true;
        hatch.BandStart = u * uMin + n * center;
        hatch.BandEnd = u * uMax + n * center;
        hatch.BandWidthMm = Math.Round(width, 3);
    }

    private static Pt Mid(Pt a, Pt b) => (a + b) * 0.5;

    private static bool Perpendicular(Pt a, Pt b) =>
        a.Length > 1e-9 && b.Length > 1e-9 && Math.Abs(a.Dot(b)) / (a.Length * b.Length) < 0.05;
}

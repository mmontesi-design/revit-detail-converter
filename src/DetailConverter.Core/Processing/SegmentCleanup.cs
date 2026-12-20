using DetailConverter.Core.Model;

namespace DetailConverter.Core.Processing;

public sealed class CleanupOptions
{
    /// <summary>Segments shorter than this (paper mm) are dropped. Revit rejects very short curves anyway.</summary>
    public double MinLengthMm { get; set; } = 0.02;

    /// <summary>Collinear pieces closer than this are joined into one segment.</summary>
    public double JoinGapMm { get; set; } = 0.03;

    /// <summary>Detect lines that were exported as many short dashes and rebuild them as one dashed line.</summary>
    public bool DetectExplodedDashes { get; set; } = true;

    public double DashMinGapMm { get; set; } = 0.25;
    public double DashMaxGapMm { get; set; } = 6.0;
    public int DashMinPieces { get; set; } = 3;
}

public sealed class CleanupReport
{
    public int Input { get; set; }
    public int RemovedShort { get; set; }
    public int RemovedDuplicates { get; set; }
    public int MergedCollinear { get; set; }
    public int DashedLinesRebuilt { get; set; }
    public int Output { get; set; }
}

/// <summary>
/// Simplifies raw PDF segments: removes duplicates and tiny pieces, joins collinear pieces
/// and rebuilds dashed lines that the exporting CAD program split into individual dashes.
/// </summary>
public static class SegmentCleanup
{
    private const double AngleQuant = 0.05;   // degrees
    private const double OffsetQuant = 0.01;  // mm

    public static CleanupReport Run(DetailDrawing drawing, CleanupOptions? options = null)
    {
        options ??= new CleanupOptions();
        var report = new CleanupReport { Input = drawing.Segments.Count };

        var kept = new List<Segment>(drawing.Segments.Count);
        var seen = new HashSet<(long, long, long, long, string)>();
        foreach (var s in drawing.Segments)
        {
            if (s.Length < options.MinLengthMm) { report.RemovedShort++; continue; }
            var (a, b) = Canonical(s.A, s.B);
            var key = (Q(a.X), Q(a.Y), Q(b.X), Q(b.Y), s.Style.Key);
            if (!seen.Add(key)) { report.RemovedDuplicates++; continue; }
            kept.Add(s);
        }

        // Curves are kept as they are; only straight lines take part in collinear merging.
        var curves = kept.Where(s => s.CurveId != 0).ToList();
        var straight = kept.Where(s => s.CurveId == 0);

        var result = new List<Segment>(kept.Count);
        result.AddRange(curves);

        var groups = straight.GroupBy(s => LineKey(s));
        foreach (var g in groups)
        {
            var list = g.ToList();
            if (list.Count == 1) { result.Add(list[0]); continue; }
            result.AddRange(MergeGroup(list, options, report));
        }

        drawing.Segments.Clear();
        drawing.Segments.AddRange(result);
        report.Output = result.Count;
        return report;
    }

    private static long Q(double v) => (long)Math.Round(v / 0.005);

    private static (Pt, Pt) Canonical(Pt a, Pt b) =>
        (a.X < b.X || (Math.Abs(a.X - b.X) < 1e-9 && a.Y <= b.Y)) ? (a, b) : (b, a);

    /// <summary>Groups segments lying on the same infinite line with the same style and clip.</summary>
    private static (long Angle, long Offset, string Style, int Clip) LineKey(Segment s)
    {
        var (a, b) = Canonical(s.A, s.B);
        var d = b - a;
        var angle = Math.Atan2(d.Y, d.X) * 180 / Math.PI; // in (-90, 90]
        if (angle <= -90) angle += 180;
        if (angle > 90 - AngleQuant / 2) angle -= 180;
        var rad = angle * Math.PI / 180;
        // Signed distance of the line from the origin.
        var offset = -a.X * Math.Sin(rad) + a.Y * Math.Cos(rad);
        return ((long)Math.Round(angle / AngleQuant), (long)Math.Round(offset / OffsetQuant), s.Style.Key, s.ClipId);
    }

    private static IEnumerable<Segment> MergeGroup(List<Segment> list, CleanupOptions options, CleanupReport report)
    {
        var first = list[0];
        var dir = first.B - first.A;
        dir *= 1.0 / dir.Length;
        if (dir.X < 0 || (Math.Abs(dir.X) < 1e-9 && dir.Y < 0)) dir *= -1;
        var origin = first.A;

        var intervals = list
            .Select(s =>
            {
                var t0 = (s.A - origin).Dot(dir);
                var t1 = (s.B - origin).Dot(dir);
                return (Min: Math.Min(t0, t1), Max: Math.Max(t0, t1));
            })
            .OrderBy(i => i.Min)
            .ToList();

        // 1. Join overlapping / touching intervals.
        var merged = new List<(double Min, double Max)>();
        foreach (var iv in intervals)
        {
            if (merged.Count > 0 && iv.Min <= merged[^1].Max + options.JoinGapMm)
            {
                merged[^1] = (merged[^1].Min, Math.Max(merged[^1].Max, iv.Max));
                report.MergedCollinear++;
            }
            else
            {
                merged.Add(iv);
            }
        }

        // 2. Rebuild exploded dashed lines.
        var output = new List<(double Min, double Max, DashPattern? Dash)>();
        if (options.DetectExplodedDashes && first.Style.Dash == null && merged.Count >= options.DashMinPieces)
        {
            var i = 0;
            while (i < merged.Count)
            {
                var j = i;
                while (j + 1 < merged.Count)
                {
                    var gap = merged[j + 1].Min - merged[j].Max;
                    if (gap < options.DashMinGapMm || gap > options.DashMaxGapMm) break;
                    j++;
                }
                var count = j - i + 1;
                if (count >= options.DashMinPieces && IsRegular(merged, i, j, out var pattern) && IsPlausibleDash(pattern!, merged[j].Max - merged[i].Min))
                {
                    output.Add((merged[i].Min, merged[j].Max, pattern));
                    report.DashedLinesRebuilt++;
                }
                else
                {
                    for (var k = i; k <= j; k++) output.Add((merged[k].Min, merged[k].Max, null));
                }
                i = j + 1;
            }
        }
        else
        {
            output.AddRange(merged.Select(m => (m.Min, m.Max, (DashPattern?)null)));
        }

        foreach (var (min, max, dash) in output)
        {
            var style = dash == null ? first.Style : first.Style with { Dash = dash };
            yield return new Segment(origin + dir * min, origin + dir * max, style) { ClipId = first.ClipId, PathId = first.PathId };
        }
    }

    /// <summary>
    /// Checks that dashes and gaps repeat with a regular rhythm and returns the dash pattern.
    /// Handles simple dashes and dash-dot patterns (period of 2 pieces).
    /// </summary>
    private static bool IsRegular(List<(double Min, double Max)> m, int i, int j, out DashPattern? pattern)
    {
        pattern = null;
        // Ignore the first and last dash, which can be shortened by the line ends.
        var inner = Enumerable.Range(i, j - i + 1).ToList();
        var dashes = inner.Select(k => m[k].Max - m[k].Min).ToList();
        var gaps = Enumerable.Range(i, j - i).Select(k => m[k + 1].Min - m[k].Max).ToList();
        if (gaps.Count == 0) return false;

        var coreDashes = dashes.Count > 3 ? dashes.Skip(1).Take(dashes.Count - 2).ToList() : dashes;

        if (Cv(coreDashes) < 0.25 && Cv(gaps) < 0.25)
        {
            pattern = new DashPattern(new[] { Math.Round(Median(coreDashes), 2), Math.Round(Median(gaps), 2) });
            return true;
        }

        // Dash-dot: alternating long and short dashes.
        if (coreDashes.Count >= 4)
        {
            var even = coreDashes.Where((_, k) => k % 2 == 0).ToList();
            var odd = coreDashes.Where((_, k) => k % 2 == 1).ToList();
            if (Cv(even) < 0.25 && Cv(odd) < 0.25 && Cv(gaps) < 0.3)
            {
                var longD = Math.Max(Median(even), Median(odd));
                var shortD = Math.Min(Median(even), Median(odd));
                var g = Math.Round(Median(gaps), 2);
                pattern = new DashPattern(new[] { Math.Round(longD, 2), g, Math.Round(shortD, 2), g });
                return true;
            }
        }
        return false;
    }

    /// <summary>Rejects tiny rhythms (hatch stubs, zig-zags) that are not real dashed lines.</summary>
    private static bool IsPlausibleDash(DashPattern p, double totalLength)
    {
        var period = p.Lengths.Sum();
        return p.Lengths[0] >= 0.3 && period >= 0.8 && totalLength >= 3 * period;
    }

    private static double Median(List<double> v)
    {
        var s = v.OrderBy(x => x).ToList();
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }

    private static double Cv(List<double> v)
    {
        if (v.Count < 2) return 0;
        var mean = v.Average();
        if (mean < 1e-9) return double.MaxValue;
        var sd = Math.Sqrt(v.Sum(x => (x - mean) * (x - mean)) / v.Count);
        return sd / mean;
    }
}

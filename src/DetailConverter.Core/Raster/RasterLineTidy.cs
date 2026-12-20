using DetailConverter.Core.Model;

namespace DetailConverter.Core.Raster;

/// <summary>
/// Straightens the noisy segments that come out of a skeleton: snaps near-orthogonal lines, puts the
/// pieces of one line on exactly the same axis and joins them, and groups parallel hatch lines so that the
/// shared hatch detector can treat each group like one PDF stroke operation.
/// </summary>
public static class RasterLineTidy
{
    private const double SnapDeg = 2.0;
    private const double AngleTolDeg = 1.5;

    /// <param name="srcPxMm">Paper mm per source pixel (the noise level of the coordinates).</param>
    public static List<Segment> Run(List<Segment> segments, double srcPxMm)
    {
        var curves = segments.Where(s => s.CurveId != 0).ToList();
        var straight = segments.Where(s => s.CurveId == 0).Select(Snap).ToList();

        var offTol = Math.Max(0.75 * srcPxMm, 0.05);
        var joinGap = Math.Max(1.6 * srcPxMm, 0.15);

        var result = new List<Segment>(segments.Count);
        result.AddRange(curves);

        foreach (var styleGroup in straight.GroupBy(s => s.Style.Key))
        {
            var items = styleGroup.Select(s => (Seg: s, Angle: AngleOf(s))).OrderBy(t => t.Angle).ToList();
            // Angle clusters (the range wraps at 180°: treat 179.x like -0.x by snapping above first).
            var i = 0;
            while (i < items.Count)
            {
                var j = i;
                while (j + 1 < items.Count && items[j + 1].Angle - items[j].Angle < AngleTolDeg) j++;
                var cluster = items.GetRange(i, j - i + 1);
                i = j + 1;
                result.AddRange(MergeAngleCluster(cluster.Select(c => c.Seg).ToList(), offTol, joinGap));
            }
        }
        return result;
    }

    private static Segment Snap(Segment s)
    {
        var d = s.B - s.A;
        var ang = Math.Atan2(d.Y, d.X) * 180 / Math.PI;
        var m = new Pt((s.A.X + s.B.X) / 2, (s.A.Y + s.B.Y) / 2);
        var half = s.Length / 2;
        foreach (var target in new[] { -180.0, -90.0, 0.0, 90.0, 180.0 })
        {
            if (Math.Abs(ang - target) > SnapDeg) continue;
            if (target is 0 or 180 or -180)
                return new Segment(new Pt(m.X - half, m.Y), new Pt(m.X + half, m.Y), s.Style) { CurveId = s.CurveId };
            return new Segment(new Pt(m.X, m.Y - half), new Pt(m.X, m.Y + half), s.Style) { CurveId = s.CurveId };
        }
        return s;
    }

    /// <summary>Direction in [0, 180) degrees.</summary>
    public static double AngleOf(Segment s)
    {
        var d = s.B - s.A;
        var a = Math.Atan2(d.Y, d.X) * 180 / Math.PI;
        if (a < 0) a += 180;
        if (a >= 179.95) a -= 180;
        return Math.Max(0, a);
    }

    private static IEnumerable<Segment> MergeAngleCluster(List<Segment> segs, double offTol, double joinGap)
    {
        // Weighted mean direction.
        double sx = 0, sy = 0;
        foreach (var s in segs)
        {
            var a = AngleOf(s) * Math.PI / 90; // doubled angle averages directions without sign problems
            sx += Math.Cos(a) * s.Length;
            sy += Math.Sin(a) * s.Length;
        }
        var mean = Math.Atan2(sy, sx) / 2;
        // Keep exact orthogonal directions exact.
        if (segs.All(s => Math.Abs(s.A.Y - s.B.Y) < 1e-9)) mean = 0;
        else if (segs.All(s => Math.Abs(s.A.X - s.B.X) < 1e-9)) mean = Math.PI / 2;
        var dir = new Pt(Math.Cos(mean), Math.Sin(mean));
        var nrm = new Pt(-dir.Y, dir.X);

        var items = segs
            .Select(s =>
            {
                var off = (s.A.Dot(nrm) + s.B.Dot(nrm)) / 2;
                var t0 = s.A.Dot(dir);
                var t1 = s.B.Dot(dir);
                return (Seg: s, Off: off, Min: Math.Min(t0, t1), Max: Math.Max(t0, t1));
            })
            .OrderBy(t => t.Off)
            .ToList();

        var i = 0;
        while (i < items.Count)
        {
            var j = i;
            while (j + 1 < items.Count && items[j + 1].Off - items[j].Off < offTol) j++;
            var line = items.GetRange(i, j - i + 1);
            i = j + 1;

            var off = line.Sum(t => t.Off * (t.Max - t.Min + 1e-6)) / line.Sum(t => t.Max - t.Min + 1e-6);
            var style = line[0].Seg.Style;
            var intervals = line.Select(t => (t.Min, t.Max)).OrderBy(t => t.Min).ToList();
            var merged = new List<(double Min, double Max)>();
            foreach (var iv in intervals)
            {
                if (merged.Count > 0 && iv.Min <= merged[^1].Max + joinGap)
                    merged[^1] = (merged[^1].Min, Math.Max(merged[^1].Max, iv.Max));
                else
                    merged.Add(iv);
            }
            foreach (var (min, max) in merged)
            {
                if (max - min < 0.05) continue;
                yield return new Segment(dir * min + nrm * off, dir * max + nrm * off, style);
            }
        }
    }

    /// <summary>
    /// Gives parallel, regularly repeated lines a shared <see cref="Segment.PathId"/> so that the hatch
    /// detector examines them together. Crossing groups that cover the same area are joined too
    /// (cross hatches). Returns the number of groups with at least three lines.
    /// </summary>
    public static int GroupHatchCandidates(List<Segment> segs, double srcPxMm, double maxSpacingMm = 8)
    {
        var straight = segs.Where(s => s.CurveId == 0).ToList();
        var n = straight.Count;
        var parent = Enumerable.Range(0, n).ToArray();
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
        void Union(int a, int b) { a = Find(a); b = Find(b); if (a != b) parent[a] = b; }

        var angle = straight.Select(AngleOf).ToArray();
        var cell = Math.Max(maxSpacingMm, 1);
        var grid = new Dictionary<(int, int), List<int>>();
        for (var k = 0; k < n; k++)
        {
            var m = Mid(straight[k]);
            var key = ((int)Math.Floor(m.X / cell), (int)Math.Floor(m.Y / cell));
            if (!grid.TryGetValue(key, out var l)) grid[key] = l = new List<int>();
            l.Add(k);
        }

        var minSpacing = Math.Max(2 * srcPxMm, 0.3);
        for (var k = 0; k < n; k++)
        {
            var s = straight[k];
            var m = Mid(s);
            var len = s.Length;
            var reach = (int)Math.Ceiling((len / 2 + maxSpacingMm) / cell);
            var gx = (int)Math.Floor(m.X / cell);
            var gy = (int)Math.Floor(m.Y / cell);
            var dir = (s.B - s.A) * (1 / len);
            var nrm = new Pt(-dir.Y, dir.X);
            for (var ix = gx - reach; ix <= gx + reach; ix++)
                for (var iy = gy - reach; iy <= gy + reach; iy++)
                {
                    if (!grid.TryGetValue((ix, iy), out var list)) continue;
                    foreach (var q in list)
                    {
                        if (q <= k) continue;
                        var o = straight[q];
                        if (o.Style.Key != s.Style.Key) continue;
                        var da = Math.Abs(angle[k] - angle[q]);
                        da = Math.Min(da, 180 - da);
                        if (da > 3) continue;
                        var dist = Math.Abs((Mid(o) - s.A).Dot(nrm));
                        if (dist < minSpacing || dist > maxSpacingMm) continue;
                        // Projections must overlap.
                        double a0 = 0, a1 = len;
                        var b0 = (o.A - s.A).Dot(dir);
                        var b1 = (o.B - s.A).Dot(dir);
                        if (b0 > b1) (b0, b1) = (b1, b0);
                        var overlap = Math.Min(a1, b1) - Math.Max(a0, b0);
                        if (overlap < 0.3 * Math.Min(len, o.Length)) continue;
                        Union(k, q);
                    }
                }
        }

        // Collect groups and join crossing groups over the same area.
        var groups = new Dictionary<int, List<int>>();
        for (var k = 0; k < n; k++)
        {
            var r = Find(k);
            if (!groups.TryGetValue(r, out var l)) groups[r] = l = new List<int>();
            l.Add(k);
        }
        var big = groups.Values.Where(g => g.Count >= 3).ToList();
        var boxes = big.Select(g => RectMm.FromPoints(g.SelectMany(k => new[] { straight[k].A, straight[k].B }))).ToList();
        var angles = big.Select(g => angle[g[0]]).ToList();
        for (var a = 0; a < big.Count; a++)
            for (var b = a + 1; b < big.Count; b++)
            {
                var da = Math.Abs(angles[a] - angles[b]);
                da = Math.Min(da, 180 - da);
                if (da < 20) continue;
                if (straight[big[a][0]].Style.Key != straight[big[b][0]].Style.Key) continue;
                var inter = Intersect(boxes[a], boxes[b]);
                if (inter.IsEmpty) continue;
                var area = inter.Width * inter.Height;
                var smaller = Math.Min(boxes[a].Width * boxes[a].Height, boxes[b].Width * boxes[b].Height);
                if (smaller > 0 && area > 0.6 * smaller) Union(big[a][0], big[b][0]);
            }

        var pathOf = new Dictionary<int, int>();
        var next = segs.Count == 0 ? 1 : segs.Max(s => s.PathId) + 1;
        for (var k = 0; k < n; k++)
        {
            var r = Find(k);
            if (!pathOf.TryGetValue(r, out var pid)) pathOf[r] = pid = next++;
            straight[k].PathId = pid;
        }
        return big.Select(g => Find(g[0])).Distinct().Count();
    }

    private static Pt Mid(Segment s) => new((s.A.X + s.B.X) / 2, (s.A.Y + s.B.Y) / 2);

    private static RectMm Intersect(RectMm a, RectMm b) =>
        new(Math.Max(a.MinX, b.MinX), Math.Max(a.MinY, b.MinY), Math.Min(a.MaxX, b.MaxX), Math.Min(a.MaxY, b.MaxY));
}

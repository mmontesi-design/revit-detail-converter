using Clipper2Lib;
using DetailConverter.Core.Geometry;
using DetailConverter.Core.Model;

namespace DetailConverter.Core.Processing;

/// <summary>
/// Rebuilds the outline of a hatched area from its trimmed hatch lines.
/// The ends of the lines lie on the boundary, so the quadrilaterals between consecutive parallel lines
/// cover the area exactly along oblique edges; the outermost lines are extended by half a spacing.
/// The union of all quadrilaterals (of all families) is the area.
/// </summary>
public static class HatchBoundary
{
    /// <param name="others">The remaining (non-hatch) segments, used to find the contour lines that run
    /// parallel to a single-family hatch, so its outer edge can be placed on them.</param>
    public static List<List<Pt>> FromFamilies(List<(HatchFamily Family, List<Segment> Members)> families, RectMm extent, IReadOnlyList<Segment>? others = null)
    {
        var pieces = new PathsD();
        // With two or more crossing families, each family's lines end on the edges that are parallel to
        // the other family, so no extension is needed.
        var extend = families.Count == 1;
        foreach (var (family, members) in families)
            AddFamilyPieces(family, members, pieces, extend, others);
        if (pieces.Count == 0) return new();

        var union = Clipper.Union(pieces, FillRule.NonZero);
        // Close tiny slivers between neighbouring pieces, then simplify the outline.
        union = Clipper.InflatePaths(union, 0.02, JoinType.Miter, EndType.Polygon);
        union = Clipper.InflatePaths(union, -0.02, JoinType.Miter, EndType.Polygon);
        union = Clipper.SimplifyPaths(union, 0.03);

        // Snap the outline to the contour lines drawn around the hatch.
        if (others != null) union = SnapToContours(union, others, maxPeriodOf(families));

        // Drop small holes left between pattern elements.
        var maxPeriod = families.Max(f => f.Family.PeriodMm);
        var outerSign = union.Count > 0 ? Math.Sign(union.OrderByDescending(p => Math.Abs(Clipper.Area(p))).First() is var big ? Clipper.Area(big) : 1) : 1;
        union = new PathsD(union.Where(p => Math.Sign(Clipper.Area(p)) == outerSign || Math.Abs(Clipper.Area(p)) > 3 * maxPeriod * maxPeriod));

        var result = new List<List<Pt>>();
        foreach (var path in union)
        {
            var loop = path.Select(p => new Pt(p.x, p.y)).ToList();
            if (!extent.ContainsRect(RectMm.FromPoints(loop))) loop = GeometryUtils.ClipLoopToRect(loop, extent);
            loop = HatchDetector.Simplify(loop);
            if (loop.Count >= 3 && Math.Abs(GeometryUtils.SignedArea(loop)) > 0.05) result.Add(loop);
        }
        return result;
    }

    private static void AddFamilyPieces(HatchFamily family, List<Segment> members, PathsD pieces, bool extend, IReadOnlyList<Segment>? others)
    {
        var r = family.AngleDeg * Math.PI / 180;
        var u = new Pt(Math.Cos(r), Math.Sin(r));
        var n = new Pt(-Math.Sin(r), Math.Cos(r));

        // Each member as an interval [t0, t1] along u, at offset o along n.
        var lines = members
            .Select(s =>
            {
                var o = ((s.A + s.B) * 0.5).Dot(n);
                var t0 = s.A.Dot(u);
                var t1 = s.B.Dot(u);
                return (O: o, T0: Math.Min(t0, t1), T1: Math.Max(t0, t1));
            })
            .OrderBy(l => l.O)
            .ToList();

        // Rows of lines with the same offset (a line can be broken into pieces by holes).
        var rows = new List<List<(double O, double T0, double T1)>>();
        foreach (var l in lines)
        {
            if (rows.Count > 0 && l.O - rows[^1][0].O < 0.03) rows[^1].Add(l);
            else rows.Add(new() { l });
        }

        // Patterns such as brick hatches have regular breaks in their lines: close breaks shorter than
        // a couple of periods so they do not become holes in the area.
        var bridge = 5.0 * family.PeriodMm;
        for (var k = 0; k < rows.Count; k++)
        {
            var sorted = rows[k].OrderBy(x => x.T0).ToList();
            var merged = new List<(double O, double T0, double T1)>();
            foreach (var x in sorted)
            {
                if (merged.Count > 0 && x.T0 - merged[^1].T1 <= bridge)
                    merged[^1] = (merged[^1].O, merged[^1].T0, Math.Max(merged[^1].T1, x.T1));
                else
                    merged.Add(x);
            }
            rows[k] = merged;
        }

        // Spacing between neighbouring rows (paired-line hatches alternate inner gap and the rest).
        var maxGap = family.LinesPerPeriod == 1 ? family.PeriodMm : family.PeriodMm - family.InnerGapMm;
        maxGap = Math.Max(maxGap, family.InnerGapMm) * 1.15;
        var half = (family.LinesPerPeriod == 1 ? family.PeriodMm : Math.Max(family.InnerGapMm, family.PeriodMm - family.InnerGapMm)) / 2;

        PointD P(double t, double o)
        {
            var p = u * t + n * o;
            return new PointD(p.X, p.Y);
        }

        for (var k = 0; k < rows.Count; k++)
        {
            var hasBelow = k > 0 && rows[k][0].O - rows[k - 1][0].O <= maxGap;
            var hasAbove = k + 1 < rows.Count && rows[k + 1][0].O - rows[k][0].O <= maxGap;

            foreach (var a in rows[k])
            {
                if (hasAbove)
                {
                    foreach (var b in rows[k + 1])
                    {
                        if (b.T1 < a.T0 - 0.01 || b.T0 > a.T1 + 0.01) continue;
                        pieces.Add(new PathD { P(a.T0, a.O), P(a.T1, a.O), P(b.T1, b.O), P(b.T0, b.O) });
                    }
                }

                // Outermost lines (or lines with no overlapping neighbour) get half a spacing of area.
                var coveredAbove = hasAbove && rows[k + 1].Any(b => !(b.T1 < a.T0 - 0.01 || b.T0 > a.T1 + 0.01));
                var coveredBelow = hasBelow && rows[k - 1].Any(b => !(b.T1 < a.T0 - 0.01 || b.T0 > a.T1 + 0.01));
                if (!extend) continue;
                if (!coveredAbove)
                {
                    var d = ContourDistance(a, +1, u, n, family.AngleDeg, others, family.PeriodMm) ?? half;
                    pieces.Add(new PathD { P(a.T0, a.O), P(a.T1, a.O), P(a.T1, a.O + d), P(a.T0, a.O + d) });
                }
                if (!coveredBelow)
                {
                    var d = ContourDistance(a, -1, u, n, family.AngleDeg, others, family.PeriodMm) ?? half;
                    pieces.Add(new PathD { P(a.T0, a.O - d), P(a.T1, a.O - d), P(a.T1, a.O), P(a.T0, a.O) });
                }
            }
        }
    }

    private static double maxPeriodOf(List<(HatchFamily Family, List<Segment> Members)> families) =>
        families.Max(f => f.Family.PeriodMm);

    /// <summary>
    /// The contour lines around a hatch split the plane into faces. The faces that are mostly covered by
    /// the approximate area are the real hatched area, with edges exactly on the contour lines.
    /// </summary>
    private static PathsD SnapToContours(PathsD approx, IReadOnlyList<Segment> others, double period)
    {
        var bounds = Clipper.GetBounds(approx);
        var margin = period * 1.5 + 0.5;
        var box = new RectMm(bounds.left - margin, bounds.top - margin, bounds.right + margin, bounds.bottom + margin);

        var near = others.Where(s => box.Intersects(RectMm.FromPoints(new[] { s.A, s.B }))).ToList();
        if (near.Count == 0) return approx;
        var walls = new PathsD();
        foreach (var (a, b) in BridgeDashes(near, 3.5))
            walls.Add(new PathD { new PointD(a.X, a.Y), new PointD(b.X, b.Y) });

        var wallArea = Clipper.InflatePaths(walls, 0.02, JoinType.Square, EndType.Square);
        var rect = new PathsD { new PathD { new(box.MinX, box.MinY), new(box.MaxX, box.MinY), new(box.MaxX, box.MaxY), new(box.MinX, box.MaxY) } };

        // Holes in faces are returned as separate paths; rebuild face polygons with a PolyTree.
        var tree = new PolyTreeD();
        var clipper = new ClipperD();
        clipper.AddSubject(rect);
        clipper.AddClip(wallArea);
        clipper.Execute(ClipType.Difference, FillRule.NonZero, tree);

        var selected = new PathsD();
        var approxArea = Math.Abs(Clipper.Area(approx));
        void Visit(PolyPathD node)
        {
            for (var i = 0; i < node.Count; i++)
            {
                var child = (PolyPathD)node[i];
                if (!child.IsHole && child.Polygon != null)
                {
                    var face = new PathsD { child.Polygon };
                    for (var j = 0; j < child.Count; j++)
                        if (((PolyPathD)child[j]).Polygon is { } hole) face.Add(hole);
                    var faceArea = Math.Abs(Clipper.Area(face));
                    if (faceArea > 1e-6)
                    {
                        var overlap = Math.Abs(Clipper.Area(Clipper.Intersect(face, approx, FillRule.NonZero)));
                        // Skip the outer face that runs along the margin of the search box.
                        var touchesBox = TouchesBox(child.Polygon, box);
                        if (overlap / faceArea > 0.3 && !(touchesBox && faceArea > 2 * approxArea))
                            selected.AddRange(face);
                    }
                }
                Visit(child);
            }
        }
        Visit(tree);
        if (selected.Count == 0) return approx;

        var snapped = Clipper.Union(selected, FillRule.NonZero);
        // Faces that leak through gaps in the contour are limited to the neighbourhood of the hatch.
        var limit = Clipper.InflatePaths(approx, period * 0.75, JoinType.Miter, EndType.Polygon);
        snapped = Clipper.Intersect(snapped, limit, FillRule.NonZero);
        // Close the thin gaps left by the contour lines between neighbouring faces.
        snapped = Clipper.InflatePaths(snapped, 0.03, JoinType.Miter, EndType.Polygon);
        snapped = Clipper.InflatePaths(snapped, -0.03, JoinType.Miter, EndType.Polygon);
        return Clipper.SimplifyPaths(snapped, 0.05);
    }

    /// <summary>
    /// Joins collinear pieces with small gaps, so dashed contour lines (cut lines) close the area.
    /// </summary>
    private static IEnumerable<(Pt, Pt)> BridgeDashes(List<Segment> segs, double maxGap)
    {
        var groups = segs.GroupBy(s =>
        {
            var d = s.B - s.A;
            var ang = Math.Atan2(d.Y, d.X) * 180 / Math.PI;
            if (ang < 0) ang += 180;
            if (ang >= 179.95) ang -= 180;
            var r = ang * Math.PI / 180;
            var off = -s.A.X * Math.Sin(r) + s.A.Y * Math.Cos(r);
            return (Math.Round(ang / 0.1), Math.Round(off / 0.02));
        });
        foreach (var g in groups)
        {
            var first = g.First();
            var dir = first.B - first.A;
            dir *= 1.0 / dir.Length;
            var origin = first.A;
            var iv = g.Select(s =>
            {
                var t0 = (s.A - origin).Dot(dir);
                var t1 = (s.B - origin).Dot(dir);
                return (Min: Math.Min(t0, t1), Max: Math.Max(t0, t1));
            }).OrderBy(x => x.Min).ToList();
            var cur = iv[0];
            foreach (var x in iv.Skip(1))
            {
                if (x.Min - cur.Max <= maxGap) cur = (cur.Min, Math.Max(cur.Max, x.Max));
                else { yield return (origin + dir * cur.Min, origin + dir * cur.Max); cur = x; }
            }
            yield return (origin + dir * cur.Min, origin + dir * cur.Max);
        }
    }

    private static bool TouchesBox(PathD p, RectMm box) =>
        p.Any(q => Math.Abs(q.x - box.MinX) < 1e-6 || Math.Abs(q.x - box.MaxX) < 1e-6 || Math.Abs(q.y - box.MinY) < 1e-6 || Math.Abs(q.y - box.MaxY) < 1e-6);

    /// <summary>
    /// Distance from an outermost hatch line to the nearest parallel contour line on the given side,
    /// within one hatch period, or null when there is none.
    /// </summary>
    private static double? ContourDistance((double O, double T0, double T1) line, int side, Pt u, Pt n, double angleDeg,
        IReadOnlyList<Segment>? others, double period)
    {
        if (others == null) return null;
        double? best = null;
        foreach (var s in others)
        {
            var d = s.B - s.A;
            if (d.Length < 0.2) continue;
            var a = Math.Atan2(d.Y, d.X) * 180 / Math.PI;
            var diff = Math.Abs(((a - angleDeg) % 180 + 180) % 180);
            if (diff > 1 && diff < 179) continue;
            var o = ((s.A + s.B) * 0.5).Dot(n);
            var dist = (o - line.O) * side;
            if (dist <= 0.01 || dist > period * 1.05) continue;
            var t0 = Math.Min(s.A.Dot(u), s.B.Dot(u));
            var t1 = Math.Max(s.A.Dot(u), s.B.Dot(u));
            var overlap = Math.Min(t1, line.T1) - Math.Max(t0, line.T0);
            if (overlap < 0.5 * (line.T1 - line.T0)) continue;
            if (best == null || dist < best) best = dist;
        }
        return best;
    }
}

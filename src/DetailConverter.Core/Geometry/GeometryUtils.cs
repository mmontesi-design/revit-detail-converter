using DetailConverter.Core.Model;

namespace DetailConverter.Core.Geometry;

public static class GeometryUtils
{
    /// <summary>Even-odd point in polygon test over all loops.</summary>
    public static bool IsInside(Pt p, IReadOnlyList<List<Pt>> loops)
    {
        var inside = false;
        foreach (var loop in loops)
        {
            var n = loop.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                var pi = loop[i];
                var pj = loop[j];
                if ((pi.Y > p.Y) != (pj.Y > p.Y) &&
                    p.X < (pj.X - pi.X) * (p.Y - pi.Y) / (pj.Y - pi.Y) + pi.X)
                {
                    inside = !inside;
                }
            }
        }
        return inside;
    }

    /// <summary>
    /// Clips segment a-b against a polygon region and returns the pieces that lie inside it.
    /// </summary>
    public static List<(Pt A, Pt B)> ClipSegmentToPolygon(Pt a, Pt b, IReadOnlyList<List<Pt>> loops)
    {
        var d = b - a;
        var ts = new List<double> { 0.0, 1.0 };
        foreach (var loop in loops)
        {
            var n = loop.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                if (TryIntersect(a, d, loop[j], loop[i], out var t))
                    ts.Add(t);
            }
        }
        ts.Sort();

        var result = new List<(Pt, Pt)>();
        for (var k = 0; k < ts.Count - 1; k++)
        {
            var t0 = ts[k];
            var t1 = ts[k + 1];
            if (t1 - t0 < 1e-9) continue;
            var mid = a + d * ((t0 + t1) / 2);
            if (!IsInside(mid, loops)) continue;

            var p0 = a + d * t0;
            var p1 = a + d * t1;
            // Merge with the previous piece when contiguous.
            if (result.Count > 0 && result[^1].Item2.DistanceTo(p0) < 1e-9)
                result[^1] = (result[^1].Item1, p1);
            else
                result.Add((p0, p1));
        }
        return result;
    }

    private static bool TryIntersect(Pt a, Pt d, Pt c0, Pt c1, out double t)
    {
        t = 0;
        var e = c1 - c0;
        var denom = d.Cross(e);
        if (Math.Abs(denom) < 1e-12) return false;
        var w = c0 - a;
        t = w.Cross(e) / denom;
        var u = w.Cross(d) / denom;
        return t > 0 && t < 1 && u >= 0 && u <= 1;
    }

    /// <summary>Liang–Barsky clipping of a segment against a rectangle.</summary>
    public static bool ClipSegmentToRect(ref Pt a, ref Pt b, RectMm r)
    {
        double t0 = 0, t1 = 1;
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        double[] p = { -dx, dx, -dy, dy };
        double[] q = { a.X - r.MinX, r.MaxX - a.X, a.Y - r.MinY, r.MaxY - a.Y };
        for (var i = 0; i < 4; i++)
        {
            if (Math.Abs(p[i]) < 1e-12)
            {
                if (q[i] < 0) return false;
                continue;
            }
            var t = q[i] / p[i];
            if (p[i] < 0) { if (t > t1) return false; if (t > t0) t0 = t; }
            else { if (t < t0) return false; if (t < t1) t1 = t; }
        }
        var na = new Pt(a.X + t0 * dx, a.Y + t0 * dy);
        var nb = new Pt(a.X + t1 * dx, a.Y + t1 * dy);
        a = na;
        b = nb;
        return true;
    }

    /// <summary>Sutherland–Hodgman clipping of a closed loop against a rectangle.</summary>
    public static List<Pt> ClipLoopToRect(IReadOnlyList<Pt> loop, RectMm r)
    {
        var output = loop.ToList();
        output = ClipEdge(output, p => p.X >= r.MinX, (p, q) => Lerp(p, q, (r.MinX - p.X) / (q.X - p.X)));
        output = ClipEdge(output, p => p.X <= r.MaxX, (p, q) => Lerp(p, q, (r.MaxX - p.X) / (q.X - p.X)));
        output = ClipEdge(output, p => p.Y >= r.MinY, (p, q) => Lerp(p, q, (r.MinY - p.Y) / (q.Y - p.Y)));
        output = ClipEdge(output, p => p.Y <= r.MaxY, (p, q) => Lerp(p, q, (r.MaxY - p.Y) / (q.Y - p.Y)));
        return output;
    }

    private static Pt Lerp(Pt p, Pt q, double t) => p + (q - p) * t;

    private static List<Pt> ClipEdge(List<Pt> input, Func<Pt, bool> inside, Func<Pt, Pt, Pt> intersect)
    {
        var output = new List<Pt>();
        if (input.Count == 0) return output;
        var prev = input[^1];
        foreach (var cur in input)
        {
            var curIn = inside(cur);
            var prevIn = inside(prev);
            if (curIn)
            {
                if (!prevIn) output.Add(intersect(prev, cur));
                output.Add(cur);
            }
            else if (prevIn)
            {
                output.Add(intersect(prev, cur));
            }
            prev = cur;
        }
        return output;
    }

    /// <summary>Flattens a cubic Bézier into a polyline (excluding the start point).</summary>
    public static IEnumerable<Pt> FlattenCubic(Pt p0, Pt p1, Pt p2, Pt p3, double toleranceMm = 0.05)
    {
        var approxLen = p0.DistanceTo(p1) + p1.DistanceTo(p2) + p2.DistanceTo(p3);
        var chord = p0.DistanceTo(p3);
        var bulge = approxLen - chord;
        var n = (int)Math.Clamp(Math.Ceiling(Math.Sqrt(bulge / Math.Max(toleranceMm, 1e-6)) * 2), 1, 64);
        if (approxLen < 0.2) n = 1;
        for (var i = 1; i <= n; i++)
        {
            var t = (double)i / n;
            var u = 1 - t;
            yield return new Pt(
                u * u * u * p0.X + 3 * u * u * t * p1.X + 3 * u * t * t * p2.X + t * t * t * p3.X,
                u * u * u * p0.Y + 3 * u * u * t * p1.Y + 3 * u * t * t * p2.Y + t * t * t * p3.Y);
        }
    }

    /// <summary>Signed area of a closed loop (positive = counter-clockwise).</summary>
    public static double SignedArea(IReadOnlyList<Pt> loop)
    {
        double a = 0;
        for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
            a += loop[j].Cross(loop[i]);
        return a / 2;
    }

    public static bool IsAxisAlignedRectangle(IReadOnlyList<Pt> loop, double tol = 1e-3)
    {
        var pts = RemoveClosingDuplicate(loop);
        if (pts.Count != 4) return false;
        for (var i = 0; i < 4; i++)
        {
            var p = pts[i];
            var q = pts[(i + 1) % 4];
            if (Math.Abs(p.X - q.X) > tol && Math.Abs(p.Y - q.Y) > tol) return false;
        }
        return true;
    }

    public static List<Pt> RemoveClosingDuplicate(IReadOnlyList<Pt> loop)
    {
        var list = loop.ToList();
        if (list.Count > 1 && list[0].DistanceTo(list[^1]) < 1e-6) list.RemoveAt(list.Count - 1);
        return list;
    }
}

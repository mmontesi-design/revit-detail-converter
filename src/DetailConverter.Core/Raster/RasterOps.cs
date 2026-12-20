namespace DetailConverter.Core.Raster;

/// <summary>A binary or grey image stored row by row. Pixel (x, y) has y pointing down.</summary>
public sealed class Bitmap8
{
    public Bitmap8(int width, int height)
    {
        Width = width;
        Height = height;
        Data = new byte[width * height];
    }

    public Bitmap8(int width, int height, byte[] data)
    {
        if (data.Length != width * height) throw new ArgumentException("Size mismatch", nameof(data));
        Width = width;
        Height = height;
        Data = data;
    }

    public int Width { get; }
    public int Height { get; }
    public byte[] Data { get; }

    public byte this[int x, int y]
    {
        get => Data[y * Width + x];
        set => Data[y * Width + x] = value;
    }

    public bool Get(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height && Data[y * Width + x] != 0;

    public Bitmap8 Clone() => new(Width, Height, (byte[])Data.Clone());
}

/// <summary>Bounding box and size of one connected component.</summary>
public sealed class Component
{
    public int Label { get; init; }
    public int MinX { get; set; } = int.MaxValue;
    public int MinY { get; set; } = int.MaxValue;
    public int MaxX { get; set; } = int.MinValue;
    public int MaxY { get; set; } = int.MinValue;
    public int Area { get; set; }

    /// <summary>Scratch flag for algorithms (e.g. already assigned to a text line).</summary>
    public bool Used { get; set; }

    public int W => MaxX - MinX + 1;
    public int H => MaxY - MinY + 1;
    public double CenterX => (MinX + MaxX) / 2.0;
    public double CenterY => (MinY + MaxY) / 2.0;
}

/// <summary>Basic image operations used by the raster vectoriser. All work on 0/1 masks.</summary>
public static class RasterOps
{
    /// <summary>Otsu threshold of a grey image (0-255).</summary>
    public static int Otsu(byte[] gray)
    {
        var hist = new long[256];
        foreach (var v in gray) hist[v]++;
        long total = gray.Length;
        double sum = 0;
        for (var i = 0; i < 256; i++) sum += i * (double)hist[i];
        double sumB = 0, best = -1;
        long wB = 0;
        var threshold = 128;
        for (var t = 0; t < 256; t++)
        {
            wB += hist[t];
            if (wB == 0) continue;
            var wF = total - wB;
            if (wF == 0) break;
            sumB += t * (double)hist[t];
            var mB = sumB / wB;
            var mF = (sum - sumB) / wF;
            var between = (double)wB * wF * (mB - mF) * (mB - mF);
            if (between > best) { best = between; threshold = t; }
        }
        return threshold;
    }

    /// <summary>Bilinear up-scaling of a grey or colour channel.</summary>
    public static byte[] Upscale(byte[] src, int w, int h, int factor, out int nw, out int nh)
    {
        nw = w * factor;
        nh = h * factor;
        var dst = new byte[nw * nh];
        for (var y = 0; y < nh; y++)
        {
            var sy = (y + 0.5) / factor - 0.5;
            var y0 = (int)Math.Floor(sy);
            var fy = sy - y0;
            var ya = Math.Clamp(y0, 0, h - 1);
            var yb = Math.Clamp(y0 + 1, 0, h - 1);
            for (var x = 0; x < nw; x++)
            {
                var sx = (x + 0.5) / factor - 0.5;
                var x0 = (int)Math.Floor(sx);
                var fx = sx - x0;
                var xa = Math.Clamp(x0, 0, w - 1);
                var xb = Math.Clamp(x0 + 1, 0, w - 1);
                var v = src[ya * w + xa] * (1 - fx) * (1 - fy) + src[ya * w + xb] * fx * (1 - fy)
                      + src[yb * w + xa] * (1 - fx) * fy + src[yb * w + xb] * fx * fy;
                dst[y * nw + x] = (byte)Math.Clamp(Math.Round(v), 0, 255);
            }
        }
        return dst;
    }

    /// <summary>Euclidean distance of every foreground pixel to the nearest background pixel
    /// (Felzenszwalb-Huttenlocher). Background pixels get 0, a one-pixel line gets 1.</summary>
    public static float[] DistanceTransform(Bitmap8 mask)
    {
        int w = mask.Width, h = mask.Height;
        const double Inf = 1e10;
        var f = new double[w * h];
        for (var i = 0; i < f.Length; i++) f[i] = mask.Data[i] != 0 ? Inf : 0;

        var n = Math.Max(w, h);
        var tmp = new double[n];
        var outBuf = new double[n];
        var v = new int[n];
        var z = new double[n + 1];

        for (var x = 0; x < w; x++)
        {
            for (var y = 0; y < h; y++) tmp[y] = f[y * w + x];
            Dt1D(tmp, h, outBuf, v, z);
            for (var y = 0; y < h; y++) f[y * w + x] = outBuf[y];
        }
        var result = new float[w * h];
        for (var y = 0; y < h; y++)
        {
            Array.Copy(f, y * w, tmp, 0, w);
            Dt1D(tmp, w, outBuf, v, z);
            for (var x = 0; x < w; x++) result[y * w + x] = (float)Math.Sqrt(outBuf[x]);
        }
        return result;
    }

    private static void Dt1D(double[] f, int n, double[] d, int[] v, double[] z)
    {
        var k = 0;
        v[0] = 0;
        z[0] = double.NegativeInfinity;
        z[1] = double.PositiveInfinity;
        for (var q = 1; q < n; q++)
        {
            var s = ((f[q] + (double)q * q) - (f[v[k]] + (double)v[k] * v[k])) / (2.0 * q - 2.0 * v[k]);
            while (s <= z[k])
            {
                k--;
                s = ((f[q] + (double)q * q) - (f[v[k]] + (double)v[k] * v[k])) / (2.0 * q - 2.0 * v[k]);
            }
            k++;
            v[k] = q;
            z[k] = s;
            z[k + 1] = double.PositiveInfinity;
        }
        k = 0;
        for (var q = 0; q < n; q++)
        {
            while (z[k + 1] < q) k++;
            var dq = q - v[k];
            d[q] = (double)dq * dq + f[v[k]];
        }
    }

    /// <summary>Labels 8-connected components of the mask. Labels start at 1.</summary>
    public static int[] Label(Bitmap8 mask, out List<Component> components)
    {
        int w = mask.Width, h = mask.Height;
        var labels = new int[w * h];
        components = new List<Component>();
        var stack = new Stack<int>();
        var next = 0;
        for (var start = 0; start < labels.Length; start++)
        {
            if (mask.Data[start] == 0 || labels[start] != 0) continue;
            next++;
            var c = new Component { Label = next };
            labels[start] = next;
            stack.Push(start);
            while (stack.Count > 0)
            {
                var p = stack.Pop();
                int x = p % w, y = p / w;
                c.Area++;
                if (x < c.MinX) c.MinX = x;
                if (x > c.MaxX) c.MaxX = x;
                if (y < c.MinY) c.MinY = y;
                if (y > c.MaxY) c.MaxY = y;
                for (var dy = -1; dy <= 1; dy++)
                {
                    var ny = y + dy;
                    if (ny < 0 || ny >= h) continue;
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var nx = x + dx;
                        if (nx < 0 || nx >= w || (dx == 0 && dy == 0)) continue;
                        var q = ny * w + nx;
                        if (mask.Data[q] == 0 || labels[q] != 0) continue;
                        labels[q] = next;
                        stack.Push(q);
                    }
                }
            }
            components.Add(c);
        }
        return labels;
    }

    /// <summary>Morphological dilation with a disc of the given radius (pixels), via the distance transform.</summary>
    public static Bitmap8 Dilate(Bitmap8 mask, double radius)
    {
        var inv = new Bitmap8(mask.Width, mask.Height);
        for (var i = 0; i < inv.Data.Length; i++) inv.Data[i] = (byte)(mask.Data[i] == 0 ? 1 : 0);
        var dt = DistanceTransform(inv);
        var r = new Bitmap8(mask.Width, mask.Height);
        for (var i = 0; i < r.Data.Length; i++) r.Data[i] = (byte)(mask.Data[i] != 0 || dt[i] <= radius ? 1 : 0);
        return r;
    }

    /// <summary>Morphological erosion with a disc of the given radius (pixels).</summary>
    public static Bitmap8 Erode(Bitmap8 mask, double radius)
    {
        var dt = DistanceTransform(mask);
        var r = new Bitmap8(mask.Width, mask.Height);
        for (var i = 0; i < r.Data.Length; i++) r.Data[i] = (byte)(dt[i] > radius ? 1 : 0);
        return r;
    }

    public static Bitmap8 Open(Bitmap8 mask, double radius) => Dilate(Erode(mask, radius), radius);

    public static Bitmap8 Close(Bitmap8 mask, double radius) => Erode(Dilate(mask, radius), radius);

    /// <summary>Zhang-Suen thinning to a one-pixel wide 8-connected skeleton.</summary>
    public static Bitmap8 Thin(Bitmap8 mask)
    {
        int w = mask.Width, h = mask.Height;
        var img = mask.Clone();
        var d = img.Data;
        for (var i = 0; i < d.Length; i++) d[i] = (byte)(d[i] != 0 ? 1 : 0);
        // Border pixels are cleared so neighbour lookups stay inside the image.
        for (var x = 0; x < w; x++) { d[x] = 0; d[(h - 1) * w + x] = 0; }
        for (var y = 0; y < h; y++) { d[y * w] = 0; d[y * w + w - 1] = 0; }

        var candidates = new List<int>();
        for (var i = 0; i < d.Length; i++) if (d[i] != 0) candidates.Add(i);
        var toClear = new List<int>();
        var changed = true;
        while (changed)
        {
            changed = false;
            for (var pass = 0; pass < 2; pass++)
            {
                toClear.Clear();
                foreach (var p in candidates)
                {
                    if (d[p] == 0) continue;
                    int p2 = d[p - w], p3 = d[p - w + 1], p4 = d[p + 1], p5 = d[p + w + 1];
                    int p6 = d[p + w], p7 = d[p + w - 1], p8 = d[p - 1], p9 = d[p - w - 1];
                    var b = p2 + p3 + p4 + p5 + p6 + p7 + p8 + p9;
                    if (b < 2 || b > 6) continue;
                    var a = (p2 == 0 && p3 == 1 ? 1 : 0) + (p3 == 0 && p4 == 1 ? 1 : 0) + (p4 == 0 && p5 == 1 ? 1 : 0)
                          + (p5 == 0 && p6 == 1 ? 1 : 0) + (p6 == 0 && p7 == 1 ? 1 : 0) + (p7 == 0 && p8 == 1 ? 1 : 0)
                          + (p8 == 0 && p9 == 1 ? 1 : 0) + (p9 == 0 && p2 == 1 ? 1 : 0);
                    if (a != 1) continue;
                    if (pass == 0)
                    {
                        if (p2 * p4 * p6 != 0 || p4 * p6 * p8 != 0) continue;
                    }
                    else
                    {
                        if (p2 * p4 * p8 != 0 || p2 * p6 * p8 != 0) continue;
                    }
                    toClear.Add(p);
                }
                foreach (var p in toClear) d[p] = 0;
                if (toClear.Count > 0) changed = true;
            }
            candidates.RemoveAll(p => d[p] == 0);
        }

        // Remove staircase pixels: a pixel whose removal keeps its neighbours connected and that has
        // two 4-neighbours forming an L. This turns 4-connected stairs into clean 8-connected lines.
        foreach (var p in candidates)
        {
            if (d[p] == 0) continue;
            int n = d[p - w], e = d[p + 1], s = d[p + w], wv = d[p - 1];
            int ne = d[p - w + 1], se = d[p + w + 1], sw = d[p + w - 1], nw = d[p - w - 1];
            var removable =
                (n == 1 && e == 1 && sw == 0 && s == 0 && wv == 0 && ne == 0) ||
                (e == 1 && s == 1 && nw == 0 && n == 0 && wv == 0 && se == 0) ||
                (s == 1 && wv == 1 && ne == 0 && n == 0 && e == 0 && sw == 0) ||
                (wv == 1 && n == 1 && se == 0 && s == 0 && e == 0 && nw == 0);
            if (removable) d[p] = 0;
        }
        return img;
    }

    /// <summary>
    /// Traces the boundary of every region in a label image (pixels with the given label) as closed loops
    /// of pixel-corner coordinates. Outer loops and holes are both returned; the region is on the left.
    /// </summary>
    public static List<List<(int X, int Y)>> TraceRegion(int[] labels, int w, int h, int label, Component c)
    {
        // Directed boundary edges between pixel corners. Corner (x, y) is the top-left of pixel (x, y).
        var outgoing = new Dictionary<long, List<(int X, int Y)>>();
        static long Key(int x, int y) => ((long)x << 32) | (uint)y;
        void Add(int x0, int y0, int x1, int y1)
        {
            var k = Key(x0, y0);
            if (!outgoing.TryGetValue(k, out var list)) outgoing[k] = list = new List<(int, int)>(1);
            list.Add((x1, y1));
        }
        bool In(int x, int y) => x >= 0 && y >= 0 && x < w && y < h && labels[y * w + x] == label;

        for (var y = c.MinY; y <= c.MaxY; y++)
            for (var x = c.MinX; x <= c.MaxX; x++)
            {
                if (!In(x, y)) continue;
                // With y down, walking with the region on the left means: top edge goes right-to-left... use
                // a consistent orientation (clockwise on screen) and let callers fix the sign.
                if (!In(x, y - 1)) Add(x, y, x + 1, y);           // top edge, left -> right
                if (!In(x + 1, y)) Add(x + 1, y, x + 1, y + 1);   // right edge, top -> bottom
                if (!In(x, y + 1)) Add(x + 1, y + 1, x, y + 1);   // bottom edge, right -> left
                if (!In(x - 1, y)) Add(x, y + 1, x, y);           // left edge, bottom -> top
            }

        var loops = new List<List<(int X, int Y)>>();
        while (outgoing.Count > 0)
        {
            var startKey = outgoing.Keys.First();
            var sx = (int)(startKey >> 32);
            var sy = (int)(startKey & 0xffffffff);
            var loop = new List<(int X, int Y)> { (sx, sy) };
            int cx = sx, cy = sy, pdx = 0, pdy = 0;
            var guard = 0;
            while (guard++ < 10_000_000)
            {
                var k = Key(cx, cy);
                if (!outgoing.TryGetValue(k, out var list) || list.Count == 0) break;
                // At a corner shared by two diagonal pixels choose the right-most turn to keep regions apart.
                var pick = 0;
                if (list.Count > 1)
                {
                    var best = int.MinValue;
                    for (var i = 0; i < list.Count; i++)
                    {
                        int dx = list[i].X - cx, dy = list[i].Y - cy;
                        var turn = pdx * dy - pdy * dx; // > 0 = right turn on screen (y down)
                        if (turn > best) { best = turn; pick = i; }
                    }
                }
                var nxt = list[pick];
                list.RemoveAt(pick);
                if (list.Count == 0) outgoing.Remove(k);
                pdx = nxt.X - cx;
                pdy = nxt.Y - cy;
                cx = nxt.X;
                cy = nxt.Y;
                if (cx == sx && cy == sy) break;
                loop.Add((cx, cy));
            }
            if (loop.Count >= 4) loops.Add(loop);
        }
        return loops;
    }

    /// <summary>Square max (or min) filter of a grey image, separable, window (2r+1)².</summary>
    public static byte[] RankFilter(byte[] src, int w, int h, int r, bool max)
    {
        var tmp = new byte[src.Length];
        var dst = new byte[src.Length];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var best = max ? (byte)0 : (byte)255;
                var a = Math.Max(0, x - r);
                var b = Math.Min(w - 1, x + r);
                for (var k = a; k <= b; k++)
                {
                    var v = src[y * w + k];
                    if (max ? v > best : v < best) best = v;
                }
                tmp[y * w + x] = best;
            }
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var best = max ? (byte)0 : (byte)255;
                var a = Math.Max(0, y - r);
                var b = Math.Min(h - 1, y + r);
                for (var k = a; k <= b; k++)
                {
                    var v = tmp[k * w + x];
                    if (max ? v > best : v < best) best = v;
                }
                dst[y * w + x] = best;
            }
        return dst;
    }

    /// <summary>Douglas-Peucker simplification of an open polyline.</summary>
    public static List<(double X, double Y)> Simplify(IReadOnlyList<(double X, double Y)> pts, double tol)
    {
        if (pts.Count < 3) return pts.ToList();
        var keep = new bool[pts.Count];
        keep[0] = keep[^1] = true;
        var stack = new Stack<(int, int)>();
        stack.Push((0, pts.Count - 1));
        while (stack.Count > 0)
        {
            var (i, j) = stack.Pop();
            if (j <= i + 1) continue;
            var (ax, ay) = pts[i];
            var (bx, by) = pts[j];
            double dx = bx - ax, dy = by - ay;
            var len = Math.Sqrt(dx * dx + dy * dy);
            double maxD = -1;
            var idx = -1;
            for (var k = i + 1; k < j; k++)
            {
                var (px, py) = pts[k];
                var dist = len < 1e-9
                    ? Math.Sqrt((px - ax) * (px - ax) + (py - ay) * (py - ay))
                    : Math.Abs(dx * (ay - py) - dy * (ax - px)) / len;
                if (dist > maxD) { maxD = dist; idx = k; }
            }
            if (maxD > tol)
            {
                keep[idx] = true;
                stack.Push((i, idx));
                stack.Push((idx, j));
            }
        }
        var result = new List<(double, double)>();
        for (var k = 0; k < pts.Count; k++) if (keep[k]) result.Add(pts[k]);
        return result;
    }

    /// <summary>Douglas-Peucker for a closed loop: splits at the two farthest points.</summary>
    public static List<(double X, double Y)> SimplifyClosed(IReadOnlyList<(double X, double Y)> loop, double tol)
    {
        if (loop.Count < 4) return loop.ToList();
        var far = 0;
        double best = -1;
        for (var i = 1; i < loop.Count; i++)
        {
            var d = (loop[i].X - loop[0].X) * (loop[i].X - loop[0].X) + (loop[i].Y - loop[0].Y) * (loop[i].Y - loop[0].Y);
            if (d > best) { best = d; far = i; }
        }
        var first = loop.Take(far + 1).ToList();
        var second = loop.Skip(far).Concat(new[] { loop[0] }).ToList();
        var a = Simplify(first, tol);
        var b = Simplify(second, tol);
        a.RemoveAt(a.Count - 1);
        b.RemoveAt(b.Count - 1);
        a.AddRange(b);
        return a;
    }
}

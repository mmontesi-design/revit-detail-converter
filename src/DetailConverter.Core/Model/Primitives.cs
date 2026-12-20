namespace DetailConverter.Core.Model;

/// <summary>A point in paper millimetres. Origin is the lower-left corner of the page (or crop box), Y points up.</summary>
public readonly record struct Pt(double X, double Y)
{
    public static Pt operator +(Pt a, Pt b) => new(a.X + b.X, a.Y + b.Y);
    public static Pt operator -(Pt a, Pt b) => new(a.X - b.X, a.Y - b.Y);
    public static Pt operator *(Pt a, double k) => new(a.X * k, a.Y * k);

    public double Length => Math.Sqrt(X * X + Y * Y);
    public double Dot(Pt o) => X * o.X + Y * o.Y;
    public double Cross(Pt o) => X * o.Y - Y * o.X;
    public double DistanceTo(Pt o) => (this - o).Length;

    public override string ToString() => $"({X:0.###}, {Y:0.###})";
}

/// <summary>An RGB colour with 0-255 channels.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static readonly Rgb Black = new(0, 0, 0);
    public static readonly Rgb White = new(255, 255, 255);

    public bool IsWhite => R > 250 && G > 250 && B > 250;
    public bool IsGray => Math.Abs(R - G) < 8 && Math.Abs(G - B) < 8;

    public string Hex => $"#{R:X2}{G:X2}{B:X2}";

    public static Rgb FromUnit(double r, double g, double b) =>
        new(ToByte(r), ToByte(g), ToByte(b));

    public static Rgb FromCmyk(double c, double m, double y, double k) =>
        FromUnit((1 - c) * (1 - k), (1 - m) * (1 - k), (1 - y) * (1 - k));

    private static byte ToByte(double v) => (byte)Math.Clamp(Math.Round(v * 255.0), 0, 255);

    public override string ToString() => Hex;
}

/// <summary>Axis-aligned rectangle in paper millimetres.</summary>
public readonly record struct RectMm(double MinX, double MinY, double MaxX, double MaxY)
{
    public double Width => MaxX - MinX;
    public double Height => MaxY - MinY;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public bool Contains(Pt p) => p.X >= MinX && p.X <= MaxX && p.Y >= MinY && p.Y <= MaxY;

    public bool Intersects(RectMm o) => !(o.MinX > MaxX || o.MaxX < MinX || o.MinY > MaxY || o.MaxY < MinY);

    public bool ContainsRect(RectMm o) => o.MinX >= MinX && o.MaxX <= MaxX && o.MinY >= MinY && o.MaxY <= MaxY;

    public static RectMm FromPoints(IEnumerable<Pt> pts)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var p in pts)
        {
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
        return new RectMm(minX, minY, maxX, maxY);
    }

    public RectMm Inflate(double d) => new(MinX - d, MinY - d, MaxX + d, MaxY + d);
}

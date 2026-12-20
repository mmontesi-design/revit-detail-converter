namespace DetailConverter.Core.Geometry;

/// <summary>PDF-style 2D affine matrix [a b c d e f]: x' = a*x + c*y + e, y' = b*x + d*y + f.</summary>
public readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
{
    public static readonly Matrix Identity = new(1, 0, 0, 1, 0, 0);

    /// <summary>Returns this * other, i.e. apply <c>this</c> first, then <paramref name="other"/>.</summary>
    public Matrix Multiply(Matrix o) => new(
        A * o.A + B * o.C,
        A * o.B + B * o.D,
        C * o.A + D * o.C,
        C * o.B + D * o.D,
        E * o.A + F * o.C + o.E,
        E * o.B + F * o.D + o.F);

    public (double X, double Y) Transform(double x, double y) => (A * x + C * y + E, B * x + D * y + F);

    /// <summary>Uniform scale factor used to transform line widths (sqrt of |determinant|).</summary>
    public double ScaleFactor => Math.Sqrt(Math.Abs(A * D - B * C));
}

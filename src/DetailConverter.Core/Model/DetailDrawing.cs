namespace DetailConverter.Core.Model;

/// <summary>
/// Neutral, Revit-independent description of a 2D detail, in paper millimetres.
/// Readers (vector PDF now, raster later) produce it; the Revit writer consumes it.
/// </summary>
public sealed class DetailDrawing
{
    public string SourceName { get; set; } = "";
    public int PageNumber { get; set; } = 1;

    /// <summary>Extent of the area that was read (page or crop), in paper mm.</summary>
    public RectMm Extent { get; set; }

    public List<Segment> Segments { get; } = new();
    public List<FillArea> Fills { get; } = new();
    public List<TextItem> Texts { get; } = new();

    /// <summary>Clip regions found in the source. Hatch lines usually reference one of them.</summary>
    public List<ClipRegion> Clips { get; } = new();
}

/// <summary>Graphic attributes of a stroke, used to map to a Revit line style.</summary>
public readonly record struct StrokeStyle(double WidthMm, Rgb Color, DashPattern? Dash)
{
    /// <summary>Width rounded to 0.01 mm so near-identical pens fall into one class.</summary>
    public double WidthClass => Math.Round(WidthMm, 2);

    public string Key => $"{WidthClass:0.00}|{Color.Hex}|{Dash?.Key ?? "solid"}";
}

/// <summary>Dash pattern in paper millimetres: alternating dash and gap lengths.</summary>
public sealed record DashPattern(IReadOnlyList<double> Lengths)
{
    public string Key => string.Join("-", Lengths.Select(l => l.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)));
}

/// <summary>A straight piece of stroke. Curves are flattened into chains of segments sharing a <see cref="CurveId"/>.</summary>
public sealed class Segment
{
    public Segment(Pt a, Pt b, StrokeStyle style)
    {
        A = a;
        B = b;
        Style = style;
    }

    public Pt A { get; set; }
    public Pt B { get; set; }
    public StrokeStyle Style { get; set; }

    /// <summary>Index into <see cref="DetailDrawing.Clips"/> of the innermost active clip, or -1.</summary>
    public int ClipId { get; set; } = -1;

    /// <summary>Non-zero when the segment comes from a flattened Bézier curve.</summary>
    public int CurveId { get; set; }

    public double Length => A.DistanceTo(B);
}

/// <summary>A filled area made of one or more closed loops.</summary>
public sealed class FillArea
{
    public List<List<Pt>> Loops { get; } = new();
    public Rgb Color { get; set; }
    public bool EvenOdd { get; set; }
    public int ClipId { get; set; } = -1;

    public RectMm Bounds => RectMm.FromPoints(Loops.SelectMany(l => l));
}

/// <summary>A clip region (one or more closed loops). For hatches this is the boundary of the hatched area.</summary>
public sealed class ClipRegion
{
    public int Id { get; init; }
    public List<List<Pt>> Loops { get; } = new();
    public bool EvenOdd { get; set; }
    public bool IsAxisAlignedRectangle { get; set; }
    public RectMm Bounds { get; set; }
}

/// <summary>A single line of text.</summary>
public sealed class TextItem
{
    public string Text { get; set; } = "";

    /// <summary>Start of the baseline, paper mm.</summary>
    public Pt Origin { get; set; }

    /// <summary>Approximate capital-letter height in paper mm (comparable to Revit "Text Size").</summary>
    public double HeightMm { get; set; }

    /// <summary>Font em size in paper mm.</summary>
    public double FontSizeMm { get; set; }

    /// <summary>Counter-clockwise rotation of the baseline in degrees.</summary>
    public double RotationDeg { get; set; }

    public string FontName { get; set; } = "";
    public Rgb Color { get; set; }
}

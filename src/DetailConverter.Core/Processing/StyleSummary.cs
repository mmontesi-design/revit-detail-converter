using DetailConverter.Core.Model;

namespace DetailConverter.Core.Processing;

public sealed record LineClass(string Key, double WidthMm, Rgb Color, DashPattern? Dash, int Count, double TotalLengthMm);

public sealed record FillClass(Rgb Color, int Count);

public sealed record TextClass(double HeightMm, int Count);

/// <summary>Summarises the distinct graphic classes of a drawing, to build the mapping to Revit styles.</summary>
public static class StyleSummary
{
    public static IReadOnlyList<LineClass> Lines(DetailDrawing d) =>
        d.Segments
            .GroupBy(s => s.Style.Key)
            .Select(g =>
            {
                var st = g.First().Style;
                return new LineClass(g.Key, st.WidthClass, st.Color, st.Dash, g.Count(), Math.Round(g.Sum(s => s.Length), 1));
            })
            .OrderByDescending(c => c.TotalLengthMm)
            .ToList();

    public static IReadOnlyList<FillClass> Fills(DetailDrawing d) =>
        d.Fills.GroupBy(f => f.Color).Select(g => new FillClass(g.Key, g.Count())).OrderByDescending(f => f.Count).ToList();

    public static IReadOnlyList<TextClass> Texts(DetailDrawing d) =>
        d.Texts.GroupBy(t => Math.Round(t.HeightMm, 1)).Select(g => new TextClass(g.Key, g.Count())).OrderByDescending(t => t.Count).ToList();
}

using System.Globalization;
using System.Security;
using System.Text;
using DetailConverter.Core.Model;

namespace DetailConverter.Core.Processing;

/// <summary>Writes a drawing to SVG, for previews and debugging.</summary>
public static class SvgExporter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <param name="colorByClass">Colour segments by width class instead of their own colour.</param>
    public static string Export(DetailDrawing d, bool colorByClass = false)
    {
        var e = d.Extent;
        var sb = new StringBuilder();
        sb.Append(Inv, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{e.Width:0.##}mm\" height=\"{e.Height:0.##}mm\" viewBox=\"0 0 {e.Width:0.###} {e.Height:0.###}\">\n");
        sb.Append("<rect width=\"100%\" height=\"100%\" fill=\"white\"/>\n");
        sb.Append(Inv, $"<g transform=\"translate({-e.MinX:0.###},{e.MaxY:0.###}) scale(1,-1)\">\n");

        foreach (var f in d.Fills)
        {
            sb.Append("<path d=\"");
            foreach (var loop in f.Loops)
            {
                sb.Append(Inv, $"M{loop[0].X:0.###} {loop[0].Y:0.###}");
                foreach (var p in loop.Skip(1)) sb.Append(Inv, $" L{p.X:0.###} {p.Y:0.###}");
                sb.Append('Z');
            }
            sb.Append(Inv, $"\" fill=\"{f.Color.Hex}\" fill-rule=\"{(f.EvenOdd ? "evenodd" : "nonzero")}\"/>\n");
        }

        // Recognised hatches: tinted area per signature, insulation bands with their axis.
        var hatchColors = new[] { "#ffd54f", "#81c784", "#64b5f6", "#ba68c8", "#ff8a65", "#4db6ac", "#a1887f", "#f06292" };
        var sigIndex = d.Hatches.Select(h => h.Signature).Distinct().Select((sig, i) => (sig, i)).ToDictionary(x => x.sig, x => x.i);
        foreach (var h in d.Hatches)
        {
            sb.Append("<path d=\"");
            foreach (var loop in h.Loops)
            {
                sb.Append(Inv, $"M{loop[0].X:0.###} {loop[0].Y:0.###}");
                foreach (var p in loop.Skip(1)) sb.Append(Inv, $" L{p.X:0.###} {p.Y:0.###}");
                sb.Append('Z');
            }
            var fill = h.IsInsulationBand ? "#ff00ff" : hatchColors[sigIndex[h.Signature] % hatchColors.Length];
            sb.Append(Inv, $"\" fill=\"{fill}\" fill-opacity=\"0.45\" fill-rule=\"evenodd\" stroke=\"{fill}\" stroke-width=\"0.15\"/>\n");
            if (h.IsInsulationBand)
                sb.Append(Inv, $"<line x1=\"{h.BandStart.X:0.###}\" y1=\"{h.BandStart.Y:0.###}\" x2=\"{h.BandEnd.X:0.###}\" y2=\"{h.BandEnd.Y:0.###}\" stroke=\"#880088\" stroke-width=\"0.3\" stroke-dasharray=\"1,0.5\"/>\n");
        }

        var palette = new[] { "#1f77b4", "#d62728", "#2ca02c", "#9467bd", "#ff7f0e", "#8c564b", "#e377c2", "#17becf", "#bcbd22", "#7f7f7f" };
        var classIndex = d.Segments.Select(s => s.Style.WidthClass).Distinct().OrderBy(w => w).Select((w, i) => (w, i)).ToDictionary(x => x.w, x => x.i);

        foreach (var g in d.Segments.GroupBy(s => s.Style.Key))
        {
            var st = g.First().Style;
            var color = colorByClass ? palette[classIndex[st.WidthClass] % palette.Length] : st.Color.Hex;
            var dash = st.Dash != null ? $" stroke-dasharray=\"{string.Join(",", st.Dash.Lengths.Select(l => l.ToString("0.##", Inv)))}\"" : "";
            sb.Append(Inv, $"<g stroke=\"{color}\" stroke-width=\"{Math.Max(st.WidthMm, 0.05):0.###}\" stroke-linecap=\"round\" fill=\"none\"{dash}>\n");
            foreach (var s in g)
                sb.Append(Inv, $"<line x1=\"{s.A.X:0.###}\" y1=\"{s.A.Y:0.###}\" x2=\"{s.B.X:0.###}\" y2=\"{s.B.Y:0.###}\"/>\n");
            sb.Append("</g>\n");
        }
        sb.Append("</g>\n");

        foreach (var t in d.Texts)
        {
            var x = t.Origin.X - e.MinX;
            var y = e.MaxY - t.Origin.Y;
            sb.Append(Inv, $"<text x=\"{x:0.###}\" y=\"{y:0.###}\" font-family=\"Arial Narrow, Arial, sans-serif\" font-size=\"{t.FontSizeMm:0.###}\" fill=\"{t.Color.Hex}\" transform=\"rotate({-t.RotationDeg:0.##} {x:0.###} {y:0.###})\">{SecurityElement.Escape(t.Text)}</text>\n");
        }
        sb.Append("</svg>\n");
        return sb.ToString();
    }
}

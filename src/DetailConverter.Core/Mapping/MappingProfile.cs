using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DetailConverter.Core.Model;

namespace DetailConverter.Core.Mapping;

/// <summary>
/// Office-specific mapping from PDF graphics to Revit types. Saved as JSON so it can be edited by hand
/// and reused. Rules that are missing are added automatically after each import, pointing to an
/// auto-created style, so the user only has to replace the Revit names with the office ones.
/// </summary>
public sealed class MappingProfile
{
    public int Version { get; set; } = 1;

    /// <summary>Prefix for styles and types that the add-in creates when no rule matches.</summary>
    public string AutoCreatePrefix { get; set; } = "DC_";

    public List<LineRule> LineRules { get; set; } = new();
    public List<FillRule> FillRules { get; set; } = new();
    public List<TextRule> TextRules { get; set; } = new();

    /// <summary>Recognised hatch signatures (e.g. "45/3.00+135/3.00") mapped to filled region types.</summary>
    public List<HatchRule> HatchRules { get; set; } = new();

    /// <summary>Long bands with a cross hatch become Revit insulation (batting lines).</summary>
    public bool InsulationFromCrossHatchBands { get; set; } = true;

    /// <summary>Pen numbers used for auto-created line styles, by maximum line width.</summary>
    public List<PenRule> DefaultPens { get; set; } = new()
    {
        new() { MaxWidthMm = 0.06, Pen = 1 },
        new() { MaxWidthMm = 0.11, Pen = 1 },
        new() { MaxWidthMm = 0.15, Pen = 2 },
        new() { MaxWidthMm = 0.21, Pen = 3 },
        new() { MaxWidthMm = 0.30, Pen = 4 },
        new() { MaxWidthMm = 0.42, Pen = 5 },
        new() { MaxWidthMm = 0.60, Pen = 6 },
        new() { MaxWidthMm = 0.85, Pen = 8 },
        new() { MaxWidthMm = 99, Pen = 10 },
    };

    /// <summary>Line colours (hex) that are not imported, e.g. red revision clouds.</summary>
    public List<string> IgnoreLineColors { get; set; } = new();

    public bool SkipWhiteFills { get; set; } = true;

    public LineRule? FindLine(StrokeStyle s) =>
        LineRules.FirstOrDefault(r => r.Matches(s));

    public FillRule? FindFill(Rgb color) =>
        FillRules.FirstOrDefault(r => string.Equals(r.Color, color.Hex, StringComparison.OrdinalIgnoreCase));

    public HatchRule? FindHatch(string signature) =>
        HatchRules.FirstOrDefault(r => string.Equals(r.Signature, signature, StringComparison.OrdinalIgnoreCase));

    public TextRule? FindText(double heightMm) =>
        TextRules.FirstOrDefault(r => Math.Abs(r.HeightMm - Math.Round(heightMm, 1)) < 0.051);

    public int PenFor(double widthMm) =>
        DefaultPens.OrderBy(p => p.MaxWidthMm).FirstOrDefault(p => widthMm <= p.MaxWidthMm)?.Pen ?? 1;

    public bool IsIgnored(Rgb color) =>
        IgnoreLineColors.Any(c => string.Equals(c, color.Hex, StringComparison.OrdinalIgnoreCase));

    /// <summary>Name used for an auto-created line style, e.g. "DC_0.13_dash_4.5-1.5_#7F7F7F".</summary>
    public string AutoLineStyleName(StrokeStyle s)
    {
        var name = $"{AutoCreatePrefix}{s.WidthClass.ToString("0.00", CultureInfo.InvariantCulture)}";
        if (s.Dash != null) name += "_dash_" + s.Dash.Key;
        if (s.Color != Rgb.Black) name += "_" + s.Color.Hex;
        return name;
    }

    public string AutoFillTypeName(Rgb c) => $"{AutoCreatePrefix}Solid_{c.Hex.TrimStart('#')}";

    public string AutoLinePatternName(DashPattern d) => $"{AutoCreatePrefix}Dash_{d.Key}";

    public string AutoHatchName(string signature) =>
        $"{AutoCreatePrefix}Hatch_{signature.Replace("/", "-").Replace("+", "_")}";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static MappingProfile Load(string path)
    {
        if (!File.Exists(path)) return new MappingProfile();
        return JsonSerializer.Deserialize<MappingProfile>(File.ReadAllText(path), JsonOptions) ?? new MappingProfile();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }
}

public sealed class LineRule
{
    public double WidthMm { get; set; }

    /// <summary>Hex colour, or null to match any colour.</summary>
    public string? Color { get; set; }

    /// <summary>Dash key such as "4.5-1.5", "solid" for continuous lines, or null to match any.</summary>
    public string? Dash { get; set; }

    /// <summary>Name of the Revit line style (Lines subcategory).</summary>
    public string LineStyle { get; set; } = "";

    public bool Matches(StrokeStyle s)
    {
        if (Math.Abs(WidthMm - s.WidthClass) > 0.005) return false;
        if (Color != null && !string.Equals(Color, s.Color.Hex, StringComparison.OrdinalIgnoreCase)) return false;
        if (Dash != null && Dash != (s.Dash?.Key ?? "solid")) return false;
        return true;
    }
}

public sealed class FillRule
{
    public string Color { get; set; } = "#000000";
    public string FilledRegionType { get; set; } = "";
}

public sealed class HatchRule
{
    public string Signature { get; set; } = "";

    /// <summary>Filled region type to use, or empty to keep the automatic one.</summary>
    public string FilledRegionType { get; set; } = "";

    /// <summary>Force (true) or forbid (false) conversion to insulation for bands with this hatch.</summary>
    public bool? Insulation { get; set; }

    /// <summary>Set false to keep this hatch as individual lines.</summary>
    public bool Convert { get; set; } = true;
}

public sealed class TextRule
{
    /// <summary>Cap height in paper mm, rounded to 0.1.</summary>
    public double HeightMm { get; set; }
    public string TextNoteType { get; set; } = "";
}

public sealed class PenRule
{
    public double MaxWidthMm { get; set; }
    public int Pen { get; set; }
}

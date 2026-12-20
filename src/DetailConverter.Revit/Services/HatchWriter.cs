using Autodesk.Revit.DB;
using DetailConverter.Core.Mapping;
using DetailConverter.Core.Model;

namespace DetailConverter.Revit.Services;

/// <summary>
/// Writes recognised hatches as filled regions whose drafting pattern matches the PDF hatch, and
/// cross-hatched bands as Revit insulation.
/// </summary>
internal sealed class HatchWriter
{
    private const double MmToFeet = 1.0 / 304.8;

    private readonly Document _doc;
    private readonly View _view;
    private readonly MappingProfile _profile;
    private readonly WriteReport _report;
    private readonly Func<Pt, XYZ> _toModel;
    private readonly int _scale;
    private readonly Dictionary<string, ElementId> _typeCache = new();
    private List<(FilledRegionType Type, List<HatchFamily> Families)>? _revitHatchTypes;
    private Element? _insulationPrototype;
    private bool _insulationLookupDone;

    public HatchWriter(Document doc, View view, MappingProfile profile, WriteReport report, Func<Pt, XYZ> toModel, int scale)
    {
        _doc = doc;
        _view = view;
        _profile = profile;
        _report = report;
        _toModel = toModel;
        _scale = scale;
    }

    /// <summary>Writes the hatches; returns those that the mapping says to keep as plain lines.</summary>
    public List<HatchArea> Write(IEnumerable<HatchArea> hatches, Func<List<Pt>, CurveLoop?> buildLoop, ElementId invisibleLineStyle)
    {
        var keepAsLines = new List<HatchArea>();
        foreach (var hatch in hatches)
        {
            var rule = _profile.FindHatch(hatch.Signature);
            if (rule is { Convert: false })
            {
                keepAsLines.Add(hatch);
                continue;
            }

            var asInsulation = hatch.IsInsulationBand && (rule?.Insulation ?? _profile.InsulationFromCrossHatchBands);
            if (asInsulation && TryCreateInsulation(hatch)) continue;

            try
            {
                var loops = hatch.Loops.Select(buildLoop).Where(l => l != null).Cast<CurveLoop>().ToList();
                if (loops.Count == 0) { _report.HatchesFailed++; continue; }
                var typeId = GetHatchType(hatch, rule);
                var region = FilledRegion.Create(_doc, typeId, _view.Id, loops);
                if (invisibleLineStyle != ElementId.InvalidElementId) region.SetLineStyleId(invisibleLineStyle);
                _report.Hatches++;
            }
            catch (Exception)
            {
                _report.HatchesFailed++;
                keepAsLines.Add(hatch);
            }
        }
        return keepAsLines;
    }

    // ---------------------------------------------------------------- filled region types

    private ElementId GetHatchType(HatchArea hatch, HatchRule? rule)
    {
        var key = hatch.Signature + "|" + hatch.Color.Hex;
        if (_typeCache.TryGetValue(key, out var cached)) return cached;

        var types = new FilteredElementCollector(_doc).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>().ToList();
        FilledRegionType? type = null;

        if (!string.IsNullOrWhiteSpace(rule?.FilledRegionType))
        {
            type = types.FirstOrDefault(t => string.Equals(t.Name, rule!.FilledRegionType, StringComparison.OrdinalIgnoreCase));
            if (type == null) _report.Messages.Add($"Filled region type '{rule!.FilledRegionType}' from mapping.json not found; matching by pattern.");
        }

        type ??= FindMatchingType(hatch);
        type ??= CreateHatchType(hatch, types);

        if (rule == null)
        {
            _profile.HatchRules.Add(new HatchRule
            {
                Signature = hatch.Signature,
                FilledRegionType = type.Name,
                Insulation = hatch.IsInsulationBand ? true : null,
            });
        }

        _typeCache[key] = type.Id;
        return type.Id;
    }

    /// <summary>Finds an existing filled region type whose drafting pattern has the same line families.</summary>
    private FilledRegionType? FindMatchingType(HatchArea hatch)
    {
        _revitHatchTypes ??= ReadRevitHatchTypes();
        var candidates = _revitHatchTypes
            .Where(t => SameFamilies(t.Families, hatch.Families))
            .Select(t => t.Type)
            .ToList();
        if (candidates.Count == 0) return null;

        // Prefer office types over automatic ones, then the same colour, then non-masking.
        return candidates
            .OrderBy(t => t.Name.StartsWith(_profile.AutoCreatePrefix, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(t => SameColor(t.ForegroundPatternColor, hatch.Color) ? 0 : 1)
            .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .First();
    }

    private static bool SameColor(Color c, Rgb rgb) =>
        c.IsValid && Math.Abs(c.Red - rgb.R) < 24 && Math.Abs(c.Green - rgb.G) < 24 && Math.Abs(c.Blue - rgb.B) < 24;

    private List<(FilledRegionType, List<HatchFamily>)> ReadRevitHatchTypes()
    {
        var result = new List<(FilledRegionType, List<HatchFamily>)>();
        foreach (var t in new FilteredElementCollector(_doc).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>())
        {
            if (_doc.GetElement(t.ForegroundPatternId) is not FillPatternElement fpe) continue;
            var fp = fpe.GetFillPattern();
            if (fp.IsSolidFill || fp.Target != FillPatternTarget.Drafting || fp.GridCount == 0) continue;
            var fams = FamiliesOf(fp);
            if (fams != null) result.Add((t, fams));
        }
        return result;
    }

    /// <summary>Converts Revit fill grids to hatch families (only continuous, simple grids).</summary>
    private static List<HatchFamily>? FamiliesOf(FillPattern fp)
    {
        var grids = fp.GetFillGrids();
        if (grids.Any(g => g.GetSegments().Count > 0)) return null; // dashed grids: not comparable yet

        var families = new List<HatchFamily>();
        foreach (var g in grids.GroupBy(g => Math.Round(NormalizeDeg(g.Angle * 180 / Math.PI) * 2) / 2))
        {
            var list = g.ToList();
            var period = list[0].Offset / MmToFeet;
            if (list.Count == 1)
            {
                families.Add(new HatchFamily(g.Key, Math.Round(period, 2), 1, 0, 0));
            }
            else if (list.Count == 2 && Math.Abs(list[1].Offset - list[0].Offset) < 1e-6)
            {
                var r = g.Key * Math.PI / 180;
                var nx = -Math.Sin(r);
                var ny = Math.Cos(r);
                var d = ((list[1].Origin.U - list[0].Origin.U) * nx + (list[1].Origin.V - list[0].Origin.V) * ny) / MmToFeet;
                var inner = ((d % period) + period) % period;
                inner = Math.Min(inner, period - inner);
                families.Add(new HatchFamily(g.Key, Math.Round(period, 2), 2, Math.Round(inner, 2), 0));
            }
            else
            {
                return null;
            }
        }
        return families;
    }

    private static double NormalizeDeg(double a)
    {
        a %= 180;
        if (a < 0) a += 180;
        if (a >= 179.75) a -= 180;
        return a;
    }

    private static bool SameFamilies(List<HatchFamily> revit, List<HatchFamily> pdf)
    {
        if (revit.Count != pdf.Count) return false;
        foreach (var f in pdf)
        {
            var match = revit.Any(r =>
            {
                var da = Math.Abs(NormalizeDeg(r.AngleDeg) - NormalizeDeg(f.AngleDeg));
                da = Math.Min(da, 180 - da);
                return da < 2
                    && r.LinesPerPeriod == f.LinesPerPeriod
                    && Math.Abs(r.PeriodMm - f.PeriodMm) <= 0.12 * f.PeriodMm;
            });
            if (!match) return false;
        }
        return true;
    }

    private FilledRegionType CreateHatchType(HatchArea hatch, List<FilledRegionType> types)
    {
        var name = _profile.AutoHatchName(hatch.Signature);
        if (hatch.Color != Rgb.Black) name += "_" + hatch.Color.Hex.TrimStart('#');
        var existing = types.FirstOrDefault(t => t.Name == name);
        if (existing != null) return existing;

        var patternId = GetOrCreatePattern(_profile.AutoHatchName(hatch.Signature), hatch.Families);
        var type = (FilledRegionType)types[0].Duplicate(name);
        type.ForegroundPatternId = patternId;
        type.ForegroundPatternColor = new Color(hatch.Color.R, hatch.Color.G, hatch.Color.B);
        type.BackgroundPatternId = ElementId.InvalidElementId;
        type.IsMasking = false;
        type.LineWeight = _profile.PenFor(hatch.LineWidthMm);
        _report.CreatedStyles.Add("Filled region type: " + name);
        _revitHatchTypes = null; // re-read on next lookup
        return type;
    }

    private ElementId GetOrCreatePattern(string name, List<HatchFamily> families)
    {
        var existing = FillPatternElement.GetFillPatternElementByName(_doc, FillPatternTarget.Drafting, name);
        if (existing != null) return existing.Id;

        var grids = new List<FillGrid>();
        foreach (var f in families)
        {
            var r = f.AngleDeg * Math.PI / 180;
            grids.Add(new FillGrid { Angle = r, Origin = new UV(0, 0), Offset = f.PeriodMm * MmToFeet, Shift = 0 });
            if (f.LinesPerPeriod == 2)
            {
                var n = new UV(-Math.Sin(r), Math.Cos(r));
                grids.Add(new FillGrid { Angle = r, Origin = n * (f.InnerGapMm * MmToFeet), Offset = f.PeriodMm * MmToFeet, Shift = 0 });
            }
        }

        var pattern = new FillPattern(name, FillPatternTarget.Drafting, FillPatternHostOrientation.ToView);
        pattern.SetFillGrids(grids);
        var element = FillPatternElement.Create(_doc, pattern);
        _report.CreatedStyles.Add("Fill pattern: " + name);
        return element.Id;
    }

    // ---------------------------------------------------------------- insulation

    /// <summary>
    /// The Revit API has no constructor for insulation, so an existing insulation element is copied into
    /// the view and then given the band's axis and width.
    /// </summary>
    private bool TryCreateInsulation(HatchArea hatch)
    {
        var a = _toModel(hatch.BandStart);
        var b = _toModel(hatch.BandEnd);
        if (a.DistanceTo(b) < _doc.Application.ShortCurveTolerance) return false;

        try
        {
            var proto = GetInsulationPrototype();
            if (proto == null) return false;

            var copyId = ElementTransformUtils.CopyElement(_doc, proto.Id, XYZ.Zero).FirstOrDefault();
            if (copyId == null || _doc.GetElement(copyId) is not { Location: LocationCurve loc } copy) return false;
            loc.Curve = Line.CreateBound(a, b);
            copy.get_Parameter(BuiltInParameter.INSULATION_WIDTH)?.Set(hatch.BandWidthMm * _scale * MmToFeet);
            _report.Insulations++;
            return true;
        }
        catch (Exception ex)
        {
            _report.Messages.Add("Insulation could not be created (" + ex.Message + "); drawn as filled region.");
            return false;
        }
    }

    private Element? GetInsulationPrototype()
    {
        if (_insulationLookupDone) return _insulationPrototype;
        _insulationLookupDone = true;

        // An insulation already in this view can be copied in place.
        var inView = new FilteredElementCollector(_doc, _view.Id).OfCategory(BuiltInCategory.OST_InsulationLines)
            .WhereElementIsNotElementType().FirstElement();
        if (inView != null) return _insulationPrototype = inView;

        var source = new FilteredElementCollector(_doc).OfCategory(BuiltInCategory.OST_InsulationLines)
            .WhereElementIsNotElementType()
            .FirstOrDefault(e => e.OwnerViewId != ElementId.InvalidElementId && e.Location is LocationCurve);
        if (source == null)
        {
            _report.Messages.Add("No insulation found in the model to copy: draw one insulation in any view of the template, then import again. Insulation bands were drawn as filled regions.");
            return null;
        }

        var sourceView = (View)_doc.GetElement(source.OwnerViewId);
        var copied = ElementTransformUtils.CopyElements(sourceView, new List<ElementId> { source.Id }, _view, Transform.Identity, new CopyPasteOptions());
        var protoId = copied.FirstOrDefault();
        _insulationPrototype = protoId == null ? null : _doc.GetElement(protoId);
        _createdPrototype = _insulationPrototype;
        return _insulationPrototype;
    }

    private Element? _createdPrototype;

    /// <summary>Deletes the helper copy used as prototype, if it was not reused.</summary>
    public void Finish()
    {
        if (_createdPrototype != null && _createdPrototype.IsValidObject)
            _doc.Delete(_createdPrototype.Id);
    }
}

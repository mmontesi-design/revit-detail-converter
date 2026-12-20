# Architecture

```
PDF / image ──► Reader ──► DetailDrawing (neutral model, paper mm) ──► Cleanup / Recognition ──► Revit writer
                 │                                                        │                         │
           PdfVectorReader                                         SegmentCleanup             DetailWriter
           (later: RasterReader)                                   (later: hatches,           + MappingProfile
                                                                    insulation, dims)
```

## 1. Reader (`Core/Pdf/PdfVectorReader.cs`)

It interprets the page content stream itself instead of relying on PdfPig's high-level paths, because:

- **Line widths** must be multiplied by the current transformation matrix (ArchiCAD PDFs use a
  mm-based CTM, so the raw `w` operand alone is wrong by a factor of 2.83).
- **Clip paths** are kept. CAD programs draw hatches as long parallel lines clipped by the boundary of
  the hatched area. The reader cuts the lines to the clip and records the clip on each segment
  (`Segment.ClipId`), which is the starting point for hatch recognition.

Curves are flattened to short segments (`CurveId` groups them). Text letters are joined into lines
with position, rotation, em size and an estimated cap height (0.716 × em for Arial/Helvetica), which is
what Revit calls "Text Size".

## 2. Neutral model (`Core/Model`)

`DetailDrawing` holds `Segments`, `Fills`, `Texts` and `Clips`, all in paper millimetres with origin
at the lower-left corner of the page. It has no Revit dependency, so it can be unit-tested and
previewed (SVG) on any machine.

## 3. Cleanup (`Core/Processing/SegmentCleanup.cs`)

- removes zero-length and duplicate segments (ArchiCAD exports many);
- joins collinear touching pieces with the same style and clip;
- rebuilds dashed lines that were exported as separate dashes (regular dash/gap rhythm, also
  dash-dot) into one segment with a `DashPattern`.

## 4. Revit writer (`Revit/Services/DetailWriter.cs`)

- one `TransactionGroup`, so a whole import is a single *Undo*;
- lines are created in batches with `NewDetailCurveArray`, grouped by style;
- line style per class: rule from `mapping.json`, otherwise an automatic `DC_` subcategory of
  *Lines* with a pen chosen by width, the line colour and an automatic line pattern for dashes;
- solid fills become `FilledRegion`s with a solid type of the same colour and invisible boundary;
  white fills are skipped by default (they are masking in the source);
- text notes use the mapped type or the existing type with the closest size.

## Findings from the reference PDFs (ArchiCAD, 9 sheets)

- All vector, no images; sheets A2–A0 with several details, title block and legend → the user must
  limit the import to one detail (crop). A visual area picker is the next UI step.
- 9 distinct pens from 0.05 to 0.70 mm; greys used for secondary lines.
- Dashed lines are exploded into segments (no PDF dash arrays).
- Hatches are stroked lines clipped by the area; dimensions are lines + text.

## Roadmap

1. **Area picker**: page preview in the dialog, drag a rectangle around the detail; read the scale
   from the detail title ("… 1:5").
2. **Hatch recognition**: group segments by clip region, detect families of parallel equidistant
   lines (angle, spacing, cross-hatch) and replace them with one filled region of the matching office
   type (`Beton - Stahlbeton`, `Holz`, `Rigid Insulation`, ArchiCAD `SCHATT*`/`DAEMM*` patterns).
3. **Insulation**: detect zig-zag/loop bands and create Revit insulation (needs an existing instance
   to copy; the API has no direct constructor).
4. **Dimensions**: rebuild linear dimensions from extension lines, ticks and texts.
5. **Raster input**: scans and images via vectorisation and OCR.

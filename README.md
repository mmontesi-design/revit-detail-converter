# Revit Detail Converter

Revit add-in (Revit 2026 and 2027) that converts construction details from **vector PDF** into native
Revit 2D elements: detail lines with line styles, filled regions and text notes. It targets detail views
at 1:20, 1:10 and 1:5.

> Status: **v0.2**. Vector PDF only. Hatches become filled regions, cross-hatched bands become
> insulation. Dimensions and raster images (scans) are planned; see [docs/architecture.md](docs/architecture.md).

## Images and scans (v0.3)

The same **Import Detail** button accepts JPG/PNG/BMP images and scanned PDFs. The image is vectorised
(lines with width classes, solid and grey fills, hatches, text via bundled Tesseract OCR deu/eng/ita).
Give the image width on paper (e.g. 420 mm for A3 landscape) so the scale is right. Results are less
precise than vector PDFs: review after import.

## What it does today

Ribbon tab **Detail Converter**:

| Button | What it does |
|---|---|
| **Import PDF Detail** | Reads one PDF page (or an area of it) and draws it in a new drafting view or the active view: detail lines per line width/colour/dash, hatches as filled regions with a matching drafting pattern, cross-hatched bands as insulation, solid fills as filled regions with invisible boundaries, and texts as text notes with the closest text type. |
| **Export Standards** | Writes the line styles, line patterns, fill patterns, filled region types, text types, dimension types and detail items of the open model to `Documents\DetailConverter\standards-<model>.json`. |
| **Mapping Folder** | Opens `%APPDATA%\DetailConverter`, which holds `mapping.json`. |

### Mapping to office standards

The first import of a PDF creates automatic styles named `DC_<width>` (for example `DC_0.13`,
`DC_0.10_dash_4.5-1.5_#7F7F7F`, `DC_Solid_000000`) and writes one rule per class to `mapping.json`.
Replace the Revit names in the rules with your office styles and import again:

```json
"LineRules": [
  { "WidthMm": 0.13, "Color": "#000000", "Dash": "solid", "LineStyle": "Thin Lines" },
  { "WidthMm": 0.35, "Color": "#000000", "Dash": "solid", "LineStyle": "Wide Lines" }
],
"FillRules": [ { "Color": "#000000", "FilledRegionType": "Solid Fill - Black" } ],
"TextRules": [ { "HeightMm": 2.0, "TextNoteType": "2.00_ArialN_T_mm" } ],
"IgnoreLineColors": [ "#FF0000" ]
```

`Color` and `Dash` can be left out (`null`) to match any colour or dash.

Hatches are identified by a signature made of their line families, `angle/spacing` in paper mm, for
example `45/3.00+135/3.00` (cross hatch) or `135/2.50x2(0.50)` (paired lines). The add-in first looks
for a filled region type of the model whose drafting pattern has the same families, otherwise it
creates `HA_Hatch_…`. Rules let you choose the type, force or forbid insulation, or keep the lines:

```json
"HatchRules": [
  { "Signature": "45/3.00+135/3.00", "FilledRegionType": "Dämmung 2", "Insulation": true },
  { "Signature": "0/0.24", "Convert": false }
],
"InsulationFromCrossHatchBands": true
```

Insulation needs one existing insulation element in the model (the API cannot create one from
scratch); it is copied and given the band's axis and width.

## Install

Download the package (GitHub → Actions → latest run → artifact *DetailConverter*), unzip it,
right-click `install.ps1` → *Run with PowerShell*, restart Revit. Details in
[deploy/README-install.txt](deploy/README-install.txt).

## Build

Requires the .NET 10 SDK (it also builds the .NET 8 target for Revit 2026). Revit itself is not
needed to build: the Revit API comes from the reference-only `Nice3point.Revit.Api.*` packages.

```bash
dotnet test tests/DetailConverter.Core.Tests     # unit tests of the PDF reader and cleanup
./deploy/package.sh                              # builds both Revit versions -> artifacts/*.zip
```

`src/DetailConverter.Cli` is a developer tool that runs the same reader outside Revit and writes a
report and an SVG preview:

```bash
dotnet run --project src/DetailConverter.Cli -- detail.pdf --crop 0,282,250,138 --svg out.svg --by-class
```

## Projects

| Project | Target | Content |
|---|---|---|
| `DetailConverter.Core` | net8.0 / net10.0 | Revit-independent: PDF reader, geometry, cleanup, mapping profile, SVG export |
| `DetailConverter.Revit` | net8.0-windows (2026), net10.0-windows (2027) | Ribbon, commands, dialog, writer of Revit elements |
| `DetailConverter.Cli` | net10.0 | Command-line preview tool |
| `DetailConverter.Core.Tests` | net10.0 | xUnit tests |

Never commit project drawings or Revit models (`.gitignore` excludes `*.rvt`, `*.rfa`, `samples/`).

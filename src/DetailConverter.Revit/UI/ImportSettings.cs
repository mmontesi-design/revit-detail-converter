using System.Text.Json;

namespace DetailConverter.Revit.UI;

/// <summary>Choices made in the import dialog; the last ones are remembered between sessions.</summary>
public sealed class ImportSettings
{
    /// <summary>PDF or image file (the name is kept for compatibility with saved settings).</summary>
    public string PdfPath { get; set; } = "";

    /// <summary>For images: width of the whole image on paper, in mm (e.g. 420 for A3 landscape).</summary>
    public double PaperWidthMm { get; set; } = 420;

    /// <summary>For images and scanned PDFs: read texts with OCR.</summary>
    public bool UseOcr { get; set; } = true;

    public static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif" };

    public bool IsImage => ImageExtensions.Contains(Path.GetExtension(PdfPath).ToLowerInvariant());
    public int Page { get; set; } = 1;
    public int Scale { get; set; } = 5;

    public bool UseCrop { get; set; }
    public double CropX { get; set; }
    public double CropY { get; set; }
    public double CropWidth { get; set; } = 200;
    public double CropHeight { get; set; } = 150;

    public bool ImportLines { get; set; } = true;
    public bool ImportFills { get; set; } = true;
    public bool ImportTexts { get; set; } = true;
    public bool RebuildDashes { get; set; } = true;
    public bool RecognizeHatches { get; set; } = true;
    public bool InsulationFromBands { get; set; } = true;
    public bool NewDraftingView { get; set; } = true;

    public static ImportSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<ImportSettings>(File.ReadAllText(path)) ?? new ImportSettings();
        }
        catch
        {
            // Corrupt settings are ignored.
        }
        return new ImportSettings();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

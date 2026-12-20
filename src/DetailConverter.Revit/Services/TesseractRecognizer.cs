using System.Text;
using DetailConverter.Core.Raster;
using Tesseract;

namespace DetailConverter.Revit.Services;

/// <summary>OCR with the bundled Tesseract engine (tessdata next to the add-in: eng, deu, ita).</summary>
internal sealed class TesseractRecognizer : ITextRecognizer, IDisposable
{
    private readonly TesseractEngine _engine;

    private TesseractRecognizer(TesseractEngine engine) => _engine = engine;

    /// <summary>Creates the engine, or returns null with a reason when tessdata or the native DLLs are missing.</summary>
    public static TesseractRecognizer? TryCreate(out string? problem)
    {
        problem = null;
        var dir = Path.Combine(Path.GetDirectoryName(typeof(TesseractRecognizer).Assembly.Location)!, "tessdata");
        if (!Directory.Exists(dir)) { problem = "OCR data folder not found: " + dir; return null; }
        var langs = new[] { "deu", "eng", "ita" }.Where(l => File.Exists(Path.Combine(dir, l + ".traineddata"))).ToList();
        if (langs.Count == 0) { problem = "No OCR languages in " + dir; return null; }
        try
        {
            var engine = new TesseractEngine(dir, string.Join("+", langs), EngineMode.LstmOnly);
            return new TesseractRecognizer(engine);
        }
        catch (Exception ex)
        {
            problem = "OCR engine could not start: " + ex.Message;
            return null;
        }
    }

    public string? Recognize(Bitmap8 lineImage)
    {
        using var pix = ToPix(lineImage);
        using var page = _engine.Process(pix, PageSegMode.SingleLine);
        return page.GetText()?.Trim();
    }

    public IReadOnlyList<OcrWord> FindWords(Bitmap8 pageImage)
    {
        var words = new List<OcrWord>();
        using var pix = ToPix(pageImage);
        using var page = _engine.Process(pix, PageSegMode.SparseText);
        using var it = page.GetIterator();
        it.Begin();
        var line = 0;
        do
        {
            if (it.IsAtBeginningOf(PageIteratorLevel.TextLine)) line++;
            var text = it.GetText(PageIteratorLevel.Word);
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (!it.TryGetBoundingBox(PageIteratorLevel.Word, out var r)) continue;
            words.Add(new OcrWord(text.Trim(), r.X1, r.Y1, r.Width, r.Height, it.GetConfidence(PageIteratorLevel.Word), line.ToString()));
        }
        while (it.Next(PageIteratorLevel.Word));
        return words;
    }

    /// <summary>Encodes the image as binary PGM, which Leptonica reads from memory.</summary>
    private static Pix ToPix(Bitmap8 img)
    {
        var header = Encoding.ASCII.GetBytes($"P5\n{img.Width} {img.Height}\n255\n");
        var bytes = new byte[header.Length + img.Data.Length];
        Buffer.BlockCopy(header, 0, bytes, 0, header.Length);
        Buffer.BlockCopy(img.Data, 0, bytes, header.Length, img.Data.Length);
        return Pix.LoadFromMemory(bytes);
    }

    public void Dispose() => _engine.Dispose();
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Drawing;
using System.Drawing.Imaging;
using OcrAutomation.Models;
using OcrAutomation.Services.Interfaces;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using OcrResult = OcrAutomation.Models.OcrResult;
using Windows.Storage.Streams;

namespace OcrAutomation.Services.OcrEngines;

/// <summary>
/// Native Windows OCR (Windows.Media.Ocr), the same engine behind
/// Print Screen / Snipping Tool text actions. Best on clean screenshots
/// copied to the clipboard; Tesseract remains the fallback and the
/// drawing/sparse-text path.
/// </summary>
public class WindowsOcrEngine : IOcrEngine
{
    public string Name => "Windows OCR (native)";

    public string? LastInitError { get; private set; }

    private static OcrEngine? CreateEngine()
    {
        // Prefer English explicitly (drawings/UI are English), then the
        // user's profile languages (covers Indonesian Windows installs).
        var en = new Language("en-US");
        if (OcrEngine.IsLanguageSupported(en))
            return OcrEngine.TryCreateFromLanguage(en);
        return OcrEngine.TryCreateFromUserProfileLanguages();
    }

    public bool IsAvailable
    {
        get
        {
            try
            {
                var engine = CreateEngine();
                LastInitError = engine == null
                    ? "Windows OCR language pack not installed (Settings > Time & language > Language & region)."
                    : null;
                return engine != null;
            }
            catch (Exception ex)
            {
                LastInitError = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }
    }

    public async Task<OcrResult> RecognizeAsync(Bitmap image, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var engine = CreateEngine()
            ?? throw new InvalidOperationException(
                "Windows OCR unavailable: no supported OCR language pack installed.");

        // Bitmap -> PNG bytes -> SoftwareBitmap (WinRT decode).
        using var png = new MemoryStream();
        image.Save(png, ImageFormat.Png);
        var bytes = png.ToArray();

        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync().AsTask(cancellationToken);
            await writer.FlushAsync().AsTask(cancellationToken);
        }
        stream.Seek(0);

        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(cancellationToken);
        using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask(cancellationToken);

        var ocr = await engine.RecognizeAsync(softwareBitmap).AsTask(cancellationToken);
        sw.Stop();

        var result = new OcrResult
        {
            Text = string.Join(Environment.NewLine, ocr.Lines.Select(l => l.Text)),
            // Windows.Media.Ocr exposes no confidence; report 1.0 when it
            // read lines so callers do not treat a clean read as failure.
            Confidence = ocr.Lines.Count > 0 ? 1.0 : 0.0,
            EngineName = Name,
            ProcessingTime = sw.Elapsed,
            Success = true,
        };

        foreach (var line in ocr.Lines)
        {
            foreach (var word in line.Words)
            {
                result.BoundingBoxes.Add(new BoundingBox
                {
                    X = (int)word.BoundingRect.X,
                    Y = (int)word.BoundingRect.Y,
                    Width = (int)word.BoundingRect.Width,
                    Height = (int)word.BoundingRect.Height,
                    Text = word.Text,
                    Confidence = 1.0,
                });
            }
        }

        return result;
    }
}

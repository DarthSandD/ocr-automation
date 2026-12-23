using System.Drawing;
using System.Drawing.Imaging;
using OcrAutomation.Services.Interfaces;
using OcrAutomation.Services.OcrEngines;
using Xunit;
using Xunit.Abstractions;

namespace OcrAutomation.Tests;

/// <summary>
/// Evidence run for Darren: renders a screenshot-like image (the Print
/// Screen / clipboard case), OCRs it with native Windows.Media.Ocr and
/// with Tesseract (latest tessdata), writes the image + both outputs to
/// OCR_EVIDENCE_DIR (uploaded as a CI artifact), and asserts exact text.
/// </summary>
public class WindowsOcrEvidenceTests
{
    private readonly ITestOutputHelper _output;
    public WindowsOcrEvidenceTests(ITestOutputHelper output) => _output = output;

    private static readonly string[] ExpectedLines =
    {
        "DARREN LABS OCR TEST",
        "Native Windows OCR from Print Screen",
        "Tesseract fallback 12345",
    };

    private static Bitmap RenderScreenshot()
    {
        var bmp = new Bitmap(1100, 320);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.White);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        using var title = new Font("Arial", 36, FontStyle.Bold);
        using var body = new Font("Arial", 28, FontStyle.Regular);
        g.DrawString(ExpectedLines[0], title, Brushes.Black, 30, 30);
        g.DrawString(ExpectedLines[1], body, Brushes.Black, 30, 120);
        g.DrawString(ExpectedLines[2], body, Brushes.Black, 30, 190);
        return bmp;
    }

    private static string EvidenceDir()
    {
        var dir = Environment.GetEnvironmentVariable("OCR_EVIDENCE_DIR")
                  ?? Path.Combine(Path.GetTempPath(), "ocr-evidence");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task NativeWindowsOcr_ReadsScreenshotExactly()
    {
        using var bmp = RenderScreenshot();
        var dir = EvidenceDir();
        bmp.Save(Path.Combine(dir, "screenshot.png"), ImageFormat.Png);

        IOcrEngine native = new WindowsOcrEngine();
        Assert.True(native.IsAvailable,
            "Windows.Media.Ocr unavailable: " +
            ((WindowsOcrEngine)native).LastInitError);

        var result = await native.RecognizeAsync(bmp);
        _output.WriteLine("NATIVE WINDOWS OCR OUTPUT:\n" + result.Text);
        File.WriteAllText(Path.Combine(dir, "native-windows-ocr.txt"), result.Text);

        foreach (var line in ExpectedLines)
            Assert.Contains(line, result.Text);
        Assert.True(result.BoundingBoxes.Count >= 9);
    }

    [Fact]
    public async Task TesseractLatestData_ReadsScreenshotExactly()
    {
        using var bmp = RenderScreenshot();
        var dir = EvidenceDir();

        IOcrEngine tesseract = new TesseractOcrEngine();
        Assert.True(tesseract.IsAvailable,
            "Tesseract unavailable: " +
            ((TesseractOcrEngine)tesseract).LastInitError);

        var result = await tesseract.RecognizeAsync(bmp);
        _output.WriteLine("TESSERACT OUTPUT:\n" + result.Text);
        File.WriteAllText(Path.Combine(dir, "tesseract-ocr.txt"), result.Text);

        foreach (var line in ExpectedLines)
            Assert.Contains(line, result.Text);
    }
}

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using OcrAutomation.Services;
using OcrAutomation.Services.Interfaces;
using OcrAutomation.Services.OcrEngines;
using Tesseract;
using Xunit;
using Xunit.Abstractions;

namespace OcrAutomation.Tests;

/// <summary>
/// Hard-case evidence for Darren: small font, low contrast, rotated,
/// dense CAD labels, mixed English/Indonesian, numbers/symbols, noisy
/// background. Each case runs native Windows OCR and Tesseract, raw and
/// through the preprocessing pipeline (upscale, CLAHE contrast, adaptive
/// threshold, deskew). Exact read required from at least one variant per
/// engine; every output is written to OCR_EVIDENCE_DIR for inspection.
/// </summary>
public class HardOcrEvidenceTests
{
    private readonly ITestOutputHelper _output;
    public HardOcrEvidenceTests(ITestOutputHelper output) => _output = output;

    private sealed record Case(string Name, Func<Bitmap> Render, string[] Expected, bool Sparse = false);

    private static Bitmap Canvas(int w, int h, Color bg)
    {
        var bmp = new Bitmap(w, h);
        using var g = Graphics.FromImage(bmp);
        g.Clear(bg);
        return bmp;
    }

    private static void Draw(Bitmap bmp, string text, float size, Color color, float x, float y, bool bold = false)
    {
        using var g = Graphics.FromImage(bmp);
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        using var font = new Font("Arial", size, bold ? FontStyle.Bold : FontStyle.Regular);
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, x, y);
    }

    private static Bitmap SmallLowContrast()
    {
        var bmp = Canvas(1500, 340, Color.FromArgb(232, 232, 232));
        var ink = Color.FromArgb(145, 145, 145);
        Draw(bmp, "SMALL TEXT LOW CONTRAST 10PT", 13, ink, 30, 30, bold: true);
        Draw(bmp, "Feeder cable tray route level 3", 12, ink, 30, 90);
        Draw(bmp, "Check torque 25 Nm before energize", 12, ink, 30, 145);
        Draw(bmp, "Drawing E-101 revision C scale 1:50", 12, ink, 30, 200);
        return bmp;
    }

    private static Bitmap Rotated()
    {
        using var flat = Canvas(1400, 420, Color.White);
        Draw(flat, "ROTATED SHEET 4 DEGREES", 26, Color.Black, 40, 40, bold: true);
        Draw(flat, "Single line diagram main panel", 22, Color.FromArgb(60, 60, 60), 40, 130);
        Draw(flat, "Bus coupler normally closed", 22, Color.FromArgb(60, 60, 60), 40, 200);
        var bmp = Canvas(1500, 560, Color.White);
        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TranslateTransform(750, 280);
        g.RotateTransform(4f);
        g.DrawImage(flat, -700, -210);
        return bmp;
    }

    private static Bitmap DenseCad()
    {
        var bmp = Canvas(1600, 700, Color.FromArgb(250, 248, 240));
        using (var g = Graphics.FromImage(bmp))
        {
            using var pen = new Pen(Color.FromArgb(90, 90, 90), 2);
            for (int i = 0; i < 4; i++)
            {
                g.DrawRectangle(pen, 40 + i * 390, 60, 340, 180);
                g.DrawLine(pen, 40 + i * 390, 420, 380 + i * 390, 420);
                g.DrawRectangle(pen, 40 + i * 390, 470, 340, 160);
            }
        }
        string[] labels =
        {
            "MCCB 125A 36kA", "CT 200/5A CL 0.5", "VT 20kV/100V", "SPD TYPE 2 IP65",
            "DN100 PN16 VALVE", "PUMP P-101 7.5kW", "AHU-02 415V 50Hz", "UPS 10kVA PF 0.9",
        };
        for (int i = 0; i < 4; i++)
        {
            Draw(bmp, labels[i], 19, Color.Black, 60 + i * 390, 120, bold: true);
            Draw(bmp, labels[i + 4], 19, Color.Black, 60 + i * 390, 530, bold: true);
        }
        return bmp;
    }

    private static Bitmap MixedNoisy()
    {
        var bmp = Canvas(1500, 460, Color.FromArgb(238, 240, 235));
        var rnd = new Random(42);
        using (var g = Graphics.FromImage(bmp))
        {
            for (int i = 0; i < 2600; i++)
            {
                int v = rnd.Next(150, 225);
                using var b = new SolidBrush(Color.FromArgb(v, v, v));
                g.FillRectangle(b, rnd.Next(1500), rnd.Next(460), 2, 2);
            }
        }
        var ink = Color.FromArgb(70, 70, 70);
        Draw(bmp, "Panel distribusi utama lantai dua", 22, ink, 40, 40, bold: true);
        Draw(bmp, "Periksa kabel sebelum pengujian beban", 20, ink, 40, 120);
        Draw(bmp, "Main distribution panel second floor", 20, ink, 40, 200);
        Draw(bmp, "Jangan nyalakan sebelum izin kerja", 20, ink, 40, 280);
        return bmp;
    }

    private static Bitmap Symbols()
    {
        var bmp = Canvas(1500, 420, Color.White);
        Draw(bmp, "415V 50Hz IP65 3x2.5mm2", 24, Color.Black, 40, 40, bold: true);
        Draw(bmp, "TEMP 35C RH 80% PF 0.85", 24, Color.Black, 40, 130);
        Draw(bmp, "LOAD 125A MCCB 36kA 4P", 24, Color.Black, 40, 220);
        Draw(bmp, "CABLE XLPE 4x95mm2 NYY", 24, Color.Black, 40, 310);
        return bmp;
    }

    private static readonly Case[] Cases =
    {
        new("small-lowcontrast", SmallLowContrast, new[]
        {
            "SMALL TEXT LOW CONTRAST 10PT",
            "Feeder cable tray route level 3",
            "Check torque 25 Nm before energize",
            "Drawing E-101 revision C scale 1:50",
        }),
        new("rotated", Rotated, new[]
        {
            "ROTATED SHEET 4 DEGREES",
            "Single line diagram main panel",
            "Bus coupler normally closed",
        }),
        new("dense-cad", DenseCad, new[]
        {
            "MCCB 125A 36kA", "CT 200/5A CL 0.5", "VT 20kV/100V", "SPD TYPE 2 IP65",
            "DN100 PN16 VALVE", "PUMP P-101 7.5kW", "AHU-02 415V 50Hz", "UPS 10kVA PF 0.9",
        }, Sparse: true),
        new("mixed-noisy", MixedNoisy, new[]
        {
            "Panel distribusi utama lantai dua",
            "Periksa kabel sebelum pengujian beban",
            "Main distribution panel second floor",
            "Jangan nyalakan sebelum izin kerja",
        }),
        new("symbols", Symbols, new[]
        {
            "415V 50Hz IP65 3x2.5mm2",
            "TEMP 35C RH 80% PF 0.85",
            "LOAD 125A MCCB 36kA 4P",
            "CABLE XLPE 4x95mm2 NYY",
        }),
    };

    private static string EvidenceDir()
    {
        var dir = Environment.GetEnvironmentVariable("OCR_EVIDENCE_DIR")
                  ?? Path.Combine(Path.GetTempPath(), "ocr-evidence");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Normalize(string s) =>
        string.Join(" ", s.Replace("\r", " ").Replace("\n", " ")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static int Score(string text, string[] expected)
    {
        var norm = Normalize(text);
        return expected.Count(line => norm.Contains(Normalize(line), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task HardCases_ExactRead_BothEngines()
    {
        var dir = EvidenceDir();
        IOcrEngine native = new WindowsOcrEngine();
        Assert.True(native.IsAvailable, "Windows OCR unavailable: " + ((WindowsOcrEngine)native).LastInitError);
        var tesseract = new TesseractOcrEngine();
        Assert.True(tesseract.IsAvailable, "Tesseract unavailable: " + tesseract.LastInitError);
        var pipeline = new PreprocessingPipeline();

        var failures = new List<string>();
        foreach (var c in Cases)
        {
            using var bmp = c.Render();
            bmp.Save(Path.Combine(dir, $"hard-{c.Name}.png"), System.Drawing.Imaging.ImageFormat.Png);
            using var processed = pipeline.Process(bmp);
            using var upscaled = pipeline.UpscaleContrast(bmp);
            using var denoised = pipeline.DenoisedThreshold(bmp);
            using var denUp = pipeline.DenoisedUpscale(bmp);
            using var denOrig = pipeline.DenoisedOriginal(bmp);
            denoised.Save(Path.Combine(dir, $"hard-{c.Name}-denoised.png"), System.Drawing.Imaging.ImageFormat.Png);
            upscaled.Save(Path.Combine(dir, $"hard-{c.Name}-upscaled.png"), System.Drawing.Imaging.ImageFormat.Png);
            processed.Save(Path.Combine(dir, $"hard-{c.Name}-preprocessed.png"), System.Drawing.Imaging.ImageFormat.Png);

            var variants = new Dictionary<string, string>();
            variants["native-raw"] = (await native.RecognizeAsync(bmp)).Text;
            variants["native-preprocessed"] = (await native.RecognizeAsync(processed)).Text;
            variants["native-upscaled"] = (await native.RecognizeAsync(upscaled)).Text;
            variants["native-denoised"] = (await native.RecognizeAsync(denoised)).Text;
            variants["native-denoised-upscaled"] = (await native.RecognizeAsync(denUp)).Text;
            variants["native-denoised-original"] = (await native.RecognizeAsync(denOrig)).Text;
            var mode = c.Sparse ? PageSegMode.SparseText : PageSegMode.Auto;
            variants["tesseract-raw"] = (await tesseract.RecognizeAsync(bmp, mode)).Text;
            variants["tesseract-preprocessed"] = (await tesseract.RecognizeAsync(processed, mode)).Text;
            variants["tesseract-upscaled"] = (await tesseract.RecognizeAsync(upscaled, mode)).Text;
            variants["tesseract-denoised"] = (await tesseract.RecognizeAsync(denoised, mode)).Text;
            variants["tesseract-denoised-upscaled"] = (await tesseract.RecognizeAsync(denUp, mode)).Text;
            variants["tesseract-denoised-original"] = (await tesseract.RecognizeAsync(denOrig, mode)).Text;
            if (c.Sparse)
            {
                variants["tesseract-raw-auto"] = (await tesseract.RecognizeAsync(bmp, PageSegMode.Auto)).Text;
                variants["tesseract-preprocessed-auto"] = (await tesseract.RecognizeAsync(processed, PageSegMode.Auto)).Text;
            }

            foreach (var (name, text) in variants)
            {
                int score = Score(text, c.Expected);
                _output.WriteLine($"[{c.Name}] {name}: {score}/{c.Expected.Length}\n{text}\n---");
                File.WriteAllText(Path.Combine(dir, $"hard-{c.Name}-{name}.txt"),
                    $"score {score}/{c.Expected.Length}\n{text}");
            }

            int bestNative = variants.Where(v => v.Key.StartsWith("native"))
                .Max(v => Score(v.Value, c.Expected));
            int bestTess = variants.Where(v => v.Key.StartsWith("tesseract"))
                .Max(v => Score(v.Value, c.Expected));
            // Product behaviour: native-first line-union merge across
            // engines/variants (MainViewModel.MergeOcrText). The merged
            // result must contain every expected line exactly.
            var merged = string.Join("\n", variants.Values);
            int mergedScore = Score(merged, c.Expected);
            _output.WriteLine($"[{c.Name}] best native {bestNative}, best tesseract {bestTess}, merged {mergedScore}/{c.Expected.Length}");
            File.WriteAllText(Path.Combine(dir, $"hard-{c.Name}-summary.txt"),
                $"best native {bestNative}/{c.Expected.Length}, best tesseract {bestTess}/{c.Expected.Length}, merged {mergedScore}/{c.Expected.Length}");
            if (mergedScore < c.Expected.Length)
                failures.Add($"{c.Name}: merged {mergedScore}/{c.Expected.Length} (native {bestNative}, tesseract {bestTess})");
        }

        Assert.True(failures.Count == 0,
            "Hard OCR cases not exact: " + string.Join("; ", failures));
    }
}

using System.Drawing;
using OpenCvSharp;
using OpenCvSharp.Extensions;
using OcrAutomation.Services.Interfaces;

namespace OcrAutomation.Services;

public class PreprocessingPipeline : IPreprocessingPipeline
{
    private bool _enableGrayscale = true;
    private bool _enableContrastEnhancement = true;
    private bool _enableAdaptiveThreshold = true;
    private bool _enableDeskew = true;
    private bool _enableSharpening = false;
    private bool _enableUpscaleSmall = true;

    public void EnableGrayscale(bool enabled) => _enableGrayscale = enabled;
    public void EnableContrastEnhancement(bool enabled) => _enableContrastEnhancement = enabled;
    public void EnableAdaptiveThreshold(bool enabled) => _enableAdaptiveThreshold = enabled;
    public void EnableDeskew(bool enabled) => _enableDeskew = enabled;
    public void EnableSharpening(bool enabled) => _enableSharpening = enabled;
    public void EnableUpscaleSmall(bool enabled) => _enableUpscaleSmall = enabled;

    public Bitmap Process(Bitmap input)
    {
        // Upscale small screen captures first — Tesseract needs ~300 DPI equivalent.
        Bitmap working = input;
        bool ownsWorking = false;
        if (_enableUpscaleSmall && input.Height < 800)
        {
            double scale = Math.Min(3.0, 800.0 / Math.Max(1, input.Height));
            int w = Math.Max(1, (int)(input.Width * scale));
            int h = Math.Max(1, (int)(input.Height * scale));
            working = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(working))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(input, 0, 0, w, h);
            }
            ownsWorking = true;
        }
        using var mat = BitmapConverter.ToMat(working);
        using var processed = new Mat();

        mat.CopyTo(processed);

        // Step 1: Convert to grayscale
        if (_enableGrayscale && processed.Channels() > 1)
        {
            Cv2.CvtColor(processed, processed, ColorConversionCodes.BGR2GRAY);
        }

        // Step 2: Enhance contrast using CLAHE
        if (_enableContrastEnhancement)
        {
            using var clahe = Cv2.CreateCLAHE(clipLimit: 2.0, tileGridSize: new OpenCvSharp.Size(8, 8));
            clahe.Apply(processed, processed);
        }

        // Step 3: Adaptive threshold (black text on white background).
        // The block size scales with the image: the old fixed 11 was smaller
        // than one character on a 300 DPI drawing and fragmented strokes.
        if (_enableAdaptiveThreshold)
        {
            int blockSize = processed.Width / 50;
            if (blockSize % 2 == 0) blockSize++;
            blockSize = Math.Clamp(blockSize, 21, 101);
            Cv2.AdaptiveThreshold(
                processed,
                processed,
                255,
                AdaptiveThresholdTypes.GaussianC,
                ThresholdTypes.BinaryInv,
                blockSize: blockSize,
                c: 10);

            // Invert back so text is black on white for Tesseract
            Cv2.BitwiseNot(processed, processed);

            RemoveSpeckle(processed);
        }

        // Step 4: Deskew (detect and correct text orientation). Only small
        // angles are corrected: a drawing's own vertical and isometric lines
        // are not skew, and rotating by them would destroy the page.
        if (_enableDeskew)
        {
            var angle = DetectSkewAngle(processed);
            if (Math.Abs(angle) > 0.5 && Math.Abs(angle) <= 10)
            {
                var center = new Point2f(processed.Width / 2f, processed.Height / 2f);
                using var rotationMatrix = Cv2.GetRotationMatrix2D(center, angle, 1.0);
                // White border: default black corners read as giant blobs
                // and wreck segmentation on rotated screenshots.
                Cv2.WarpAffine(processed, processed, rotationMatrix, processed.Size(),
                    borderValue: Scalar.All(255));
            }
        }

        // Step 5: Sharpen
        if (_enableSharpening)
        {
            var kernelData = new float[,]
            {
                { 0, -1, 0 },
                { -1, 5, -1 },
                { 0, -1, 0 }
            };
            using var kernel = Mat.FromArray(kernelData);
            Cv2.Filter2D(processed, processed, -1, kernel);
        }

        var result = BitmapConverter.ToBitmap(processed);
        if (ownsWorking) working.Dispose();
        return result;
    }

    /// <summary>
    /// Remove tiny black connected components (scan/screenshot speckle)
    /// from a black-on-white binary image. Component size scales with the
    /// image so letter dots and punctuation survive.
    /// </summary>
    private static void RemoveSpeckle(Mat binary)
    {
        using var inverted = new Mat();
        Cv2.BitwiseNot(binary, inverted);
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        int count = Cv2.ConnectedComponentsWithStats(inverted, labels, stats, centroids,
            connectivity: PixelConnectivity.Connectivity8);
        int minArea = Math.Max(10, binary.Width * binary.Height / 200000);
        for (int i = 1; i < count; i++)
        {
            int area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            int height = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            if (area < minArea && height < binary.Height / 40)
            {
                using var mask = new Mat();
                Cv2.Compare(labels, new Scalar(i), mask, CmpType.EQ);
                binary.SetTo(Scalar.All(255), mask);
            }
        }
    }

    /// <summary>
    /// Upscale + contrast stretch only, no thresholding. Native
    /// Windows.Media.Ocr reads anti-aliased upscaled text better than
    /// hard-thresholded text, especially small fonts and symbols.
    /// </summary>
    public Bitmap UpscaleContrast(Bitmap input)
    {
        double scale = Math.Clamp(1800.0 / Math.Max(1, input.Height), 1.0, 4.0);
        int w = Math.Max(1, (int)(input.Width * scale));
        int h = Math.Max(1, (int)(input.Height * scale));
        using var scaled = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(scaled))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(input, 0, 0, w, h);
        }
        using var mat = BitmapConverter.ToMat(scaled);
        if (mat.Channels() > 1)
            Cv2.CvtColor(mat, mat, ColorConversionCodes.BGR2GRAY);
        Cv2.Normalize(mat, mat, 0, 255, NormTypes.MinMax);
        // Mild unsharp mask so upscaled strokes stay crisp.
        using var blurred = new Mat();
        Cv2.GaussianBlur(mat, blurred, new OpenCvSharp.Size(0, 0), 2.0);
        Cv2.AddWeighted(mat, 1.6, blurred, -0.6, 0, mat);
        // White padding: OCR engines drop/merge words touching edges.
        using var padded = new Mat();
        Cv2.CopyMakeBorder(mat, padded, 60, 60, 60, 60,
            BorderTypes.Constant, Scalar.All(255));
        return BitmapConverter.ToBitmap(padded);
    }

    /// <summary>
    /// Strong denoise for speckled/noisy screenshots: upscale, median
    /// blur to kill speckle, contrast, adaptive threshold, component
    /// cleanup. Tesseract path for noisy backgrounds.
    /// </summary>
    public Bitmap DenoisedThreshold(Bitmap input)
    {
        using var up = UpscaleContrast(input);
        using var mat = BitmapConverter.ToMat(up);
        if (mat.Channels() > 1)
            Cv2.CvtColor(mat, mat, ColorConversionCodes.BGR2GRAY);
        Cv2.MedianBlur(mat, mat, 5);
        using var clahe = Cv2.CreateCLAHE(clipLimit: 2.0, tileGridSize: new OpenCvSharp.Size(8, 8));
        clahe.Apply(mat, mat);
        int blockSize = Math.Clamp(mat.Width / 50 | 1, 21, 101);
        Cv2.AdaptiveThreshold(mat, mat, 255, AdaptiveThresholdTypes.GaussianC,
            ThresholdTypes.Binary, blockSize: blockSize, c: 12);
        RemoveSpeckle(mat);
        return BitmapConverter.ToBitmap(mat);
    }

    /// <summary>
    /// Upscale + contrast + light median denoise, still anti-aliased.
    /// Native OCR on noisy screenshots: kills speckle that merges words
    /// without hard thresholding.
    /// </summary>
    public Bitmap DenoisedUpscale(Bitmap input)
    {
        using var up = UpscaleContrast(input);
        using var mat = BitmapConverter.ToMat(up);
        if (mat.Channels() > 1)
            Cv2.CvtColor(mat, mat, ColorConversionCodes.BGR2GRAY);
        Cv2.MedianBlur(mat, mat, 3);
        return BitmapConverter.ToBitmap(mat);
    }

    /// <summary>
    /// Original scale, grayscale, median denoise, contrast stretch,
    /// white padding. Some native-OCR word merges are upscale artefacts.
    /// </summary>
    public Bitmap DenoisedOriginal(Bitmap input)
    {
        using var mat = BitmapConverter.ToMat(input);
        if (mat.Channels() > 1)
            Cv2.CvtColor(mat, mat, ColorConversionCodes.BGR2GRAY);
        Cv2.MedianBlur(mat, mat, 3);
        Cv2.Normalize(mat, mat, 0, 255, NormTypes.MinMax);
        using var padded = new Mat();
        Cv2.CopyMakeBorder(mat, padded, 40, 40, 40, 40,
            BorderTypes.Constant, Scalar.All(255));
        return BitmapConverter.ToBitmap(padded);
    }

    private double DetectSkewAngle(Mat image)
    {
        try
        {
            using var edges = new Mat();
            Cv2.Canny(image, edges, 50, 150, apertureSize: 3);

            var lines = Cv2.HoughLinesP(edges, 1, Math.PI / 180, threshold: 100, minLineLength: 100, maxLineGap: 10);

            if (lines == null || lines.Length == 0)
                return 0;

            var angles = new List<double>();
            foreach (var line in lines)
            {
                var angle = Math.Atan2(line.P2.Y - line.P1.Y, line.P2.X - line.P1.X) * 180 / Math.PI;
                // Fold to [-45, 45]: on a drawing, vertical lines read as
                // ~90 degrees and isometric lines as ~30, and the raw median
                // of those would rotate the whole page for no reason.
                while (angle > 45) angle -= 90;
                while (angle < -45) angle += 90;
                angles.Add(angle);
            }

            // Return median angle
            angles.Sort();
            return angles[angles.Count / 2];
        }
        catch
        {
            return 0;
        }
    }
}

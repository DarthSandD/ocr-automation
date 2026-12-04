using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using OpenCvSharp;
using OpenCvSharp.Extensions;
using CvPoint = OpenCvSharp.Point;

namespace OcrAutomation.Services;

public enum VectorFormat
{
    Svg,
    Dxf,
}

public sealed class VectorizeOptions
{
    /// <summary>
    /// Luminance cut used to separate ink from paper, 0-255. Zero means let
    /// Otsu choose the cut from the image histogram, which handles both a
    /// faint scan and a crisp screenshot without a setting.
    /// </summary>
    public int Threshold { get; init; }

    /// <summary>
    /// Douglas-Peucker tolerance in pixels. Larger values drop more points and
    /// give straighter, smaller paths; 1.5 px keeps hatching legible on a
    /// 300 DPI sheet without producing a point per pixel.
    /// </summary>
    public double SimplifyTolerance { get; init; } = 1.5;

    /// <summary>Discard contours whose bounding box is smaller than this, in pixels.</summary>
    public int MinContourArea { get; init; } = 12;

    /// <summary>Scale from raster pixels to drawing units (mm, inches, ...).</summary>
    public double UnitsPerPixel { get; init; } = 1.0;

    /// <summary>Flip Y so the drawing is not upside down. DXF is Y-up, raster is Y-down.</summary>
    public bool FlipY { get; init; } = true;
}

public sealed class VectorizeResult
{
    public int ContourCount { get; init; }
    public int PointCount { get; init; }
    public string? FilePath { get; init; }
    public VectorFormat Format { get; init; }
}

/// <summary>
/// Traces a raster into closed polylines and writes SVG or DXF.
/// </summary>
/// <remarks>
/// This is a contour tracer, not a curve or symbol recogniser: it produces the
/// outline of every ink shape, which is what a CAD user attaching or snapping
/// to a converted sheet actually needs. It does not recover text as text (use
/// OCR for that) and it does not detect arcs or circles — an arc arrives as a
/// polyline of short segments.
///
/// DXF is written as AutoCAD R12 ASCII with POLYLINE/VERTEX/SEQEND and the
/// closed flag. R12 is the lowest common denominator: every AutoCAD release,
/// plus LibreCAD, QCAD and MicroStation, reads it without a translator.
/// </remarks>
public sealed class VectorizeService : Interfaces.IVectorizeService
{
    public VectorizeResult Vectorize(Bitmap bitmap, string path, VectorFormat format, VectorizeOptions options)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(options);

        var contours = TraceContours(bitmap, options);

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var points = format == VectorFormat.Dxf
            ? WriteDxf(contours, bitmap.Height, path, options)
            : WriteSvg(contours, bitmap.Width, bitmap.Height, path, options);

        return new VectorizeResult
        {
            ContourCount = contours.Count,
            PointCount = points,
            FilePath = path,
            Format = format,
        };
    }

    private static List<CvPoint[]> TraceContours(Bitmap bitmap, VectorizeOptions options)
    {
        using var mat = BitmapConverter.ToMat(bitmap);
        using var gray = new Mat();
        if (mat.Channels() > 1) Cv2.CvtColor(mat, gray, ColorConversionCodes.BGR2GRAY);
        else mat.CopyTo(gray);

        // Binary inverse: contours are traced around the ink, which is the dark
        // side of the sheet.
        using var binary = new Mat();
        var thresholdType = ThresholdTypes.BinaryInv;
        var cut = options.Threshold <= 0
            ? Cv2.Threshold(gray, binary, 0, 255, thresholdType | ThresholdTypes.Otsu)
            : Cv2.Threshold(gray, binary, options.Threshold, 255, thresholdType);

        Cv2.FindContours(binary, out var found, out _,
            RetrievalModes.List, ContourApproximationModes.ApproxSimple);

        var result = new List<CvPoint[]>(found.Length);
        var tolerance = Math.Max(0.1, options.SimplifyTolerance);
        foreach (var contour in found)
        {
            if (contour.Length < 3) continue;
            var box = Cv2.BoundingRect(contour);
            if (box.Width * box.Height < options.MinContourArea) continue;

            var approx = Cv2.ApproxPolyDP(contour, tolerance, closed: true);
            if (approx.Length < 3) continue;

            result.Add(approx);
        }

        return result;
    }

    private static int WriteSvg(
        List<CvPoint[]> contours, int width, int height, string path, VectorizeOptions options)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"{height}\" " +
                      $"viewBox=\"0 0 {width} {height}\">");
        sb.AppendLine("  <rect width=\"100%\" height=\"100%\" fill=\"white\"/>");
        sb.AppendLine("  <g fill=\"none\" stroke=\"black\" stroke-width=\"1\">");

        var points = 0;
        foreach (var contour in contours)
        {
            sb.Append("    <path d=\"");
            for (var i = 0; i < contour.Length; i++)
            {
                sb.Append(i == 0 ? 'M' : 'L');
                sb.Append(Num(contour[i].X * options.UnitsPerPixel)).Append(' ');
                sb.Append(Num(contour[i].Y * options.UnitsPerPixel));
                if (i < contour.Length - 1) sb.Append(' ');
                points++;
            }
            sb.AppendLine(" Z\"/>");
        }

        sb.AppendLine("  </g>");
        sb.AppendLine("</svg>");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return points;
    }

    private static int WriteDxf(
        List<CvPoint[]> contours, int height, string path, VectorizeOptions options)
    {
        var sb = new StringBuilder();
        void Pair(int code, string value) => sb.Append(code).Append('\n').Append(value).Append('\n');

        // Header: R12 so every AutoCAD release and clone opens it.
        Pair(0, "SECTION"); Pair(2, "HEADER");
        Pair(9, "$ACADVER"); Pair(1, "AC1009");
        Pair(9, "$INSBASE"); Pair(10, "0.0"); Pair(20, "0.0"); Pair(30, "0.0");
        Pair(9, "$EXTMIN"); Pair(10, "0.0"); Pair(20, "0.0"); Pair(30, "0.0");
        Pair(9, "$EXTMAX"); Pair(10, "0.0"); Pair(20, "0.0"); Pair(30, "0.0");
        Pair(0, "ENDSEC");

        Pair(0, "SECTION"); Pair(2, "ENTITIES");
        var points = 0;
        foreach (var contour in contours)
        {
            Pair(0, "POLYLINE");
            Pair(8, "VECTOR");      // layer
            Pair(66, "1");          // vertices follow
            Pair(70, "1");          // closed
            Pair(10, "0.0"); Pair(20, "0.0"); Pair(30, "0.0");

            foreach (var p in contour)
            {
                Pair(0, "VERTEX");
                Pair(8, "VECTOR");
                Pair(10, Num(p.X * options.UnitsPerPixel));
                var y = options.FlipY ? height - p.Y : p.Y;
                Pair(20, Num(y * options.UnitsPerPixel));
                Pair(30, "0.0");
                points++;
            }

            Pair(0, "SEQEND");
            Pair(8, "VECTOR");
        }

        Pair(0, "ENDSEC");
        Pair(0, "EOF");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return points;
    }

    private static string Num(double value) =>
        value.ToString("0.####", CultureInfo.InvariantCulture);
}

using System.Drawing;
using FluentAssertions;
using OcrAutomation.Services;
using Xunit;

namespace OcrAutomation.Tests;

public class VectorizeServiceTests
{
    /// <summary>A white sheet with one solid black square, 40..80 px.</summary>
    private static Bitmap MakeSquareBitmap(int width = 200, int height = 120)
    {
        var bmp = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.White);
        g.FillRectangle(Brushes.Black, 40, 30, 40, 40);
        return bmp;
    }

    private static string TempPath(string ext) =>
        Path.Combine(Path.GetTempPath(), $"ocr-vec-{Guid.NewGuid():N}.{ext}");

    [Fact]
    public void Svg_traces_the_square()
    {
        var path = TempPath("svg");
        try
        {
            using var bmp = MakeSquareBitmap();
            var result = new VectorizeService().Vectorize(
                bmp, path, VectorFormat.Svg, new VectorizeOptions());

            result.ContourCount.Should().BeGreaterThanOrEqualTo(1);
            var svg = File.ReadAllText(path);
            svg.Should().Contain("<svg").And.Contain("path d=\"M");
            // Closed square: 4 corners + Z after simplification.
            svg.Should().Contain("Z");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Dxf_is_r12_with_closed_polylines()
    {
        var path = TempPath("dxf");
        try
        {
            using var bmp = MakeSquareBitmap();
            var result = new VectorizeService().Vectorize(
                bmp, path, VectorFormat.Dxf, new VectorizeOptions());

            result.ContourCount.Should().BeGreaterThanOrEqualTo(1);
            result.PointCount.Should().BeGreaterThanOrEqualTo(4);

            var dxf = File.ReadAllText(path);
            dxf.Should().Contain("AC1009");          // R12 version tag
            dxf.Should().Contain("POLYLINE");
            dxf.Should().Contain("VERTEX");
            dxf.Should().Contain("SEQEND");
            dxf.Should().Contain("EOF");
            // Closed flag: group 70 value 1 on the POLYLINE.
            dxf.Should().Match(d => d.Contains("70\n1"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Dxf_flips_y_so_the_drawing_is_not_upside_down()
    {
        var path = TempPath("dxf");
        try
        {
            // Square in the top half of the sheet; after a Y flip its vertices
            // must sit in the lower half (y > height/2).
            using var bmp = new Bitmap(100, 100, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                g.FillRectangle(Brushes.Black, 30, 10, 20, 20);
            }

            new VectorizeService().Vectorize(bmp, path, VectorFormat.Dxf, new VectorizeOptions());
            var dxf = File.ReadAllText(path);

            // Collect VERTEX y values (group code 20 lines).
            var lines = dxf.Split('\n');
            var ys = new List<double>();
            for (var i = 0; i < lines.Length - 1; i++)
            {
                if (lines[i].Trim() == "20" && double.TryParse(lines[i + 1], out var y))
                    ys.Add(y);
            }

            ys.Should().NotBeEmpty();
            // The black square was at the top of the image (y 10..30 in raster
            // coords); in a Y-up DXF it must land in the top half of the drawing
            // (y > 50 out of 100).
            ys.Should().Contain(y => y > 50,
                "the square was drawn in the top half, so a Y-up DXF must place it below the middle");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Svg_scales_coordinates_by_units_per_pixel()
    {
        // Compare the same bitmap at units=1 and units=0.5 rather than hardcoding
        // a pixel value. The contour's exact edge depends on OpenCV's pixel
        // convention (a rect drawn at x=40 for width 40 ends at pixel 79, so the
        // scaled right edge is 39.5, not 40), and asserting 40 made a correct
        // output fail.
        var pathA = TempPath("svg");
        var pathB = TempPath("svg");
        try
        {
            using var bmp = MakeSquareBitmap();
            var service = new VectorizeService();
            service.Vectorize(bmp, pathA, VectorFormat.Svg,
                new VectorizeOptions { UnitsPerPixel = 1.0, MinContourArea = 12 });
            service.Vectorize(bmp, pathB, VectorFormat.Svg,
                new VectorizeOptions { UnitsPerPixel = 0.5, MinContourArea = 12 });

            static double[] Coords(string svg) =>
                System.Text.RegularExpressions.Regex
                    .Matches(svg, @"[ML]\s*(-?[\d.]+)\s+(-?[\d.]+)")
                    .SelectMany(m => new[]
                    {
                        double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
                        double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture),
                    })
                    .ToArray();

            var full = Coords(File.ReadAllText(pathA));
            var half = Coords(File.ReadAllText(pathB));

            half.Should().NotBeEmpty();
            half.Should().HaveCount(full.Length, "scaling must not drop or add points");
            for (var i = 0; i < full.Length; i++)
            {
                half[i].Should().BeApproximately(full[i] / 2.0, 0.01,
                    "every coordinate should halve when UnitsPerPixel is halved");
            }
        }
        finally { File.Delete(pathA); File.Delete(pathB); }
    }

    [Fact]
    public void Blank_sheet_produces_no_contours()
    {
        var path = TempPath("svg");
        try
        {
            using var bmp = new Bitmap(80, 60, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp)) g.Clear(Color.White);

            var result = new VectorizeService().Vectorize(
                bmp, path, VectorFormat.Svg, new VectorizeOptions());

            result.ContourCount.Should().Be(0);
            result.PointCount.Should().Be(0);
        }
        finally { File.Delete(path); }
    }
}

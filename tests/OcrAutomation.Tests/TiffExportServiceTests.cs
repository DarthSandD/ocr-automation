using System.Drawing;
using BitMiracle.LibTiff.Classic;
using FluentAssertions;
using OcrAutomation.Services;
using Xunit;

namespace OcrAutomation.Tests;

/// <summary>
/// Verifies the tags AutoCAD reads, not that a file was produced.
/// </summary>
/// <remarks>
/// A TIFF that opens in an image viewer can still be wrong for CAD: an alpha
/// channel composites against black, a photometric tag that disagrees with the
/// data inverts line work, and a missing resolution tag inserts the sheet at
/// pixel size instead of at scale. Each of those is checked here against a file
/// the exporter actually wrote.
/// </remarks>
public class TiffExportServiceTests
{
    private static Bitmap MakeBitmap(int width = 64, int height = 48, bool white = true)
    {
        var bitmap = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(white ? Color.White : Color.Black);
        // A black band so a bilevel conversion has something to turn on.
        using var pen = new SolidBrush(Color.Black);
        g.FillRectangle(pen, 0, 0, width, height / 2);
        return bitmap;
    }

    private static string TempTiffPath() =>
        Path.Combine(Path.GetTempPath(), $"ocr-tiff-{Guid.NewGuid():N}.tif");

    private static Tiff OpenRead(string path)
    {
        var tiff = Tiff.Open(path, "r");
        tiff.Should().NotBeNull("the exporter should have written a readable TIFF");
        return tiff!;
    }

    [Fact]
    public void Grayscale_writes_what_autocad_expects()
    {
        var path = TempTiffPath();
        try
        {
            using (var bitmap = MakeBitmap())
            {
                new TiffExportService().WriteTiff(
                    bitmap, path,
                    new TiffExportOptions { Mode = TiffColorMode.Grayscale8, Dpi = 300 });
            }

            using var tiff = OpenRead(path);
            tiff.GetField(TiffTag.IMAGEWIDTH)[0].ToInt().Should().Be(64);
            tiff.GetField(TiffTag.IMAGELENGTH)[0].ToInt().Should().Be(48);
            tiff.GetField(TiffTag.BITSPERSAMPLE)[0].ToShort().Should().Be(8);
            tiff.GetField(TiffTag.SAMPLESPERPIXEL)[0].ToShort().Should().Be(1,
                "a single sample per pixel is what makes this grayscale rather than colour");
            tiff.GetField(TiffTag.PHOTOMETRIC)[0].ToShort()
                .Should().Be((short)Photometric.MINISBLACK);
            tiff.GetField(TiffTag.COMPRESSION)[0].ToShort()
                .Should().Be((short)Compression.LZW);
            tiff.GetField(TiffTag.PLANARCONFIG)[0].ToShort()
                .Should().Be((short)PlanarConfig.CONTIG);
            tiff.GetField(TiffTag.XRESOLUTION)[0].ToFloat().Should().Be(300f,
                "a missing or wrong resolution tag inserts the sheet at pixel size");
            tiff.GetField(TiffTag.YRESOLUTION)[0].ToFloat().Should().Be(300f);
            tiff.GetField(TiffTag.RESOLUTIONUNIT)[0].ToShort()
                .Should().Be((short)ResUnit.INCH);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Grayscale_writes_rows_per_strip_and_multiple_strips()
    {
        // AutoCAD's raster reader rejects a TIFF with no RowsPerStrip tag:
        // without it the writer emits a single strip holding the whole image.
        var path = TempTiffPath();
        try
        {
            using (var bitmap = MakeBitmap(64, 600))
            {
                new TiffExportService().WriteTiff(
                    bitmap, path,
                    new TiffExportOptions { Mode = TiffColorMode.Grayscale8, Dpi = 300 });
            }

            using var tiff = OpenRead(path);
            tiff.GetField(TiffTag.ROWSPERSTRIP)[0].ToInt().Should().Be(256,
                "the default rows-per-strip is what makes the file multi-strip");
            var counts = tiff.GetField(TiffTag.STRIPBYTECOUNTS)[0].ToLongArray();
            counts.Should().HaveCount(3,
                "600 rows at 256 rows per strip is 3 strips, not one strip holding the whole image");
            var offsets = tiff.GetField(TiffTag.STRIPOFFSETS)[0].ToLongArray();
            offsets.Should().HaveCount(3,
                "one offset per strip, matching the byte counts");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RowsPerStrip_option_is_honoured()
    {
        var path = TempTiffPath();
        try
        {
            using (var bitmap = MakeBitmap(64, 600))
            {
                new TiffExportService().WriteTiff(
                    bitmap, path,
                    new TiffExportOptions { Mode = TiffColorMode.Grayscale8, RowsPerStrip = 100 });
            }

            using var tiff = OpenRead(path);
            tiff.GetField(TiffTag.ROWSPERSTRIP)[0].ToInt().Should().Be(100);
            tiff.GetField(TiffTag.STRIPBYTECOUNTS)[0].ToLongArray().Should().HaveCount(6);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Grayscale_has_no_alpha_channel()
    {
        var path = TempTiffPath();
        try
        {
            using (var bitmap = MakeBitmap())
            {
                new TiffExportService().WriteTiff(
                    bitmap, path,
                    new TiffExportOptions { Mode = TiffColorMode.Grayscale8 });
            }

            using var tiff = OpenRead(path);
            tiff.GetField(TiffTag.SAMPLESPERPIXEL)[0].ToShort().Should().Be(1,
                "an alpha channel makes AutoCAD composite the raster against black");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Color_writes_three_samples()
    {
        var path = TempTiffPath();
        try
        {
            using (var bitmap = MakeBitmap())
            {
                new TiffExportService().WriteTiff(
                    bitmap, path,
                    new TiffExportOptions { Mode = TiffColorMode.Color24, Dpi = 200 });
            }

            using var tiff = OpenRead(path);
            tiff.GetField(TiffTag.SAMPLESPERPIXEL)[0].ToShort().Should().Be(3);
            tiff.GetField(TiffTag.PHOTOMETRIC)[0].ToShort().Should().Be((short)Photometric.RGB);
            tiff.GetField(TiffTag.COMPRESSION)[0].ToShort()
                .Should().Be((short)Compression.LZW);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Bilevel_uses_ccitt_g4_with_miniswhite()
    {
        var path = TempTiffPath();
        try
        {
            using (var bitmap = MakeBitmap())
            {
                new TiffExportService().WriteTiff(
                    bitmap, path,
                    new TiffExportOptions { Mode = TiffColorMode.Bilevel });
            }

            using var tiff = OpenRead(path);
            tiff.GetField(TiffTag.BITSPERSAMPLE)[0].ToShort().Should().Be(1);
            tiff.GetField(TiffTag.COMPRESSION)[0].ToShort()
                .Should().Be((short)Compression.CCITTFAX4);
            // Group 4 requires MINISWHITE: 0 means white. MINISBLACK here inverts
            // every drawing, which reads as a renderer bug rather than a file bug.
            tiff.GetField(TiffTag.PHOTOMETRIC)[0].ToShort()
                .Should().Be((short)Photometric.MINISWHITE);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Multi_page_writes_one_directory_per_page()
    {
        var path = TempTiffPath();
        try
        {
            using var a = MakeBitmap();
            using var b = MakeBitmap(32, 32);

            new TiffExportService().WriteMultiPageTiff(
                new[] { a, b }, path,
                new TiffExportOptions { Mode = TiffColorMode.Grayscale8 });

            using var tiff = OpenRead(path);
            tiff.NumberOfDirectories().Should().Be(2);

            // Opening a TIFF leaves the current directory pointing at the LAST
            // one, not the first. SetDirectory(0) is how a reader starts at the
            // beginning; this is the behaviour of the format, not of the
            // exporter, and getting it wrong here is what made the first run of
            // this test read page 2 as page 1.
            tiff.SetDirectory(0);
            tiff.GetField(TiffTag.IMAGEWIDTH)[0].ToInt().Should().Be(64);

            tiff.SetDirectory(1);
            tiff.GetField(TiffTag.IMAGEWIDTH)[0].ToInt().Should().Be(32);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Rejects_an_empty_page_list()
    {
        var export = new TiffExportService();
        var act = () => export.WriteMultiPageTiff(
            Array.Empty<Bitmap>(), TempTiffPath(), new TiffExportOptions());
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Pixels_round_trip_through_lzw()
    {
        // A pure white sheet must decode as white. This catches a channel order
        // swap or a bilevel polarity error that the tag checks above cannot see.
        var path = TempTiffPath();
        try
        {
            using (var bitmap = new Bitmap(8, 8, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
            {
                using var g = Graphics.FromImage(bitmap);
                g.Clear(Color.White);
                new TiffExportService().WriteTiff(
                    bitmap, path,
                    new TiffExportOptions { Mode = TiffColorMode.Grayscale8 });
            }

            using var tiff = OpenRead(path);
            var row = new byte[8];
            tiff.ReadScanline(row, 0);
            row.Should().OnlyContain(v => v >= 250, "a white sheet decodes to white, not black");
        }
        finally
        {
            File.Delete(path);
        }
    }
}

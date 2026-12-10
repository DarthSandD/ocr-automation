using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using BitMiracle.LibTiff.Classic;

namespace OcrAutomation.Services;

/// <summary>Pixel layout written into the TIFF.</summary>
public enum TiffColorMode
{
    /// <summary>8-bit grayscale, LZW. The safest raster for AutoCAD IMAGEATTACH.</summary>
    Grayscale8,

    /// <summary>24-bit RGB, LZW. For drawings that carry colour or shaded photos.</summary>
    Color24,

    /// <summary>1-bit black and white, CCITT Group 4. Smallest file, sharpest line work.</summary>
    Bilevel,
}

/// <summary>Everything the exporter needs that is not the pixels themselves.</summary>
public sealed class TiffExportOptions
{
    public TiffColorMode Mode { get; init; } = TiffColorMode.Grayscale8;

    /// <summary>Resolution written into the X/Y resolution tags, in dots per inch.</summary>
    public int Dpi { get; init; } = 300;

    /// <summary>
    /// Write every page into one multi-page TIFF instead of one file per page.
    /// Off by default because AutoCAD attaches the first page only, so a single
    /// file per sheet is what most drawings want.
    /// </summary>
    public bool MultiPage { get; init; }

    /// <summary>
    /// Luminance cut for <see cref="TiffColorMode.Bilevel"/>, 0-255. A pixel
    /// darker than this becomes black. 160 (not the 128 midpoint) because CAD
    /// drawings rendered from a raster PDF have thin, anti-aliased dimension
    /// text: at 128 the grey edge pixels drop out and small numbers turn to
    /// speckles, while 160 keeps them solid without filling small counters.
    /// </summary>
    public int BilevelThreshold { get; init; } = 160;

    /// <summary>
    /// Rows per strip. 256 keeps strips small and, more importantly, makes the
    /// file multi-strip: without an explicit RowsPerStrip tag the writer emits
    /// one strip holding the whole image, which lenient readers tolerate but
    /// AutoCAD's raster reader rejects outright.
    /// </summary>
    public int RowsPerStrip { get; init; } = 256;
}

public interface ITiffExportService
{
    void WriteTiff(Bitmap bitmap, string path, TiffExportOptions options);

    void WriteMultiPageTiff(IReadOnlyList<Bitmap> pages, string path, TiffExportOptions options);
}

/// <summary>
/// Writes TIFFs AutoCAD's IMAGEATTACH can attach without a plugin.
/// </summary>
/// <remarks>
/// The compatibility rules that drive this file, in order of what breaks:
///
///  * No alpha channel. An RGBA TIFF is attached but composites against black on
///    some AutoCAD builds, which reads as a rendering bug in the drawing.
///  * A photometric tag that matches the data. Writing MINISBLACK over Bilevel
///    data inverts the raster, so line work appears as white-on-black.
///  * CCITT Group 4 requires MINISWHITE with 0 meaning white, per the TIFF 6.0
///    specification. Everything else uses MINISBLACK.
///  * Resolution tags, so an inserted image lands at real-world size: a 300 DPI
///    tag makes a 3000 px wide sheet insert 10 inches wide.
///  * PlanarConfig CONTIG and SamplesPerPixel matching the mode, so readers that
///    assume chunky pixels do not read a plane of the image as the whole image.
///
/// LZW rather than JPEG for the two continuous-tone modes: JPEG inference on
/// line work produces ringing along every edge in a technical drawing.
/// </remarks>
public sealed class TiffExportService : ITiffExportService
{
    public void WriteTiff(Bitmap bitmap, string path, TiffExportOptions options)
        => WriteMultiPageTiff(new[] { bitmap }, path, options);

    public void WriteMultiPageTiff(IReadOnlyList<Bitmap> pages, string path, TiffExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(options);
        if (pages.Count == 0) throw new ArgumentException("At least one page is required.", nameof(pages));
        foreach (var page in pages)
        {
            if (page is null) throw new ArgumentException("A page was null.", nameof(pages));
        }

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        using var tiff = Tiff.Open(path, "w")
            ?? throw new IOException($"Could not open {path} for writing.");

        for (var i = 0; i < pages.Count; i++)
        {
            if (i > 0)
            {
                // A separate directory per page; this is what makes one file hold
                // many sheets. SUBFILETYPE marks it as a page, not a thumbnail.
                tiff.SetField(TiffTag.SUBFILETYPE, FileType.PAGE);
                if (!tiff.WriteDirectory())
                {
                    throw new IOException($"Could not start page {i + 1} of {path}.");
                }
            }

            WriteDirectory(tiff, pages[i], options);
        }
    }

    private static void WriteDirectory(Tiff tiff, Bitmap bitmap, TiffExportOptions options)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var dpi = options.Dpi <= 0 ? 300 : options.Dpi;

        // Fields both modes agree on.
        tiff.SetField(TiffTag.IMAGEWIDTH, width);
        tiff.SetField(TiffTag.IMAGELENGTH, height);
        tiff.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
        tiff.SetField(TiffTag.XRESOLUTION, (float)dpi);
        tiff.SetField(TiffTag.YRESOLUTION, (float)dpi);
        tiff.SetField(TiffTag.RESOLUTIONUNIT, ResUnit.INCH);
        tiff.SetField(TiffTag.ORIENTATION, Orientation.TOPLEFT);

        // RowsPerStrip must be written explicitly. LibTiff defaults it to
        // "all rows in one strip" when unset, and the tag is then absent from
        // the file; AutoCAD refuses such a file as a raster. 256 rows keeps
        // each strip small and gives a real multi-strip file.
        var rowsPerStrip = options.RowsPerStrip <= 0 ? 256 : Math.Min(options.RowsPerStrip, height);
        tiff.SetField(TiffTag.ROWSPERSTRIP, rowsPerStrip);

        switch (options.Mode)
        {
            case TiffColorMode.Grayscale8:
                tiff.SetField(TiffTag.BITSPERSAMPLE, 8);
                tiff.SetField(TiffTag.SAMPLESPERPIXEL, 1);
                tiff.SetField(TiffTag.PHOTOMETRIC, Photometric.MINISBLACK);
                tiff.SetField(TiffTag.COMPRESSION, Compression.LZW);
                WriteGrayscale(tiff, bitmap, width, height);
                break;

            case TiffColorMode.Color24:
                tiff.SetField(TiffTag.BITSPERSAMPLE, 8, 8, 8);
                tiff.SetField(TiffTag.SAMPLESPERPIXEL, 3);
                tiff.SetField(TiffTag.PHOTOMETRIC, Photometric.RGB);
                tiff.SetField(TiffTag.COMPRESSION, Compression.LZW);
                WriteRgb(tiff, bitmap, width, height);
                break;

            case TiffColorMode.Bilevel:
                tiff.SetField(TiffTag.BITSPERSAMPLE, 1);
                tiff.SetField(TiffTag.SAMPLESPERPIXEL, 1);
                // 0 = white, which is what CCITT Group 4 requires.
                tiff.SetField(TiffTag.PHOTOMETRIC, Photometric.MINISWHITE);
                tiff.SetField(TiffTag.COMPRESSION, Compression.CCITTFAX4);
                WriteBilevel(tiff, bitmap, width, height, options.BilevelThreshold);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(options), options.Mode, "Unknown TIFF colour mode.");
        }
    }

    private static void WriteGrayscale(Tiff tiff, Bitmap bitmap, int width, int height)
    {
        // Lock the source once: GetPixel per sample is microseconds each and a
        // 600 DPI A3 sheet is about 70 million of them.
        using var locked = new LockedBitmap(bitmap, PixelFormat.Format32bppArgb);
        var row = new byte[width];
        var stride = locked.Stride;
        for (var y = 0; y < height; y++)
        {
            var src = y * stride;
            for (var x = 0; x < width; x++)
            {
                var p = src + x * 4;
                var b = locked.Bytes[p];
                var g = locked.Bytes[p + 1];
                var r = locked.Bytes[p + 2];
                row[x] = (byte)((r * 299 + g * 587 + b * 114) / 1000);
            }

            if (!tiff.WriteScanline(row, y)) throw new IOException($"Could not write row {y}.");
        }
    }

    private static void WriteRgb(Tiff tiff, Bitmap bitmap, int width, int height)
    {
        using var locked = new LockedBitmap(bitmap, PixelFormat.Format32bppArgb);
        var row = new byte[width * 3];
        var stride = locked.Stride;
        for (var y = 0; y < height; y++)
        {
            var src = y * stride;
            for (var x = 0; x < width; x++)
            {
                var p = src + x * 4;
                var o = x * 3;
                row[o] = locked.Bytes[p + 2];
                row[o + 1] = locked.Bytes[p + 1];
                row[o + 2] = locked.Bytes[p];
            }

            if (!tiff.WriteScanline(row, y)) throw new IOException($"Could not write row {y}.");
        }
    }

    private static void WriteBilevel(Tiff tiff, Bitmap bitmap, int width, int height, int threshold)
    {
        using var locked = new LockedBitmap(bitmap, PixelFormat.Format32bppArgb);
        var bytesPerRow = (width + 7) / 8;
        var row = new byte[bytesPerRow];
        var stride = locked.Stride;
        for (var y = 0; y < height; y++)
        {
            Array.Clear(row, 0, bytesPerRow);
            var src = y * stride;
            for (var x = 0; x < width; x++)
            {
                var p = src + x * 4;
                var b = locked.Bytes[p];
                var g = locked.Bytes[p + 1];
                var r = locked.Bytes[p + 2];
                var luminance = (r * 299 + g * 587 + b * 114) / 1000;
                // MINISWHITE: a set bit is black.
                if (luminance < threshold) row[x >> 3] |= (byte)(0x80 >> (x & 7));
            }

            if (!tiff.WriteScanline(row, y)) throw new IOException($"Could not write row {y}.");
        }
    }

    /// <summary>
    /// A bitmap's pixels copied into a managed buffer in a known 32bppArgb
    /// layout. Source bitmaps arrive as 24bpp, 32bpp and indexed formats
    /// depending on how they were captured, and reading the wrong one yields
    /// noise rather than an error.
    /// </summary>
    /// <remarks>
    /// The pixels are copied out and the lock released inside the constructor,
    /// so an exception anywhere downstream cannot leave the caller's bitmap
    /// locked for the rest of the process.
    /// </remarks>
    private sealed class LockedBitmap : IDisposable
    {
        private readonly Bitmap? _converted;

        public byte[] Bytes { get; }

        public int Stride { get; }

        public LockedBitmap(Bitmap source, PixelFormat format)
        {
            if (source.Width <= 0 || source.Height <= 0)
            {
                throw new ArgumentException("The bitmap has no pixels.", nameof(source));
            }

            if (source.PixelFormat != format)
            {
                _converted = source.Clone(
                    new Rectangle(0, 0, source.Width, source.Height), format);
            }

            var owner = _converted ?? source;
            var rect = new Rectangle(0, 0, owner.Width, owner.Height);
            var data = owner.LockBits(rect, ImageLockMode.ReadOnly, format);
            try
            {
                Stride = data.Stride;
                Bytes = new byte[data.Stride * data.Height];
                Marshal.Copy(data.Scan0, Bytes, 0, Bytes.Length);
            }
            finally
            {
                owner.UnlockBits(data);
            }
        }

        public void Dispose() => _converted?.Dispose();
    }
}

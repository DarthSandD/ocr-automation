using System.IO;
using System.Reflection;

namespace OcrAutomation.Utilities;

public static class ResourceExtractor
{
    /// <summary>
    /// Base directory that works in single-file publishes too
    /// (AppDomain.CurrentDomain.BaseDirectory can be null there).
    /// </summary>
    public static string AppBaseDirectory()
    {
        var dir = AppContext.BaseDirectory;
        if (!string.IsNullOrEmpty(dir)) return dir;
        return Path.GetDirectoryName(Environment.ProcessPath) ?? ".";
    }

    /// <summary>
    /// Extracts the embedded Tesseract training data to the specified directory.
    /// </summary>
    private static readonly string[] TessdataFiles =
        { "eng.traineddata", "ind.traineddata", "osd.traineddata" };

    private static readonly object ExtractLock = new();

    public static void ExtractTessdata(string targetDirectory)
    {
        // Parallel first runs (tests, DI) must not race the same files.
        lock (ExtractLock)
        {
            ExtractTessdataLocked(targetDirectory);
        }
    }

    private static void ExtractTessdataLocked(string targetDirectory)
    {
        var assembly = Assembly.GetExecutingAssembly();
        Directory.CreateDirectory(targetDirectory);

        foreach (var file in TessdataFiles)
        {
            var resourceName = "OcrAutomation.Resources." + file;
            var outputPath = Path.Combine(targetDirectory, file);

            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null)
            {
                var assetsPath = Path.Combine(AppBaseDirectory(), "assets", "tessdata", file);
                if (File.Exists(assetsPath))
                {
                    if (!File.Exists(outputPath) ||
                        new FileInfo(outputPath).Length != new FileInfo(assetsPath).Length)
                        File.Copy(assetsPath, outputPath, true);
                    continue;
                }
                if (file == "eng.traineddata")
                    throw new FileNotFoundException($"Embedded tessdata resource not found: {resourceName}");
                continue;
            }

            // Refresh when the extracted copy is stale (size differs from
            // the embedded latest data), so updates actually take effect.
            if (File.Exists(outputPath) && new FileInfo(outputPath).Length == stream.Length)
                continue;
            using var fileStream = File.Create(outputPath);
            stream.CopyTo(fileStream);
        }
    }

    /// <summary>
    /// Ensures tessdata exists either from embedded resource or assets folder.
    /// </summary>
    public static string EnsureTessdataExists()
    {
        var tessdataPath = Path.Combine(AppBaseDirectory(), "tessdata");

        try
        {
            ExtractTessdata(tessdataPath);
        }
        catch (FileNotFoundException)
        {
            // If embedded resource doesn't exist, try to use assets folder directly
            var assetsPath = Path.Combine(AppBaseDirectory(), "..", "..", "assets", "tessdata");
            if (Directory.Exists(assetsPath))
            {
                return Path.GetFullPath(assetsPath);
            }

            // Last fallback: check if tessdata folder already exists
            if (Directory.Exists(tessdataPath) && File.Exists(Path.Combine(tessdataPath, "eng.traineddata")))
            {
                return tessdataPath;
            }

            throw new FileNotFoundException("Cannot locate Tesseract training data (eng.traineddata). Please ensure it exists in the assets/tessdata folder.");
        }

        return tessdataPath;
    }
}

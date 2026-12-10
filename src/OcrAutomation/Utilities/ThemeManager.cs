using System.IO;
using System.Text.Json;
using System.Windows;

namespace OcrAutomation.Utilities;

/// <summary>
/// Light/dark theme switching. The palettes live in
/// Styles/LightTheme.xaml and Styles/DarkTheme.xaml (same keys, different
/// values); every style and window brush reference uses DynamicResource,
/// so swapping the merged palette dictionary repaints the live window
/// with no restart. The choice is saved to
/// %LocalAppData%\OcrAutomation\settings.json and reapplied on launch.
/// A bad or missing settings file just means light mode, never a crash.
/// </summary>
public static class ThemeManager
{
    private const string LightThemeUri = "Styles/LightTheme.xaml";
    private const string DarkThemeUri = "Styles/DarkTheme.xaml";

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OcrAutomation", "settings.json");

    public static bool IsDarkMode { get; private set; }

    public static bool LoadSavedChoice()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath));
            return doc.RootElement.TryGetProperty("darkMode", out var value)
                && value.ValueKind == JsonValueKind.True;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Swap the merged palette dictionary. When <paramref name="save"/>
    /// is true the choice is persisted; startup passes false so a one-off
    /// --dark / --light launch flag does not rewrite the saved choice.</summary>
    public static void Apply(bool dark, bool save = true)
    {
        IsDarkMode = dark;
        var app = Application.Current;
        if (app != null)
        {
            var dicts = app.Resources.MergedDictionaries;
            for (var i = 0; i < dicts.Count; i++)
            {
                var source = dicts[i].Source?.OriginalString;
                if (source != null
                    && (source.EndsWith("LightTheme.xaml", StringComparison.OrdinalIgnoreCase)
                        || source.EndsWith("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase)))
                {
                    dicts[i] = new ResourceDictionary
                    {
                        Source = new Uri(dark ? DarkThemeUri : LightThemeUri, UriKind.Relative),
                    };
                    break;
                }
            }
        }

        if (save) SaveChoice(dark);
    }

    private static void SaveChoice(bool dark)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new { darkMode = dark }));
        }
        catch
        {
            // Theme is already applied; a failed save just means the next
            // launch opens in light mode instead of remembering the choice.
        }
    }
}

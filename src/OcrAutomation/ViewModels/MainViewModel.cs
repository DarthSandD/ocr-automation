using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Drawing;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OcrAutomation.Models;
using OcrAutomation.Services.Interfaces;
using OcrAutomation.Services;
using OcrAutomation.Services.OcrEngines;
using OcrAutomation.Utilities;
using Tesseract;

namespace OcrAutomation.ViewModels;

public partial class MainViewModel : ViewModelBase, IDisposable
{
    private readonly IScreenCaptureService _captureService;
    private readonly IPreprocessingPipeline _preprocessingPipeline;
    private readonly IAutomationService _automationService;
    private readonly IMappingService _mappingService;
    private readonly List<IOcrEngine> _ocrEngines;
    private readonly ITiffExportService _tiffExport = new TiffExportService();
    private readonly IVectorizeService _vectorizeService;

    // Config
    private const double LowConfidenceThreshold = 0.6;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCapturedImage))]
    private BitmapSource? _capturedImage;

    public bool HasCapturedImage => CapturedImage != null;

    /// <summary>True once the current capture has been exported (TIFF or
    /// vector). Drives the step-3 done state in the rail. A new capture
    /// resets it, so the rail never claims an export for the wrong image.</summary>
    [ObservableProperty]
    private bool _hasExported;

    partial void OnCapturedImageChanged(BitmapSource? value) => HasExported = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOcrText))]
    [NotifyPropertyChangedFor(nameof(OcrWordCount))]
    private string _ocrText = string.Empty;

    public bool HasOcrText => !string.IsNullOrWhiteSpace(OcrText);

    /// <summary>Word count of the recognised text, for the Text pane footer.</summary>
    public int OcrWordCount => string.IsNullOrWhiteSpace(OcrText)
        ? 0
        : OcrText.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Length;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConfidence))]
    private double _confidence = -1;

    public bool HasConfidence => Confidence >= 0;

    public IReadOnlyList<string> OcrEngineOptions { get; } = new[] { "Windows OCR (native)", "Tesseract OCR" };

    [ObservableProperty]
    private string _selectedOcrEngine = "Windows OCR (native)";

    // ---- TIFF export (CAD raster) ----

    /// <summary>Labels shown in the colour-mode picker, in enum order.</summary>
    public IReadOnlyList<string> TiffModeOptions { get; } = new[]
    {
        "Grayscale 8-bit (AutoCAD safe)",
        "Colour 24-bit",
        "Black & white 1-bit (G4)",
    };

    [ObservableProperty]
    private int _selectedTiffModeIndex;

    public IReadOnlyList<int> TiffDpiOptions { get; } = new[] { 150, 300, 400, 600 };

    [ObservableProperty]
    private int _selectedTiffDpi = 300;

    [ObservableProperty]
    private bool _tiffMultiPage;

    /// <summary>True when the import is a PDF with more than one page.</summary>
    public bool CanExportMultiPage => _importedPdfBytes != null && PdfPageCount > 1;

    private TiffExportOptions CurrentTiffOptions() => new()
    {
        Mode = (TiffColorMode)Math.Clamp(SelectedTiffModeIndex, 0, 2),
        Dpi = SelectedTiffDpi,
        MultiPage = TiffMultiPage,
    };

    [ObservableProperty]
    private ObservableCollection<string> _logEntries = new();

    [ObservableProperty]
    private ObservableCollection<MappingRule> _mappingRules = new();

    /// <summary>True when at least one mapping rule is loaded. The Rules pane
    /// hides itself when this is false, so an empty grid never reads as a
    /// broken feature. (Published builds used to load 0 rules because
    /// sample_mappings.json was never copied to the output folder; the
    /// csproj now bundles it, and this flag is the fallback.)</summary>
    public bool HasMappingRules => MappingRules.Count > 0;

    [ObservableProperty]
    private bool _isBusy;

    /// <summary>When true, capture/import automatically runs OCR and copies text.</summary>
    [ObservableProperty]
    private bool _autoOcrOnCapture = true;

    /// <summary>True when the dark theme is active. The header toggle flips it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeToggleLabel))]
    private bool _isDarkMode;

    /// <summary>Label on the header theme button: what the next tap switches to.</summary>
    public string ThemeToggleLabel => IsDarkMode ? "☀ Light" : "☾ Dark";

    [RelayCommand]
    private void ToggleTheme()
    {
        IsDarkMode = !IsDarkMode;
        ThemeManager.Apply(IsDarkMode);
        AddLog(IsDarkMode ? "Switched to dark mode." : "Switched to light mode.");
        StatusMessage = IsDarkMode ? "Dark mode" : "Light mode";
    }

    /// <summary>When true, the More panel is open, showing every secondary tool and setting.</summary>
    [ObservableProperty]
    private bool _isMoreExpanded;

    [RelayCommand]
    private void ToggleMore() => IsMoreExpanded = !IsMoreExpanded;

    [ObservableProperty]
    private string _statusMessage = "Ready — click Snip & Extract Text";

    [ObservableProperty]
    private List<WindowInfo> _availableWindows = new();

    [ObservableProperty]
    private WindowInfo? _selectedWindow;

    public IReadOnlyList<int> RenderDpiOptions { get; } = new[] { 150, 300, 600 };

    [ObservableProperty]
    private int _selectedRenderDpi = 300;

    [ObservableProperty]
    private int _pdfPageCount;

    [ObservableProperty]
    private int _pdfPage;

    [ObservableProperty]
    private string _importedFileName = string.Empty;

    public bool HasPdf => PdfPageCount > 0;
    public string PdfPageInfo => PdfPageCount > 0 ? $"Page {PdfPage} / {PdfPageCount}" : string.Empty;

    private byte[]? _importedPdfBytes;

    partial void OnSelectedRenderDpiChanged(int value)
    {
        if (_importedPdfBytes != null && PdfPageCount > 0)
            _ = RenderPdfPageAsync(PdfPage - 1);
    }

    partial void OnPdfPageCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasPdf));
        OnPropertyChanged(nameof(PdfPageInfo));
        OnPropertyChanged(nameof(CanExportMultiPage));
    }

    partial void OnPdfPageChanged(int value)
    {
        OnPropertyChanged(nameof(PdfPageInfo));
    }

    private Bitmap? _lastCapturedBitmap;
    private IntPtr? _lastTargetWindow;

    /// <summary>
    /// Test/smoke hook: loads a deterministic in-memory bitmap so Export TIFF can
    /// be exercised without window capture or file dialogs. Not used by the UI.
    /// </summary>
    public void LoadSmokeCapture(int width = 1200, int height = 800)
    {
        var bmp = new Bitmap(width, height);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.White);
            using var pen = new Pen(Color.Black, 4);
            g.DrawRectangle(pen, 40, 40, width - 80, height - 80);
            g.DrawLine(pen, 40, height / 2, width - 40, height / 2);
            g.DrawLine(pen, width / 2, 40, width / 2, height - 40);
            using var font = new System.Drawing.Font("Arial", 36, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(Color.Black);
            g.DrawString("OCR AUTOMATION SMOKE TARGET 123", font, brush, 60f, 80f);
            g.DrawString("CAD TIFF EXPORT", font, brush, 60f, height - 140f);
        }

        _lastCapturedBitmap?.Dispose();
        _lastCapturedBitmap = bmp;
        CapturedImage = ConvertBitmapToBitmapSource(_lastCapturedBitmap);
        AddLog($"Smoke capture loaded ({width}x{height}).");
        StatusMessage = "Smoke capture loaded";
    }

    public void DisposeCapturedImage()
    {
        _lastCapturedBitmap?.Dispose();
        _lastCapturedBitmap = null;
    }

    public void Dispose() => DisposeCapturedImage();

    public MainViewModel(
        IScreenCaptureService captureService,
        IPreprocessingPipeline preprocessingPipeline,
        IAutomationService automationService,
        IMappingService mappingService,
        IEnumerable<IOcrEngine> ocrEngines,
        IVectorizeService? vectorizeService = null)
    {
        _captureService = captureService;
        _preprocessingPipeline = preprocessingPipeline;
        _automationService = automationService;
        _mappingService = mappingService;
        _ocrEngines = ocrEngines.ToList();
        _vectorizeService = vectorizeService ?? new VectorizeService();
        _isDarkMode = ThemeManager.IsDarkMode;
        MappingRules.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasMappingRules));

        _ = LoadMappingsAsync();
    }

    [RelayCommand]
    private async Task RefreshWindowsAsync()
    {
        try
        {
            AddLog("Enumerating windows...");
            AvailableWindows = await _captureService.EnumerateWindowsAsync();
            AddLog($"Found {AvailableWindows.Count} window(s).");
        }
        catch (Exception ex)
        {
            AddLog($"Error enumerating windows: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task CaptureWindowAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Capturing window...";

            // If no window selected, enumerate and pick first non-elevated
            if (SelectedWindow == null)
            {
                await RefreshWindowsAsync();
                SelectedWindow = AvailableWindows
                    .Where(w => !w.IsElevated && !string.IsNullOrWhiteSpace(w.Title))
                    .OrderBy(w => w.Title)
                    .FirstOrDefault();
            }

            if (SelectedWindow == null)
            {
                AddLog("No suitable window found. All windows are elevated or hidden.");
                StatusMessage = "No window available";
                return;
            }

            if (SelectedWindow.IsElevated)
            {
                AddLog($"WARNING: Window '{SelectedWindow.Title}' is running elevated. Automation will be blocked.");
            }

            AddLog($"Capturing window: {SelectedWindow.Title}");
            _lastTargetWindow = SelectedWindow.Handle;

            _lastCapturedBitmap = await _captureService.CaptureWindowAsync(SelectedWindow.Handle);
            CapturedImage = ConvertBitmapToBitmapSource(_lastCapturedBitmap);

            AddLog("Window captured successfully.");
            StatusMessage = "Capture complete";

            if (AutoOcrOnCapture)
                await RecognizeCurrentCaptureAsync();
        }
        catch (Exception ex)
        {
            AddLog($"Error capturing window: {ex.Message}");
            StatusMessage = "Capture failed";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task CaptureRegionAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Select region...";

            // Minimize this window so overlay can capture
            var mainWindow = System.Windows.Application.Current.MainWindow;
            var previousState = mainWindow?.WindowState;
            if (mainWindow != null) mainWindow.WindowState = WindowState.Minimized;

            await Task.Delay(300); // Let window minimize

            try
            {
                var region = await _captureService.SelectRegionAsync();

                if (region == null)
                {
                    AddLog("Region selection cancelled.");
                    StatusMessage = "Selection cancelled";
                    return;
                }

                AddLog($"Region selected: {region.X},{region.Y} {region.Width}x{region.Height}");
                _lastTargetWindow = Win32Api.GetForegroundWindow();

                _lastCapturedBitmap = await _captureService.CaptureRegionAsync(region);
                CapturedImage = ConvertBitmapToBitmapSource(_lastCapturedBitmap);

                AddLog("Region captured successfully.");
                StatusMessage = "Capture complete";

                if (AutoOcrOnCapture)
                    await RecognizeCurrentCaptureAsync();
            }
            finally
            {
                if (mainWindow != null)
                {
                    mainWindow.WindowState = previousState ?? WindowState.Normal;
                    mainWindow.Activate();
                }
            }
        }
        catch (Exception ex)
        {
            AddLog($"Error capturing region: {ex.Message}");
            StatusMessage = "Region capture failed";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Snipping-tool flow: pick a screen region, capture it, and immediately run
    /// OCR, then copy the text to the clipboard. One press gives text on the
    /// clipboard and in the TEXT pane, so it can be pasted straight into the
    /// target application without a second button press.
    /// </summary>
    [RelayCommand]
    private async Task SnipAndExtractAsync()
    {
        // Reuse the region selector but do not route through the old two-step
        // path: capture, OCR, clipboard in one action.
        CaptureRegion? region = null;
        var mainWindow = System.Windows.Application.Current.MainWindow;
        var previousState = mainWindow?.WindowState;
        try
        {
            IsBusy = true;
            StatusMessage = "Select region...";
            if (mainWindow != null) mainWindow.WindowState = WindowState.Minimized;
            await Task.Delay(300);
            region = await _captureService.SelectRegionAsync();
        }
        finally
        {
            if (mainWindow != null)
            {
                mainWindow.WindowState = previousState ?? WindowState.Normal;
                mainWindow.Activate();
            }
        }

        if (region == null)
        {
            AddLog("Snip cancelled.");
            StatusMessage = "Snip cancelled";
            IsBusy = false;
            return;
        }

        try
        {
            AddLog($"Snip region: {region.X},{region.Y} {region.Width}x{region.Height}");
            _lastTargetWindow = Utilities.Win32Api.GetForegroundWindow();
            _lastCapturedBitmap = await _captureService.CaptureRegionAsync(region);
            CapturedImage = ConvertBitmapToBitmapSource(_lastCapturedBitmap);
            AddLog("Snip captured.");

            await RecognizeCurrentCaptureAsync();
        }
        catch (Exception ex)
        {
            AddLog($"Error during snip: {ex.Message}");
            StatusMessage = "Snip failed";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Pulls an image from the clipboard and OCRs it (Win+Shift+S -> here).</summary>
    [RelayCommand]
    private async Task ExtractFromClipboardAsync()
    {
        try
        {
            IsBusy = true;
            var bmp = _captureService.GetClipboardImage();
            if (bmp == null)
            {
                AddLog("Clipboard has no image. Copy an image or use Snip & Extract.");
                StatusMessage = "No clipboard image";
                return;
            }

            DisposeCapturedImage();
            _lastCapturedBitmap = bmp;
            _lastTargetWindow = null;
            CapturedImage = ConvertBitmapToBitmapSource(_lastCapturedBitmap);
            AddLog($"Clipboard image: {bmp.Width}x{bmp.Height}.");

            await RecognizeCurrentCaptureAsync();
        }
        catch (Exception ex)
        {
            AddLog($"Error reading clipboard: {ex.Message}");
            StatusMessage = "Clipboard failed";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RunOcrAsync()
    {
        if (_lastCapturedBitmap == null)
        {
            AddLog("No image captured. Please capture a window or region first.");
            StatusMessage = "No image";
            return;
        }

        try
        {
            IsBusy = true;
            await RecognizeCurrentCaptureAsync();
        }
        catch (Exception ex)
        {
            AddLog($"Error during OCR: {ex.Message}");
            StatusMessage = "OCR failed";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Runs OCR on the current capture and lands the text in the TEXT pane and
    /// on the clipboard. Shared by Run OCR, Snip &amp; Extract and Extract from
    /// Clipboard so every entry point behaves the same way.
    /// </summary>
    private async Task RecognizeCurrentCaptureAsync()
    {
        if (_lastCapturedBitmap == null) return;

        StatusMessage = $"Running OCR with {SelectedOcrEngine}...";
        AddLog($"Running OCR with {SelectedOcrEngine}...");

        using var processed = _preprocessingPipeline.Process(_lastCapturedBitmap);
        AddLog("Image preprocessing complete.");

        // Select OCR engine (Tesseract only — the only bundled engine)
        var engine = _ocrEngines.OfType<TesseractOcrEngine>().FirstOrDefault();

        if (engine == null || !engine.IsAvailable)
        {
            var detail = engine?.LastInitError;
            AddLog("No OCR engine available." + (detail != null ? $" Init error: {detail}" : ""));
            StatusMessage = "No OCR engine";
            return;
        }

        // Perform OCR on raw, preprocessed, and sparse-segmented images; keep
        // the best. (Preprocessing can destroy clean screenshots, raw can miss
        // noisy scans, and sparse segmentation finds scattered labels on
        // drawings that Auto misses entirely.)
        var rawResult = await engine.RecognizeAsync(_lastCapturedBitmap);
        var proResult = await engine.RecognizeAsync(processed);
        var sparseResult = await engine.RecognizeAsync(processed, PageSegMode.SparseText);
        var result = PickBetterOcrResult(rawResult, proResult);
        if ((sparseResult.Text ?? string.Empty).Trim().Length > (result.Text ?? string.Empty).Trim().Length)
        {
            result = sparseResult;
            result.EngineName = (result.EngineName ?? "OCR") + " (sparse)";
        }
        AddLog($"OCR path winner: {result.EngineName}.");

        // Merge the upright passes by line union instead of trusting the
        // winner wholesale: sparse segmentation fragments clean horizontal
        // words (it split "TARGET" into "T." and "RGET 123" on the smoke
        // capture, failing the smoke check), while Auto reads those lines
        // whole. The union keeps the clean line and the sparse-only lines
        // side by side; the winner's lines come first and its confidence
        // is still the reported one.
        var mergedText = result.Text ?? string.Empty;

        // Native Windows OCR first for screenshots/clipboard: it reads
        // clean UI text better than Tesseract. Its lines lead the merge;
        // Tesseract passes below still add drawing/sparse lines it misses.
        // Any native failure falls back silently to the Tesseract result.
        var native = _ocrEngines.OfType<WindowsOcrEngine>().FirstOrDefault();
        if (native != null && native.IsAvailable)
        {
            try
            {
                var nativeResult = await native.RecognizeAsync(_lastCapturedBitmap);
                AddLog($"OCR native Windows pass: {nativeResult.BoundingBoxes.Count} word(s).");
                if (!string.IsNullOrWhiteSpace(nativeResult.Text))
                    mergedText = MergeOcrText(nativeResult.Text, mergedText);
            }
            catch (Exception ex)
            {
                AddLog($"Native Windows OCR failed, Tesseract only: {ex.Message}");
            }
        }
        mergedText = MergeOcrText(mergedText, rawResult.Text);
        mergedText = MergeOcrText(mergedText, proResult.Text);
        mergedText = MergeOcrText(mergedText, sparseResult.Text);

        // Drawings put most dimension text vertical, which the upright passes
        // cannot read at all. Read the processed image rotated 90 degrees
        // clockwise with sparse segmentation and merge any lines the upright
        // passes missed; a second, upscaled rotated pass catches smaller
        // vertical text. But only when the upright passes read the page
        // poorly: on an upright text page the rotated passes only produce
        // garbage (on the Attention paper they appended ~400 lines of
        // single-character fragments and halved the delivered precision),
        // while a drawing reads at low confidence upright (35% here versus
        // 90% for clean text) and genuinely needs the rotated pass. The word
        // floor keeps sparse but confident drawings (few horizontal labels)
        // on the rotated path too.
        var uprightWordCount = CountWords(result.Text);
        var uprightReadsWell = result.Confidence >= 0.60 && uprightWordCount >= 100;
        AddLog($"OCR upright read: {uprightWordCount} word(s), {result.Confidence:P0} confidence; rotated passes {(uprightReadsWell ? "skipped (page already read well)" : "enabled")}.");
        if (!uprightReadsWell)
        {
            using (var rotated = Rotate90Clockwise(processed))
            {
                var rotatedResult = await engine.RecognizeAsync(rotated, PageSegMode.SparseText);
                AddLog($"OCR rotated pass: {rotatedResult.BoundingBoxes.Count} word(s), {rotatedResult.Confidence:P0} confidence.");
                mergedText = MergeOcrText(mergedText, rotatedResult.Text, minAlphanumeric: 2);

                if (rotated.Width <= 7000 && rotated.Height <= 7000)
                {
                    using var rotatedBig = Upscale2x(rotated);
                    var rotatedBigResult = await engine.RecognizeAsync(rotatedBig, PageSegMode.SparseText);
                    AddLog($"OCR rotated+upscaled pass: {rotatedBigResult.BoundingBoxes.Count} word(s), {rotatedBigResult.Confidence:P0} confidence.");
                    mergedText = MergeOcrText(mergedText, rotatedBigResult.Text, minAlphanumeric: 2);
                }
            }
        }

        OcrText = mergedText;
        Confidence = result.Confidence;

        AddLog($"OCR completed. Confidence: {Confidence:P2}");

        if (string.IsNullOrWhiteSpace(OcrText))
        {
            AddLog("No text recognized — try a larger region / different window, or disable preprocessing for clean screenshots.");
        }
        else
        {
            var preview = OcrText.Length > 200
                ? OcrText.Substring(0, 200) + "..."
                : OcrText;
            AddLog($"Recognized text ({OcrWordCount} word(s)):\n{preview}");

            // Snipping-tool behaviour: the extracted text is already on the
            // clipboard, so the next Ctrl+V anywhere pastes it.
            try
            {
                System.Windows.Clipboard.SetText(OcrText);
                AddLog("Text copied to clipboard automatically.");
            }
            catch (Exception clipEx)
            {
                AddLog($"Could not copy to clipboard: {clipEx.Message}");
            }
        }

        // Check low confidence
        if (Confidence < LowConfidenceThreshold)
        {
            AddLog($"WARNING: Low confidence ({Confidence:P2}). Automation may be unreliable.");
        }

        StatusMessage = $"OCR done ({Confidence:P0} confidence)";
    }

    [RelayCommand]
    private void CopyToClipboard()
    {
        if (string.IsNullOrWhiteSpace(OcrText))
        {
            AddLog("No OCR text to copy.");
            return;
        }

        try
        {
            Clipboard.SetText(OcrText);
            AddLog("Text copied to clipboard.");
            StatusMessage = "Copied to clipboard";
        }
        catch (Exception ex)
        {
            AddLog($"Error copying to clipboard: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task RunAutomationAsync()
    {
        if (string.IsNullOrWhiteSpace(OcrText))
        {
            AddLog("No OCR text available. Please run OCR first.");
            return;
        }

        // Check if target window is elevated
        if (_lastTargetWindow.HasValue)
        {
            Win32Api.GetWindowThreadProcessId(_lastTargetWindow.Value, out int pid);
            if (ProcessElevationChecker.IsProcessElevated(pid))
            {
                AddLog("ERROR: Target window is elevated. Automation blocked for security.");
                AddLog("To automate elevated windows, run this application as Administrator.");
                StatusMessage = "Blocked: elevated window";
                MessageBox.Show(
                    "The target window is running elevated (as Administrator).\n" +
                    "For security, automation of elevated windows is blocked.\n" +
                    "Please run this application as Administrator to enable automation.",
                    "Elevated Window Blocked",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }
        }

        // Check low confidence warning
        if (Confidence < LowConfidenceThreshold)
        {
            var result = MessageBox.Show(
                $"OCR confidence is low ({Confidence:P0}).\n" +
                "Automation may produce incorrect results.\n\n" +
                "Do you want to continue?",
                "Low Confidence Warning",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result != MessageBoxResult.Yes)
            {
                AddLog("Automation cancelled by user (low confidence).");
                return;
            }
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Running automation...";
            AddLog("Matching OCR text against rules...");

            var actions = _mappingService.MatchText(OcrText);

            if (actions.Count == 0)
            {
                AddLog("No matching automation rules found.");
                StatusMessage = "No matching rules";
                return;
            }

            AddLog($"Found {actions.Count} action(s) to execute.");

            await _automationService.ExecuteActionsAsync(actions, _lastTargetWindow);

            AddLog("Automation completed successfully.");
            StatusMessage = "Automation complete";
        }
        catch (UnauthorizedAccessException ex)
        {
            AddLog($"ERROR: Access denied - {ex.Message}");
            AddLog("Run as Administrator to automate this window.");
            StatusMessage = "Access denied";
        }
        catch (Exception ex)
        {
            AddLog($"Error during automation: {ex.Message}");
            StatusMessage = "Automation failed";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task UndoAsync()
    {
        if (!_automationService.CanUndo)
        {
            AddLog("Nothing to undo.");
            return;
        }

        try
        {
            await _automationService.UndoLastActionAsync();
            AddLog("Last action undone.");
            StatusMessage = "Action undone";
        }
        catch (Exception ex)
        {
            AddLog($"Error undoing action: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task LoadMappingsAsync()
    {
        try
        {
            var filePath = Path.Combine(Utilities.ResourceExtractor.AppBaseDirectory(), "sample_mappings.json");
            await _mappingService.LoadRulesAsync(filePath);

            MappingRules.Clear();
            foreach (var rule in _mappingService.Rules.Rules)
            {
                MappingRules.Add(rule);
            }

            AddLog($"Loaded {MappingRules.Count} mapping rule(s).");
        }
        catch (Exception ex)
        {
            AddLog($"Error loading mappings: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task SaveMappingsAsync()
    {
        var errors = _mappingService.ValidateRules();
        if (errors.Count > 0)
        {
            foreach (var error in errors) AddLog($"Rule validation error: {error}");
            AddLog($"Save blocked: {errors.Count} rule validation error(s). Fix the rules and try again.");
            StatusMessage = "Rule validation failed";
            return;
        }

        try
        {
            var filePath = Path.Combine(Utilities.ResourceExtractor.AppBaseDirectory(), "sample_mappings.json");
            await _mappingService.SaveRulesAsync(filePath);
            AddLog("Mappings saved successfully.");
        }
        catch (Exception ex)
        {
            AddLog($"Error saving mappings: {ex.Message}");
        }
    }

    [RelayCommand]
    private void ArrangeRows()
    {
        if (string.IsNullOrWhiteSpace(OcrText))
        {
            AddLog("No OCR text to arrange into rows.");
            return;
        }
        var rows = OcrText
            .Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None)
            .Select(l => System.Text.RegularExpressions.Regex.Replace(l.Trim(), @"\s{2,}", " "))
            .Where(l => l.Length > 0)
            .ToList();
        OcrText = string.Join(Environment.NewLine, rows);
        AddLog($"Arranged into {rows.Count} clean row(s) — notepad view updated.");
        StatusMessage = $"{rows.Count} rows";
    }

    [RelayCommand]
    private void SaveRaster()
    {
        if (_lastCapturedBitmap == null)
        {
            AddLog("Nothing to save — capture a window or region first.");
            return;
        }
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "OcrAutomation");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"capture_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            _lastCapturedBitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            AddLog($"Raster saved: {path}");
            StatusMessage = "Raster saved";
        }
        catch (Exception ex)
        {
            AddLog($"Error saving raster: {ex.Message}");
        }
    }

    // ---- TIFF export commands ----

    /// <summary>Renders the current capture or PDF page to a CAD-ready TIFF.</summary>
    [RelayCommand]
    private async Task ExportTiffAsync()
    {
        if (_lastCapturedBitmap == null)
        {
            AddLog("Nothing to export — capture, import, or open a PDF page first.");
            return;
        }

        var options = CurrentTiffOptions();
        var pages = new List<Bitmap>();
        var ownPages = new List<Bitmap>();
        try
        {
            if (TiffMultiPage && CanExportMultiPage && _importedPdfBytes != null)
            {
                IsBusy = true;
                StatusMessage = "Rendering all pages...";
                var bytes = _importedPdfBytes;
                var dpi = SelectedTiffDpi;
                var count = PdfPageCount;
                var rendered = await Task.Run(() =>
                {
                    var list = new List<Bitmap>(count);
                    for (var page = 0; page < count; page++)
                    {
                        using var sk = PDFtoImage.Conversion.ToImage(bytes, page: page, dpi: dpi);
                        using var data = sk.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                        using var ms = new MemoryStream(data.ToArray());
                        using var tmp = new Bitmap(ms);
                        list.Add(new Bitmap(tmp));
                    }

                    return list;
                });
                pages.AddRange(rendered);
                ownPages.AddRange(rendered);
            }
            else
            {
                pages.Add(_lastCapturedBitmap);
            }

            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "OcrAutomation");
            Directory.CreateDirectory(dir);
            var stem = string.IsNullOrWhiteSpace(ImportedFileName)
                ? $"capture_{DateTime.Now:yyyyMMdd_HHmmss}"
                : Path.GetFileNameWithoutExtension(ImportedFileName);
            var suffix = SuffixFor(options.Mode);
            var path = Path.Combine(dir, $"{stem}{suffix}.tif");

            // One file per page when exporting a whole document, so each sheet can
            // be attached on its own drawing layer. A single page or a capture
            // becomes one file.
            if (TiffMultiPage && pages.Count > 1)
            {
                var written = 0;
                for (var i = 0; i < pages.Count; i++)
                {
                    var pagePath = Path.Combine(dir, $"{stem}_p{i + 1:000}{suffix}.tif");
                    await Task.Run(() => _tiffExport.WriteTiff(pages[i], pagePath, options));
                    written++;
                }

                AddLog($"Exported {written} TIFF page(s) at {options.Dpi} DPI: {dir}");
            }
            else
            {
                var page = pages[0];
                await Task.Run(() => _tiffExport.WriteTiff(page, path, options));
                AddLog($"TIFF written: {path} ({page.Width}x{page.Height}, " +
                       $"{DescribeMode(options.Mode)}, {options.Dpi} DPI) — attach with IMAGEATTACH.");
            }

            StatusMessage = "TIFF exported";
            HasExported = true;
        }
        catch (Exception ex)
        {
            AddLog($"Error exporting TIFF: {ex.Message}");
            StatusMessage = "Export failed";
        }
        finally
        {
            foreach (var bitmap in ownPages) bitmap.Dispose();
            IsBusy = false;
        }
    }

    /// <summary>
    /// Exports the current capture as a vector file (SVG or DXF). DXF R12 is
    /// readable by AutoCAD, LibreCAD, QCAD and MicroStation; SVG is useful for
    /// review and for editors that import paths.
    /// </summary>
    [RelayCommand]
    private async Task ExportVectorAsync(string? formatArg)
    {
        if (_lastCapturedBitmap == null)
        {
            AddLog("Nothing to vectorize — capture, import, or open a PDF page first.");
            return;
        }

        var format = string.Equals(formatArg, "dxf", StringComparison.OrdinalIgnoreCase)
            ? VectorFormat.Dxf
            : VectorFormat.Svg;
        var ext = format == VectorFormat.Dxf ? "dxf" : "svg";
        var label = format == VectorFormat.Dxf ? "DXF (AutoCAD R12)" : "SVG";

        try
        {
            IsBusy = true;
            StatusMessage = $"Vectorizing to {label}...";
            var bitmap = _lastCapturedBitmap;
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "OcrAutomation");
            Directory.CreateDirectory(dir);
            var stem = string.IsNullOrWhiteSpace(ImportedFileName)
                ? $"capture_{DateTime.Now:yyyyMMdd_HHmmss}"
                : Path.GetFileNameWithoutExtension(ImportedFileName);
            var path = Path.Combine(dir, $"{stem}.{ext}");

            var result = await Task.Run(() =>
                _vectorizeService.Vectorize(bitmap, path, format,
                    new VectorizeOptions { FlipY = format == VectorFormat.Dxf }));

            AddLog($"Vector {label} written: {result.FilePath} ({result.ContourCount} contours, {result.PointCount} points).");
            if (format == VectorFormat.Dxf)
                AddLog("DXF: attach/import in AutoCAD with INSERT or use as a tracing base. Text is traced as outlines, not editable text.");
            StatusMessage = $"{label} exported";
            HasExported = true;
        }
        catch (Exception ex)
        {
            AddLog($"Error exporting vector: {ex.Message}");
            StatusMessage = "Vector export failed";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string SuffixFor(TiffColorMode mode) => mode switch
    {
        TiffColorMode.Color24 => "_color",
        TiffColorMode.Bilevel => "_bw",
        _ => "_gray",
    };

    private static string DescribeMode(TiffColorMode mode) => mode switch
    {
        TiffColorMode.Color24 => "24-bit RGB, LZW",
        TiffColorMode.Bilevel => "1-bit, CCITT G4",
        _ => "8-bit grayscale, LZW",
    };

    private static Models.OcrResult PickBetterOcrResult(Models.OcrResult a, Models.OcrResult b)
    {
        static int Score(Models.OcrResult r) => r == null ? -1 : (r.Text ?? string.Empty).Trim().Length;
        int sa = Score(a), sb = Score(b);
        if (sb > sa) { b.EngineName = (b.EngineName ?? "OCR") + " (preprocessed)"; return b; }
        a.EngineName = (a.EngineName ?? "OCR") + " (raw)";
        return a;
    }

    /// <summary>
    /// Rotates a bitmap 90 degrees clockwise. GDI+ rotates clockwise for a
    /// positive angle, so this turns vertical dimension text horizontal for
    /// Tesseract, which cannot read vertical text.
    /// </summary>
    private static Bitmap Rotate90Clockwise(Bitmap source)
    {
        var rotated = new Bitmap(source.Height, source.Width, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(rotated);
        g.TranslateTransform(rotated.Width / 2f, rotated.Height / 2f);
        g.RotateTransform(90);
        g.TranslateTransform(-source.Width / 2f, -source.Height / 2f);
        g.DrawImage(source, 0, 0);
        return rotated;
    }

    /// <summary>2x bicubic upscale, for small text Tesseract would otherwise miss.</summary>
    private static Bitmap Upscale2x(Bitmap source)
    {
        var up = new Bitmap(source.Width * 2, source.Height * 2, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(up);
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        g.DrawImage(source, 0, 0, up.Width, up.Height);
        return up;
    }

    /// <summary>
    /// Appends lines from an extra OCR pass that the main text does not already
    /// have, skipping pure-punctuation noise. The rotated pass reads vertical
    /// dimension text; the main pass reads the rest. Lines are compared by a
    /// normalised key (lowercase, punctuation stripped, single-character
    /// tokens dropped), so a second pass's slightly different reading of the
    /// same line (different OCR noise on subscripts and symbols) is recognised
    /// as the duplicate it is instead of being appended as a near-copy. A
    /// line whose normalised key is empty falls back to its exact text, so
    /// short fragments keep the old behaviour. Rotated merges ask for at
    /// least two letters/digits per line, which drops the single-character
    /// fragments a rotated pass produces on an upright page without dropping
    /// any real dimension value (the shortest, "12", has two).
    /// </summary>
    private static string MergeOcrText(string main, string? extra, int minAlphanumeric = 1)
    {
        if (string.IsNullOrWhiteSpace(extra)) return main ?? string.Empty;
        if (string.IsNullOrWhiteSpace(main)) return extra.Trim();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in main.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
        {
            var t = line.Trim().Trim('\f');
            if (t.Length > 0) seen.Add(NormalisedLineKey(t));
        }
        var merged = new StringBuilder(main.TrimEnd());
        foreach (var line in extra.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
        {
            var t = line.Trim().Trim('\f');
            if (t.Length == 0) continue;
            if (!seen.Add(NormalisedLineKey(t))) continue;
            var alnum = 0;
            foreach (var c in t) if (char.IsLetterOrDigit(c)) alnum++;
            if (alnum < minAlphanumeric) continue;
            merged.AppendLine();
            merged.Append(t);
        }
        return merged.ToString();
    }

    /// <summary>
    /// Dedup key for an OCR line: lowercase, punctuation replaced by spaces,
    /// single-character tokens dropped (they are usually OCR noise on
    /// subscripts and symbols). Returns the exact trimmed line when nothing
    /// is left, so short fragments keep the old exact-match behaviour.
    /// </summary>
    private static string NormalisedLineKey(string line)
    {
        var words = new List<string>();
        var token = new StringBuilder();
        foreach (var c in line.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                token.Append(c);
            }
            else if (token.Length > 0)
            {
                if (token.Length > 1) words.Add(token.ToString());
                token.Clear();
            }
        }
        if (token.Length > 1) words.Add(token.ToString());
        return words.Count > 0 ? string.Join(" ", words) : line;
    }

    /// <summary>Counts whitespace-separated words (letter/digit runs) in OCR text.</summary>
    private static int CountWords(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var count = 0;
        var inWord = false;
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                if (!inWord) { count++; inWord = true; }
            }
            else inWord = false;
        }
        return count;
    }

    [RelayCommand]
    private async Task ImportFileAsync()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import file to raster",
            Filter = "PDF and images (*.pdf;*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff)|*.pdf;*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|PDF files (*.pdf)|*.pdf|Image files (*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            IsBusy = true;
            var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
            ImportedFileName = Path.GetFileName(dlg.FileName);

            if (ext == ".pdf")
            {
                _importedPdfBytes = await File.ReadAllBytesAsync(dlg.FileName);
                PdfPageCount = PDFtoImage.Conversion.GetPageCount(_importedPdfBytes);
                PdfPage = 1;
                AddLog($"PDF imported: {ImportedFileName} ({PdfPageCount} page(s)). Rendering at {SelectedRenderDpi} DPI.");
                await RenderPdfPageAsync(0);
            }
            else
            {
                _importedPdfBytes = null;
                PdfPageCount = 0;
                PdfPage = 0;
                DisposeCapturedImage();
                using var tmp = new Bitmap(dlg.FileName);
                _lastCapturedBitmap = new Bitmap(tmp);
                _lastTargetWindow = null;
                CapturedImage = ConvertBitmapToBitmapSource(_lastCapturedBitmap);
                AddLog($"Image imported: {ImportedFileName} ({_lastCapturedBitmap.Width}x{_lastCapturedBitmap.Height}). Ready for OCR.");
                StatusMessage = "Import complete";

                if (AutoOcrOnCapture)
                    await RecognizeCurrentCaptureAsync();
            }
        }
        catch (Exception ex)
        {
            AddLog($"Error importing file: {ex.Message}");
            StatusMessage = "Import failed";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RenderPdfPageAsync(int zeroBasedPage)
    {
        if (_importedPdfBytes == null || PdfPageCount == 0) return;
        zeroBasedPage = Math.Clamp(zeroBasedPage, 0, PdfPageCount - 1);
        try
        {
            IsBusy = true;
            StatusMessage = $"Rendering page {zeroBasedPage + 1}...";
            var bytes = _importedPdfBytes;
            int dpi = SelectedRenderDpi;
            var pngBytes = await Task.Run(() =>
            {
                using var sk = PDFtoImage.Conversion.ToImage(bytes, page: zeroBasedPage, dpi: dpi);
                using var data = sk.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                return data.ToArray();
            });
            using var ms = new MemoryStream(pngBytes);
            using var tmp = new Bitmap(ms);
            DisposeCapturedImage();
            _lastCapturedBitmap = new Bitmap(tmp);
            _lastTargetWindow = null;
            CapturedImage = ConvertBitmapToBitmapSource(_lastCapturedBitmap);
            PdfPage = zeroBasedPage + 1;
            AddLog($"Page {PdfPage}/{PdfPageCount} rasterized at {dpi} DPI ({_lastCapturedBitmap.Width}x{_lastCapturedBitmap.Height}). CAD-ready PNG via Save Raster.");
            StatusMessage = "Import complete";

            if (AutoOcrOnCapture)
                await RecognizeCurrentCaptureAsync();
        }
        catch (Exception ex)
        {
            AddLog($"Error rendering PDF page: {ex.Message}");
            StatusMessage = "Render failed";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task PdfNextAsync()
    {
        if (_importedPdfBytes == null || PdfPage >= PdfPageCount) return;
        await RenderPdfPageAsync(PdfPage);
    }

    [RelayCommand]
    private async Task PdfPrevAsync()
    {
        if (_importedPdfBytes == null || PdfPage <= 1) return;
        await RenderPdfPageAsync(PdfPage - 2);
    }

    private void AddLog(string message)
    {
        var timestamp = DateTime.Now.ToString("HH:mm:ss");
        Application.Current.Dispatcher.Invoke(() =>
        {
            LogEntries.Add($"[{timestamp}] {message}");
        });
    }

    private BitmapSource ConvertBitmapToBitmapSource(Bitmap bitmap)
    {
        var hBitmap = bitmap.GetHbitmap();
        try
        {
            return System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                System.Windows.Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
        }
        finally
        {
            Win32Api.DeleteObject(hBitmap);
        }
    }
}

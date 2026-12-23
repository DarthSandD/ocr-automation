using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using OcrAutomation.Services;
using OcrAutomation.Services.Interfaces;
using OcrAutomation.Services.OcrEngines;
using OcrAutomation.ViewModels;
using OcrAutomation.Utilities;

namespace OcrAutomation;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private ServiceProvider? _serviceProvider;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Extract tessdata if not present
        try
        {
            var tessdataPath = Path.Combine(ResourceExtractor.AppBaseDirectory(), "tessdata");
            ResourceExtractor.ExtractTessdata(tessdataPath);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Warning: Could not extract Tesseract data: {ex.Message}\nThe application will continue but OCR may not work.", "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        // Theme first, so the window opens in the saved mode (or the
        // --dark / --light launch flag, which wins for this launch only
        // and does not rewrite the saved choice).
        var dark = e.Args.Any(a => string.Equals(a, "--dark", StringComparison.OrdinalIgnoreCase))
            ? true
            : e.Args.Any(a => string.Equals(a, "--light", StringComparison.OrdinalIgnoreCase))
                ? false
                : ThemeManager.LoadSavedChoice();
        ThemeManager.Apply(dark, save: false);

        // Setup DI
        var services = new ServiceCollection();

        // Register services
        services.AddSingleton<IScreenCaptureService, ScreenCaptureService>();
        services.AddSingleton<IPreprocessingPipeline, PreprocessingPipeline>();
        services.AddSingleton<IAutomationService, AutomationService>();
        services.AddSingleton<IMappingService, MappingService>();
        services.AddSingleton<IVectorizeService, VectorizeService>();

        // OCR engines: native Windows OCR (Print Screen/clipboard) first,
        // Tesseract fallback + drawing/sparse path.
        services.AddSingleton<IOcrEngine, WindowsOcrEngine>();
        services.AddSingleton<IOcrEngine, TesseractOcrEngine>();

        // Register ViewModels
        services.AddTransient<MainViewModel>();

        // Register Views
        services.AddTransient<MainWindow>();

        _serviceProvider = services.BuildServiceProvider();

        // Show main window
        var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        mainWindow.Show();

        // Smoke-test hook: preload a deterministic bitmap so UI automation can
        // exercise Export TIFF without window capture or file dialogs.
        if (e.Args.Any(a => string.Equals(a, "--smoke-capture", StringComparison.OrdinalIgnoreCase)))
        {
            if (mainWindow.DataContext is MainViewModel vm)
                vm.LoadSmokeCapture();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _serviceProvider?.Dispose();
        base.OnExit(e);
    }
}


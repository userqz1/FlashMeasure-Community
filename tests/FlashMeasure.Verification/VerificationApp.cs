using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FlashMeasure.App;

/// <summary>
/// Standalone isolated verification host (tests/FlashMeasure.Verification).
/// Keeps all 12 automated UI/SDK/Comm/Simulation verification suites completely out of the
/// commercial FlashMeasure.exe deliverable.
/// </summary>
public partial class App : Application
{
    private static readonly string[] DefaultAllSuites =
    [
        "--verify-manual-flow", "--verify-chapters", "--verify-tools",
        "--verify-alignment", "--verify-instrument", "--verify-sdk-features",
        "--verify-sdk-precision", "--verify-software", "--verify-polish",
        "--verify-i18n", "--verify-comm", "--verify-sim-all", "--verify-tools-gallery"
    ];

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        CommercialRuntime.InstallGlobalLogging();
        WpfLocalizer.InstallGlobalHook();

        try
        {
            var startupSettings = FlashMeasure.Core.LocalSettingsStore.Load();
            UiStrings.CurrentLanguage = startupSettings.UiLanguage;
            AppTheme.ApplyFromSettings(startupSettings);
        }
        catch { }

        var args = e.Args.Length > 0 ? e.Args : DefaultAllSuites;

        var menu = new MainMenuWindow();
        MainWindow = menu;
        PrepareHiddenVerification(menu);
        menu.Show();

        if (args.Contains("--preview"))
        {
            var folder = Path.Combine(AppContext.BaseDirectory, "acceptance");
            Directory.CreateDirectory(folder);
            await ExportVisual(menu, Path.Combine(folder, "main-menu-preview.png"));
            Shutdown(0);
            return;
        }

        var root = Path.Combine(AppContext.BaseDirectory, "acceptance", DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        Directory.CreateDirectory(root);
        MainWindow? workspace = null;
        try
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var before = CountProductionRecords();
            var startupWorkspaceCount = Windows.OfType<MainWindow>().Count();
            if (startupWorkspaceCount > 0) throw new Exception("正常启动不应创建测量工作台。");
            await ExportVisual(menu, Path.Combine(root, "main-menu.png"));
            workspace = menu.OpenWorkspace(false, true, root);

            var skipBaseFlow = args.Length == 1 && args[0] is "--verify-sdk-precision" or "--verify-i18n" or "--verify-comm" or "--verify-sim-all" or "--verify-tools-gallery";
            var receipt = skipBaseFlow ? null : await workspace.VerifyManualFlowAsync(root);
            object? chapters = null; if (args.Contains("--verify-chapters")) chapters = await workspace.VerifyChaptersAsync(root);
            object? toolExtensions = null; if (args.Contains("--verify-tools")) toolExtensions = await workspace.VerifyToolExtensionsAsync(root);
            object? alignment = null; if (args.Contains("--verify-alignment")) alignment = await workspace.VerifyAlignmentAsync(root);
            object? instrument = null; if (args.Contains("--verify-instrument")) instrument = await workspace.VerifyInstrumentFeaturesAsync(root);
            object? sdkFeatures = null; if (args.Contains("--verify-sdk-features")) sdkFeatures = await workspace.VerifySdkFeaturesAsync(root);
            object? precision = null; if (args.Contains("--verify-sdk-precision")) precision = await workspace.VerifyPrecisionMetrologyAsync(root);
            object? softwareFeatures = null; if (args.Contains("--verify-software")) softwareFeatures = await workspace.VerifySoftwareFeaturesAsync(root);
            object? polishFeatures = null; if (args.Contains("--verify-polish")) polishFeatures = await workspace.VerifyPolishFeaturesAsync(root, menu);
            object? i18nAudit = null; if (args.Contains("--verify-i18n")) i18nAudit = await workspace.VerifyCommercialI18nAsync(root, menu);
            object? commVerify = null; if (args.Contains("--verify-comm")) commVerify = await workspace.VerifyIndustrialCommAsync(root);
            object? simAllVerify = null; if (args.Contains("--verify-sim-all")) simAllVerify = await workspace.VerifyFullSimulationAsync(root, menu);
            object? toolsGalleryVerify = null; if (args.Contains("--verify-tools-gallery")) toolsGalleryVerify = await workspace.VerifyAllToolsGalleryAsync(root);

            workspace.Close();
            workspace = null;
            if (CountProductionRecords() != before) throw new Exception("隔离验收污染了正常连续测量记录。");

            File.WriteAllText(Path.Combine(root, "manual-flow.json"), JsonSerializer.Serialize(new
            {
                Startup = "main-menu",
                DefaultWorkspaceCount = startupWorkspaceCount,
                StartupHasNoMeasurementWorkspace = startupWorkspaceCount == 0,
                NormalRecordsUnchanged = true,
                Flow = receipt,
                Chapters = chapters,
                ToolExtensions = toolExtensions,
                Alignment = alignment,
                Instrument = instrument,
                SdkFeatures = sdkFeatures,
                PrecisionMetrology = precision,
                SoftwareFeatures = softwareFeatures,
                PolishFeatures = polishFeatures,
                I18nAudit = i18nAudit,
                IndustrialComm = commVerify,
                FullSimulation = simAllVerify,
                AllToolsGallery = toolsGalleryVerify
            }, new JsonSerializerOptions { WriteIndented = true }));

            Shutdown(0);
        }
        catch (Exception error)
        {
            try { workspace?.Close(); } catch { }
            File.WriteAllText(Path.Combine(root, "error.txt"), error.ToString());
            Shutdown(1);
        }
    }

    private static int CountProductionRecords()
    {
        var dir = Path.Combine(FlashMeasure.Core.LocalSettingsStore.Load().DataDirectory, "records");
        return Directory.Exists(dir) ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length : 0;
    }

    internal static void PrepareHiddenVerification(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -20000;
        window.Top = -20000;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
    }

    internal static async Task ExportVisual(Window window, string path)
    {
        await window.Dispatcher.InvokeAsync(() =>
        {
            var content = (FrameworkElement)window.Content;
            content.UpdateLayout();
            var render = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            render.Render(content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(render));
            using var stream = File.Create(path);
            encoder.Save(stream);
        }, DispatcherPriority.ApplicationIdle);
    }
}

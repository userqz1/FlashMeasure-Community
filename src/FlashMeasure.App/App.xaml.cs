using System.IO;
using System.Windows;
using FlashMeasure.Core;
using FlashMeasure.Core.Licensing;

namespace FlashMeasure.App;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        CommercialRuntime.InstallGlobalLogging();
        Exit += (_, _) =>
        {
            CommercialRuntime.LogInfo("Application exiting normally.");
            CommercialRuntime.ReleaseSingleInstance();
        };

        if (!CommercialRuntime.TryAcquireSingleInstance(false))
        {
            CommercialRuntime.LogInfo("Second instance detected; activated existing instance and exiting.");
            Shutdown(0);
            return;
        }

        WpfLocalizer.InstallGlobalHook();
        DispatcherUnhandledException += (_, a) =>
        {
            CommercialRuntime.LogError("DispatcherUnhandledException", a.Exception);
            UiDialog.Show(
                a.Exception.Message + "\n\n" + UiStrings.L("详细错误日志已写入本机诊断目录，可在「关于与支持 → 导出诊断包」中打包反馈。", "Error details have been logged locally. You can export a diagnostic bundle from About & Support."),
                UiStrings.T("dialog.op_incomplete"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            a.Handled = true;
        };

        LocalSettings startupSettings = new();
        try
        {
            startupSettings = LocalSettingsStore.Load();
            UiStrings.CurrentLanguage = startupSettings.UiLanguage;
            AppTheme.ApplyFromSettings(startupSettings);
        }
        catch (Exception ex)
        {
            CommercialRuntime.LogWarning("Failed to load local settings at startup; using defaults.", ex);
            UiDialog.Show(
                UiStrings.L("检测到本机配置文件损坏，已暂时按安全默认配置启动（未覆盖原文件，请检查 options.json）。\n\n", "Corrupt local settings detected; running with safe defaults (original file preserved).\n\n") + ex.Message,
                UiStrings.L("配置读取提示", "Configuration Notice"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        // Commercial trial/offline license gate: automatically engages when license-pubkey.pem is deployed
        try
        {
            EcdsaOfflineLicenseProvider.TryConfigureFromPublicKeyFile();
        }
        catch (Exception ex)
        {
            CommercialRuntime.LogError("Failed to initialize license public key.", ex);
            UiDialog.Show(
                UiStrings.L("商业授权公钥文件损坏，无法启动软件：\n", "License public key file is invalid:\n") + ex.Message,
                UiStrings.L("授权初始化失败", "License Initialization Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        if (LicenseService.EnforceAtStartup)
        {
            var lic = LicenseService.Current.Validate();
            if (!lic.IsOperational)
            {
                var actDlg = new LicenseActivationWindow(requiredForStartup: true);
                if (actDlg.ShowDialog() != true || !LicenseService.Current.Validate().IsOperational)
                {
                    Shutdown(0);
                    return;
                }
            }
        }

        SplashWindow? splash = null;
        try
        {
            try
            {
                splash = new SplashWindow();
                splash.Show();
                splash.UpdateStage(UiStrings.L("正在加载界面主题与语言资源…", "Loading theme & localization resources…"), 55);
                await Task.Delay(120);
            }
            catch
            {
                splash = null;
            }

            var menu = new MainMenuWindow();
            MainWindow = menu;
            splash?.UpdateStage(UiStrings.L("正在启动测量工作台…", "Launching metrology workbench…"), 95);
            menu.Show();
            if (splash is not null)
            {
                await Task.Delay(80);
                splash.Close();
                splash = null;
            }

            // Crash-recovery checkpoint check (B1-10)
            TryPromptCrashRecovery(menu, startupSettings);

            // Open associated .fmprog / .fmint / .fmrec file directly when double-clicked from Windows Explorer
            if (e.Args.Length > 0)
            {
                var fileArg = e.Args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal) && File.Exists(a));
                if (!string.IsNullOrWhiteSpace(fileArg))
                {
                    var ext = Path.GetExtension(fileArg).ToLowerInvariant();
                    if (ext is ".fmprog" or ".fmint" or ".fmrec")
                        menu.OpenWorkspace(production: ext is ".fmint" or ".fmrec", initialProgramPath: fileArg);
                }
            }
        }
        finally
        {
            if (splash is not null)
            {
                try { splash.Close(); } catch { }
            }
        }
    }

    private static void TryPromptCrashRecovery(MainMenuWindow menu, LocalSettings settings)
    {
        try
        {
            var cp = SessionRecoveryStore.TryLoadCrashCheckpoint(settings.DataDirectory, out var warning);
            if (!string.IsNullOrWhiteSpace(warning)) CommercialRuntime.LogWarning(warning);
            if (cp is null) return;
            var msg = UiStrings.L(
                $"检测到上次连续测量会话未正常关闭（保存于 {cp.UpdatedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}）：\n" +
                $"• 程序：{cp.ProgramName}\n• 批号：{cp.LotNumber} · 串行：{cp.SerialNumber} · 合格 {cp.OkCount} / 不良 {cp.NgCount}\n\n" +
                "是否立即打开上次测量程序继续作业？（选“否”将清除此恢复记录）",
                $"Unclean shutdown detected ({cp.UpdatedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}):\n" +
                $"• Program: {cp.ProgramName}\n• Lot: {cp.LotNumber} · Serial: {cp.SerialNumber} · OK {cp.OkCount} / NG {cp.NgCount}\n\n" +
                "Reopen the previous program to continue? (Choosing No clears this checkpoint.)");
            var res = UiDialog.Show(menu, msg, UiStrings.L("异常退出恢复提示", "Session Recovery"), MessageBoxButton.YesNo, MessageBoxImage.Question);
            SessionRecoveryStore.ClearCheckpoint(settings.DataDirectory);
            if (res == MessageBoxResult.Yes && !string.IsNullOrWhiteSpace(cp.ProgramPath) && File.Exists(cp.ProgramPath))
            {
                menu.OpenWorkspace(production: true, initialProgramPath: cp.ProgramPath);
            }
        }
        catch (Exception ex)
        {
            CommercialRuntime.LogWarning("Crash recovery check failed.", ex);
        }
    }
}

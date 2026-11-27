using System.IO;
using System.Windows;
using System.Windows.Threading;
using STLoader.Services;
using STLoader.Views;

namespace STLoader;

public partial class App : Application
{
    private void Application_Startup(object sender, StartupEventArgs e)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var configSvc = new ConfigService();
        var config = configSvc.LoadOrCreate();
        ThemeService.ApplyTheme(config.Theme);

        if (!config.PrerequisitesChecked)
        {
            var checks = PrerequisiteService.CheckAll(config.SteamPath);
            if (PrerequisiteService.HasMissingPrerequisites(checks))
            {
                var dlg = new PrerequisiteDialog(checks, config.SteamPath);
                var proceed = dlg.ShowDialog();
                if (proceed != true)
                {
                    Shutdown(0);
                    return;
                }
            }

            config.PrerequisitesChecked = true;
            configSvc.Save(config);
        }

        var main = new MainWindow();
        MainWindow = main;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        main.Show();
    }

    private void Application_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            var cfg = new ConfigService();
            var logPath = Path.Combine(cfg.ResolvePath("logs"), $"stloader-{DateTime.Now:yyyyMMdd}.log");
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            File.AppendAllText(logPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [FATAL] [UI] {e.Exception}{Environment.NewLine}");
        }
        catch
        {
            // Ignore logging failures during crash handling.
        }

        MessageBox.Show(
            $"STLoader encountered an error:\n\n{e.Exception.Message}",
            "STLoader",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }
}

using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using STLoader.Services;
using STLoader.Views;

namespace STLoader;

public partial class App : Application
{
    private int _crashDialogOpen;
    private long _lastCrashShownTick;

    private void Application_Startup(object sender, StartupEventArgs e)
    {
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;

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

    private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            CrashLogService.WriteCrashReport(ex, "AppDomain");
    }

    private void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        CrashLogService.WriteCrashReport(e.Exception, "UnobservedTask");
        e.SetObserved();
    }

    private void Application_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        var artifact = CrashLogService.WriteCrashReport(e.Exception, "UI");

        // Guard against cascaded UI/render exception storms opening dozens of dialogs at once.
        var now = Environment.TickCount64;
        if (Interlocked.CompareExchange(ref _crashDialogOpen, 1, 0) != 0)
            return;

        if (now - _lastCrashShownTick < 1500)
        {
            Interlocked.Exchange(ref _crashDialogOpen, 0);
            return;
        }

        try
        {
            _lastCrashShownTick = now;
            var dlg = new CrashReportDialog(artifact);
            if (MainWindow is { IsVisible: true })
                dlg.Owner = MainWindow;
            dlg.ShowDialog();

            if (dlg.ShouldExitApp)
                Shutdown(1);
        }
        catch
        {
            // Fallback only if dialog creation itself fails.
        }
        finally
        {
            Interlocked.Exchange(ref _crashDialogOpen, 0);
        }
    }
}

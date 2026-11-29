using System.Diagnostics;
using System.IO;
using System.Windows;
using STLoader.Services;

namespace STLoader.Views;

public partial class CrashReportDialog : Window
{
    private readonly CrashReportArtifact _artifact;

    public bool ShouldExitApp { get; private set; }

    public CrashReportDialog(CrashReportArtifact artifact)
    {
        InitializeComponent();
        ThemeService.HookTitleBarOnSourceInitialized(this);
        _artifact = artifact;

        SummaryText.Text = string.IsNullOrWhiteSpace(artifact.SummaryMessage)
            ? "An unexpected error occurred."
            : artifact.SummaryMessage;
        PathText.Text = $"Crash log saved to: {artifact.FilePath}";
        ReportBox.Text = artifact.SanitizedReport;
    }

    private void OpenCrashLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (File.Exists(_artifact.FilePath))
            {
                Process.Start(new ProcessStartInfo(_artifact.FilePath) { UseShellExecute = true });
                ActionStatusText.Text = "Opened crash log file.";
            }
            else
            {
                OpenCrashFolder_Click(sender, e);
            }
        }
        catch
        {
            ActionStatusText.Text = $"Could not open file directly. Path: {_artifact.FilePath}";
        }
    }

    private void OpenCrashFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_artifact.DirectoryPath);
            if (File.Exists(_artifact.FilePath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_artifact.FilePath}\"") { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_artifact.DirectoryPath}\"") { UseShellExecute = true });
            ActionStatusText.Text = "Opened crash logs folder.";
        }
        catch
        {
            ActionStatusText.Text = $"Folder: {_artifact.DirectoryPath}";
        }
    }

    private void SendBugReport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var cfgSvc = new ConfigService();
            var cfg = cfgSvc.LoadOrCreate();
            var logger = new AppLogger(cfgSvc.ResolvePath(cfg.LogDir));
            var feedback = new FeedbackService(cfg, logger);

            var title = $"[Crash] {SummaryText.Text}";
            if (title.Length > 100)
                title = title[..100];

            var dlg = new FeedbackDialog(feedback, cfg, initialKind: "bug", initialTitle: title, initialDetails: _artifact.SanitizedReport)
            {
                Owner = this
            };
            dlg.ShowDialog();
        }
        catch
        {
            try
            {
                var repo = "KHILVANSH/STLoader";
                var url = $"https://github.com/{repo}/issues/new?labels=bug&title={Uri.EscapeDataString("[Crash] " + SummaryText.Text)}";
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
                ActionStatusText.Text = "Could not open bug report window.";
            }
        }
    }

    private void CopyReport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_artifact.SanitizedReport);
            ActionStatusText.Text = "Crash report copied to clipboard.";
        }
        catch
        {
            ActionStatusText.Text = "Clipboard unavailable.";
        }
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        ShouldExitApp = false;
        Close();
    }

    private void ExitApp_Click(object sender, RoutedEventArgs e)
    {
        ShouldExitApp = true;
        Close();
    }
}

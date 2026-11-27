using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using STLoader.Services;

namespace STLoader.Views;

public partial class PrerequisiteDialog : Window
{
    private readonly string? _steamPath;
    private List<PrerequisiteItem> _items;

    public sealed class PrerequisiteRow
    {
        public required string Name { get; init; }
        public required string Detail { get; init; }
        public required string OfficialDownloadUrl { get; init; }
        public required bool IsInstalled { get; init; }
        public string StatusBadge => IsInstalled ? "[OK]" : "[MISSING]";
    }

    public PrerequisiteDialog(List<PrerequisiteItem> items, string? steamPath)
    {
        InitializeComponent();
        ThemeService.HookTitleBarOnSourceInitialized(this);
        _items = items;
        _steamPath = steamPath;
        BindItems();
    }

    private void BindItems()
    {
        ItemsList.ItemsSource = _items.Select(i => new PrerequisiteRow
        {
            Name = i.Name,
            Detail = i.Detail,
            OfficialDownloadUrl = i.OfficialDownloadUrl,
            IsInstalled = i.IsInstalled
        }).ToList();

        var missingCount = _items.Count(i => !i.IsInstalled);
        SummaryText.Text = missingCount == 0
            ? "All prerequisites are installed and ready."
            : $"{missingCount} prerequisite(s) not detected. Download from official websites below, or close the app.";
    }

    private void OpenUrl_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string url)
            OpenBrowser(url);
    }

    private void DownloadMissing_Click(object sender, RoutedEventArgs e)
    {
        var missing = _items.Where(i => !i.IsInstalled).ToList();
        foreach (var item in missing)
            OpenBrowser(item.OfficialDownloadUrl);
    }

    private void ReCheck_Click(object sender, RoutedEventArgs e)
    {
        _items = PrerequisiteService.CheckAll(_steamPath);
        BindItems();
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void CloseApp_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private static void OpenBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Ignore browser launch error.
        }
    }
}

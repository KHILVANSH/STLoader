using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using STLoader.Models;
using STLoader.Services;
using STLoader.ViewModels;

namespace STLoader.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private bool _webViewReady;
    private string? _cachedHlsScript;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel();
        DataContext = _vm;

        _vm.ProcessingLogs.CollectionChanged += ProcessingLogs_CollectionChanged;

        Loaded += (_, _) => SearchBox.Focus();
        Closed += (_, _) =>
        {
            StopWebViewVideo();
            _vm.Dispose();
        };
    }

    private void ProcessingLogs_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (ProcessingLogsBox.Items.Count > 0)
        {
            ProcessingLogsBox.ScrollIntoView(ProcessingLogsBox.Items[^1]);
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            FocusSearchBox();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.OemQuestion && Keyboard.Modifiers == ModifierKeys.None && !IsTextInputFocused())
        {
            FocusSearchBox();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (_vm.IsConfirmOpen)
            {
                if (!_vm.IsInstalling)
                {
                    StopWebViewVideo();
                    _vm.CloseConfirmPanel();
                    FocusSelectedCardOrList();
                }
                e.Handled = true;
                return;
            }

            if (_vm.IsCloudPanelOpen)
            {
                _vm.IsCloudPanelOpen = false;
                e.Handled = true;
                return;
            }

            if (_vm.IsSettingsTab)
            {
                _vm.ActiveTab = ViewTabMode.Search;
                e.Handled = true;
                return;
            }

            if (!string.IsNullOrEmpty(_vm.SearchQuery))
            {
                _vm.SearchQuery = string.Empty;
                FocusSearchBox();
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Enter && _vm.IsConfirmOpen && !IsTextInputFocused() && !ResultsList.IsKeyboardFocusWithin)
        {
            if (Keyboard.FocusedElement is not Button && _vm.AddToSteamCommand.CanExecute(null))
            {
                _vm.AddToSteamCommand.Execute(null);
                e.Handled = true;
            }
        }
    }

    private bool IsTextInputFocused() => Keyboard.FocusedElement is TextBox;

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && _vm.Results.Count > 0)
        {
            if (_vm.SelectedIndex < 0)
                _vm.SelectedIndex = 0;

            FocusSelectedCardOrList();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _vm.Results.Count > 0)
        {
            if (_vm.SelectedIndex < 0)
                _vm.SelectedIndex = 0;

            StopWebViewVideo();
            _vm.OpenConfirmFor(_vm.SelectedGame);
            e.Handled = true;
        }
    }

    private void ResultsList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm.Results.Count == 0) return;

        var columns = EstimateGridColumns();
        var current = Math.Max(0, _vm.SelectedIndex);
        var next = current;

        switch (e.Key)
        {
            case Key.Right:
                next = Math.Min(_vm.Results.Count - 1, current + 1);
                break;
            case Key.Left:
                next = Math.Max(0, current - 1);
                break;
            case Key.Down:
                next = Math.Min(_vm.Results.Count - 1, current + columns);
                break;
            case Key.Up:
                if (current - columns < 0)
                {
                    FocusSearchBox();
                    e.Handled = true;
                    return;
                }
                next = current - columns;
                break;
            case Key.Enter:
                if (_vm.IsConfirmOpen && _vm.ConfirmGame == _vm.SelectedGame)
                {
                    if (_vm.AddToSteamCommand.CanExecute(null))
                        _vm.AddToSteamCommand.Execute(null);
                }
                else
                {
                    StopWebViewVideo();
                    _vm.OpenConfirmFor(_vm.SelectedGame);
                }
                e.Handled = true;
                return;
            default:
                return;
        }

        if (next != current)
        {
            _vm.SelectedIndex = next;
            ResultsList.ScrollIntoView(ResultsList.SelectedItem);
            if (ResultsList.ItemContainerGenerator.ContainerFromIndex(next) is ListBoxItem lbi)
                lbi.Focus();
        }
        e.Handled = true;
    }

    private void ResultItem_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Ignore clicks on inner checkboxes/buttons inside Loaded cards.
        if (e.OriginalSource is DependencyObject dep)
        {
            var parent = dep;
            while (parent is not null && parent is not ListBoxItem)
            {
                if (parent is Button || parent is CheckBox)
                    return;
                parent = System.Windows.Media.VisualTreeHelper.GetParent(parent);
            }
        }

        if (sender is ListBoxItem item && item.DataContext is GameItemViewModel vm)
        {
            StopWebViewVideo();
            _vm.OpenConfirmFor(vm);
        }
    }

    private void MediaStrip_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        StopWebViewVideo();
    }

    private void ChangeSteamPath_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Steam installation folder",
            InitialDirectory = Directory.Exists(_vm.SteamPathDisplay)
                ? _vm.SteamPathDisplay
                : @"C:\Program Files (x86)\Steam"
        };

        if (dialog.ShowDialog(this) == true)
        {
            _vm.SetSteamPath(dialog.FolderName);
        }
    }

    private void BrowseCloudFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Google Drive, OneDrive, or Cloud Sync folder"
        };

        if (dialog.ShowDialog(this) == true)
        {
            _vm.SelectDetectedCloudFolder(dialog.FolderName);
        }
    }

    private void UseDetectedCloudFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is string folder)
        {
            _vm.SelectDetectedCloudFolder(folder);
        }
    }

    private void OpenPrerequisites_Click(object sender, RoutedEventArgs e)
    {
        var items = PrerequisiteService.CheckAll(_vm.SteamPathDisplay);
        var dlg = new PrerequisiteDialog(items, _vm.SteamPathDisplay) { Owner = this };
        dlg.ShowDialog();
    }

    private void OpenReleasePage_Click(object sender, RoutedEventArgs e)
    {
        var url = _vm.LastUpdateResult?.ReleaseUrl ?? $"https://github.com/{_vm.UpdateRepo}/releases/latest";
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Ignore browser failure.
        }
    }

    private async void PlayTrailer_Click(object sender, RoutedEventArgs e)
    {
        var active = _vm.ConfirmGame?.ActiveMediaItem;
        var url = active is not null && active.IsVideo
            ? active.MediaUrl
            : _vm.ConfirmGame?.TrailerUrl;

        if (string.IsNullOrWhiteSpace(url)) return;

        try
        {
            _vm.TrailerError = null;
            _vm.IsTrailerPlaying = true;

            if (!_webViewReady)
            {
                var userData = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "STLoader", "WebView2");
                Directory.CreateDirectory(userData);
                var env = await CoreWebView2Environment.CreateAsync(userDataFolder: userData);
                await TrailerWebView.EnsureCoreWebView2Async(env);
                TrailerWebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                TrailerWebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
                _webViewReady = true;
            }

            var html = BuildHlsPlayerHtml(url);
            TrailerWebView.NavigateToString(html);
        }
        catch (Exception ex)
        {
            _vm.IsTrailerPlaying = false;
            _vm.TrailerError = $"Inline player unavailable ({ex.Message}). Use Browser.";
        }
    }

    private void StopTrailer_Click(object sender, RoutedEventArgs e)
    {
        StopWebViewVideo();
    }

    private void StopWebViewVideo()
    {
        _vm.IsTrailerPlaying = false;
        if (_webViewReady && TrailerWebView.CoreWebView2 is not null)
        {
            try
            {
                TrailerWebView.NavigateToString("<html><body style='background:#07080B'></body></html>");
            }
            catch
            {
                // Ignore if disposing.
            }
        }
    }

    private void OpenTrailerBrowser_Click(object sender, RoutedEventArgs e)
    {
        var active = _vm.ConfirmGame?.ActiveMediaItem;
        var url = active is not null && active.IsVideo
            ? active.MediaUrl
            : _vm.ConfirmGame?.TrailerUrl;
        if (string.IsNullOrWhiteSpace(url)) return;

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            _vm.TrailerError = "Could not launch browser for trailer URL.";
        }
    }

    private string BuildHlsPlayerHtml(string streamUrl)
    {
        var hlsJs = GetEmbeddedHlsScript();
        var encodedUrl = WebUtility.HtmlEncode(streamUrl);
        var jsUrl = System.Text.Json.JsonSerializer.Serialize(streamUrl);

        return $$"""
        <!DOCTYPE html>
        <html>
        <head>
        <meta charset="utf-8"/>
        <style>
          html, body { margin: 0; padding: 0; width: 100%; height: 100%; background: #07080B; overflow: hidden; }
          video { width: 100%; height: 100%; object-fit: contain; background: #07080B; }
        </style>
        </head>
        <body>
        <video id="vid" controls autoplay muted playsinline></video>
        <script>{{hlsJs}}</script>
        <script>
          const video = document.getElementById('vid');
          const src = {{jsUrl}};
          if (typeof Hls !== 'undefined' && Hls.isSupported() && src.includes('.m3u8')) {
            const hls = new Hls({ enableWorker: false });
            hls.loadSource(src);
            hls.attachMedia(video);
            hls.on(Hls.Events.MANIFEST_PARSED, () => { video.play().catch(() => {}); });
          } else {
            video.src = src;
            video.play().catch(() => {});
          }
        </script>
        </body>
        </html>
        """;
    }

    private string GetEmbeddedHlsScript()
    {
        if (_cachedHlsScript is not null) return _cachedHlsScript;

        var asm = Assembly.GetExecutingAssembly();
        var resName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("hls.min.js", StringComparison.OrdinalIgnoreCase));
        if (resName is null) return string.Empty;

        using var s = asm.GetManifestResourceStream(resName);
        if (s is null) return string.Empty;
        using var r = new StreamReader(s);
        _cachedHlsScript = r.ReadToEnd();
        return _cachedHlsScript;
    }

    private void FocusSearchBox()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void FocusSelectedCardOrList()
    {
        if (_vm.SelectedIndex < 0 && _vm.Results.Count > 0)
            _vm.SelectedIndex = 0;

        ResultsList.Focus();
        if (_vm.SelectedIndex >= 0 &&
            ResultsList.ItemContainerGenerator.ContainerFromIndex(_vm.SelectedIndex) is ListBoxItem lbi)
        {
            lbi.Focus();
        }
    }

    private int EstimateGridColumns()
    {
        var usableWidth = Math.Max(176, ResultsList.ActualWidth - 28);
        return Math.Max(1, (int)(usableWidth / 176.0));
    }
}

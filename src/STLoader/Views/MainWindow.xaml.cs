using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using STLoader.Models;
using STLoader.Services;
using STLoader.ViewModels;

namespace STLoader.Views;

public partial class MainWindow : Window
{
    private const int WmMouseHWheel = 0x020E;
    private const int WmXButtonDown = 0x020B;
    private const int WmXButtonUp = 0x020C;
    private const int WmAppCommand = 0x0319;
    private const int AppCmdBrowserBackward = 1;
    private const int AppCmdBrowserForward = 2;

    private readonly MainViewModel _vm;
    private bool _compactWebViewReady;
    private bool _expandedWebViewReady;
    private bool _isClosed;
    private HwndSource? _hwndSource;
    private string? _cachedHlsScript;
    private double _targetStripOffset;
    private bool _isSmoothScrolling;
    private long _lastMouseNavTick;
    private int _lastViewportFirst = -1;
    private int _lastViewportLast = -1;
    private bool _isUpdateToastAnimating;
    private long _lastToastTimestamp;
    private bool _isProgressSmoothingActive;
    private long _lastProgressTimestamp;
    private long _lastScrollTimestamp;
    private double _targetFrameIntervalSeconds = 1.0 / 60.0;

    public MainWindow()
    {
        InitializeComponent();
        ThemeService.HookTitleBarOnSourceInitialized(this);
        _vm = new MainViewModel();
        DataContext = _vm;

        _vm.ProcessingLogs.CollectionChanged += ProcessingLogs_CollectionChanged;
        _vm.NsfwPromptRequested += OnNsfwPromptRequested;
        _vm.PropertyChanged += MainViewModel_PropertyChanged;

        if (_vm.IsUpdateToastVisible)
            StartUpdateToastRendering();

        Loaded += (_, _) =>
        {
            SearchBox.Focus();
            if (PresentationSource.FromVisual(this) is HwndSource src)
            {
                _hwndSource = src;
                src.AddHook(WndProc);
            }

            var sv = FindVisualChild<ScrollViewer>(ResultsList);
            if (sv is not null)
                sv.ScrollChanged += ResultsList_ScrollChanged;

            _vm.IsWindowBlurredOrHidden = WindowState == WindowState.Minimized || !IsVisible;
            RefreshDisplayRefreshRate();
            MainBackgroundHost?.UpdatePlaybackState();
        };
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        LocationChanged += (_, _) => RefreshDisplayRefreshRate();
        Activated += (_, _) => UpdateBackgroundFocusState(blurred: false);
        Deactivated += (_, _) => UpdateBackgroundFocusState(blurred: true);
        StateChanged += (_, _) => UpdateBackgroundFocusState(blurred: WindowState == WindowState.Minimized || !IsActive);
        IsVisibleChanged += (_, _) => UpdateBackgroundFocusState(blurred: !IsVisible || WindowState == WindowState.Minimized);
        Closed += (_, _) =>
        {
            ForceCleanupBeforeExit();
            if (Application.Current is not null && ReferenceEquals(Application.Current.MainWindow, this))
                Application.Current.Shutdown(0);
        };
    }

    private void MainViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isClosed)
            return;

        if (e.PropertyName == nameof(MainViewModel.IsUpdateToastVisible))
        {
            if (_vm.IsUpdateToastVisible)
                StartUpdateToastRendering();
            else
                StopUpdateToastRendering();
        }
        else if (e.PropertyName is
                 nameof(MainViewModel.InstallProgressPercent) or
                 nameof(MainViewModel.UpdateDownloadPercent) or
                 nameof(MainViewModel.IsInstalling) or
                 nameof(MainViewModel.IsUpdatingApp))
        {
            StartProgressSmoothing();
        }
    }

    private void StartUpdateToastRendering()
    {
        if (_isUpdateToastAnimating)
            return;

        _isUpdateToastAnimating = true;
        _lastToastTimestamp = Stopwatch.GetTimestamp();
        if (UpdateToastBarScale is not null)
            UpdateToastBarScale.ScaleX = _vm.UpdateToastRemainingFraction;
        CompositionTarget.Rendering += OnUpdateToastFrame;
    }

    private void StopUpdateToastRendering()
    {
        if (!_isUpdateToastAnimating)
            return;

        _isUpdateToastAnimating = false;
        CompositionTarget.Rendering -= OnUpdateToastFrame;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (!_isClosed)
            Dispatcher.BeginInvoke(RefreshDisplayRefreshRate);
    }

    private void RefreshDisplayRefreshRate()
    {
        var fps = ThemeService.GetDisplayRefreshRateCapped(_hwndSource?.Handle ?? IntPtr.Zero);
        _targetFrameIntervalSeconds = 1.0 / Math.Max(30, fps);
        MainBackgroundHost?.RefreshFrameRate();
    }

    private void OnUpdateToastFrame(object? sender, EventArgs e)
    {
        if (_isClosed || !_vm.IsUpdateToastVisible)
        {
            StopUpdateToastRendering();
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var rawElapsed = Stopwatch.GetElapsedTime(_lastToastTimestamp, now).TotalSeconds;
        if (rawElapsed < _targetFrameIntervalSeconds - 0.001)
            return;

        _lastToastTimestamp = now;
        var elapsed = Math.Clamp(rawElapsed, 0.0, 0.1);
        _vm.TickUpdateToast(elapsed, notifyFraction: false);
        if (UpdateToastBarScale is not null)
            UpdateToastBarScale.ScaleX = _vm.UpdateToastRemainingFraction;
    }

    private void StartProgressSmoothing()
    {
        if (_isProgressSmoothingActive || _isClosed)
            return;

        _isProgressSmoothingActive = true;
        _lastProgressTimestamp = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnProgressSmoothingFrame;
    }

    private void StopProgressSmoothing()
    {
        if (!_isProgressSmoothingActive)
            return;

        _isProgressSmoothingActive = false;
        CompositionTarget.Rendering -= OnProgressSmoothingFrame;
    }

    private void OnProgressSmoothingFrame(object? sender, EventArgs e)
    {
        if (_isClosed)
        {
            StopProgressSmoothing();
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(_lastProgressTimestamp, now).TotalSeconds;
        if (elapsed < _targetFrameIntervalSeconds - 0.001)
            return;

        _lastProgressTimestamp = now;
        if (!_vm.StepSmoothProgress(elapsed))
            StopProgressSmoothing();
    }

    private void UpdateToast_MouseEnter(object sender, MouseEventArgs e) => _vm.IsUpdateToastHovered = true;
    private void UpdateToast_MouseLeave(object sender, MouseEventArgs e) => _vm.IsUpdateToastHovered = false;

    private void UpdateBackgroundFocusState(bool blurred)
    {
        if (_isClosed) return;
        _vm.IsWindowBlurredOrHidden = WindowState == WindowState.Minimized || !IsVisible || blurred;
    }

    /// <summary>
    /// Synchronously stops animations/hooks, disposes embedded WebView2 controls (closing their child browser
    /// processes), and cancels all pending ViewModel background work when closing STLoader.
    /// </summary>
    public void ForceCleanupBeforeExit()
    {
        if (_isClosed)
            return;

        _isClosed = true;
        StopUpdateToastRendering();
        StopProgressSmoothing();
        _vm.IsWindowBlurredOrHidden = true;
        StopSmoothScroll();

        if (_hwndSource is not null)
        {
            try { _hwndSource.RemoveHook(WndProc); } catch { }
            _hwndSource = null;
        }

        _vm.IsTrailerPlaying = false;
        DisposeWebView(TrailerWebView, ref _compactWebViewReady);
        DisposeWebView(ExpandedTrailerWebView, ref _expandedWebViewReady);

        try { SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
        _vm.PropertyChanged -= MainViewModel_PropertyChanged;
        _vm.ProcessingLogs.CollectionChanged -= ProcessingLogs_CollectionChanged;
        _vm.NsfwPromptRequested -= OnNsfwPromptRequested;
        _vm.Dispose();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmMouseHWheel)
        {
            var delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
            if (delta != 0 && (_vm.IsMediaExpanded || MediaCarouselBox.IsMouseOver))
            {
                AddSmoothStripScrollDelta(delta > 0 ? 58.0 : -58.0);
                handled = true;
            }
        }
        else if (msg == WmXButtonDown)
        {
            var xButton = (int)((wParam.ToInt64() >> 16) & 0xFFFF);
            if (xButton is 1 or 2)
            {
                if (HandleMouseNavigationButton(isForward: xButton == 2))
                {
                    handled = true;
                    return new IntPtr(1);
                }
            }
        }
        else if (msg == WmXButtonUp)
        {
            handled = true;
            return new IntPtr(1);
        }
        else if (msg == WmAppCommand)
        {
            var cmd = (int)((lParam.ToInt64() >> 16) & 0x0FFF);
            if (cmd is AppCmdBrowserBackward or AppCmdBrowserForward)
            {
                if (HandleMouseNavigationButton(isForward: cmd == AppCmdBrowserForward))
                {
                    handled = true;
                    return new IntPtr(1);
                }
            }
        }
        return IntPtr.Zero;
    }

    private bool HandleMouseNavigationButton(bool isForward, DependencyObject? source = null)
    {
        if (IsTextInputFocused() || IsElementInsideTextInput(source))
            return false;

        var now = Environment.TickCount64;
        if (now - _lastMouseNavTick < 150)
            return true;

        _lastMouseNavTick = now;

        if (_vm.IsMediaExpanded || MediaCarouselBox.IsMouseOver)
        {
            StopWebViewVideo();
            _vm.StepMedia(isForward ? 1 : -1);
            return true;
        }

        StopWebViewVideo();
        var navigated = isForward ? _vm.NavigateForward() : _vm.NavigateBack();
        if (navigated && !_vm.IsConfirmOpen && _vm.ShowResultsGrid)
            FocusSelectedCardOrList();
        return navigated;
    }

    private static bool IsElementInsideTextInput(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox)
                return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void OnNsfwPromptRequested(int filteredCount, string query)
    {
        Dispatcher.InvokeAsync(() =>
        {
            var dlg = new NsfwPromptDialog(filteredCount, query) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                _vm.EnableNsfwAndResearch();
            }
        });
    }

    private void ProcessingLogs_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (ProcessingLogsScroll.IsVisible)
        {
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() =>
                {
                    try
                    {
                        ProcessingLogsScroll.ScrollToEnd();
                    }
                    catch
                    {
                        // Ignore layout timing glitches during rapid unload/close.
                    }
                }));
        }
    }

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton is not (MouseButton.XButton1 or MouseButton.XButton2))
            return;

        if (HandleMouseNavigationButton(isForward: e.ChangedButton == MouseButton.XButton2, e.OriginalSource as DependencyObject))
            e.Handled = true;
    }

    private void ResultsList_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer sv || _vm.Results.Count == 0 || sv.ViewportHeight <= 0)
            return;

        const double estimatedRowHeight = 290.0;
        var cols = EstimateGridColumns();
        var firstRow = Math.Max(0, (int)Math.Floor(sv.VerticalOffset / estimatedRowHeight));
        var lastRow = Math.Max(firstRow, (int)Math.Ceiling((sv.VerticalOffset + sv.ViewportHeight) / estimatedRowHeight));

        var firstIdx = firstRow * cols;
        var lastIdx = Math.Min(_vm.Results.Count - 1, (lastRow + 1) * cols - 1);

        if (firstIdx == _lastViewportFirst && lastIdx == _lastViewportLast && e.ExtentHeightChange == 0)
            return;

        _lastViewportFirst = firstIdx;
        _lastViewportLast = lastIdx;
        _vm.UpdateViewportVirtualization(firstIdx, lastIdx);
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

        if (_vm.IsMediaExpanded)
        {
            if (e.Key == Key.Left)
            {
                StopWebViewVideo();
                _vm.StepMedia(-1);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Right)
            {
                StopWebViewVideo();
                _vm.StepMedia(1);
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Escape)
        {
            if (_vm.IsMediaExpanded)
            {
                StopWebViewVideo();
                _vm.IsMediaExpanded = false;
                e.Handled = true;
                return;
            }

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

            if (!_vm.IsSearchTab)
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
        else if (e.Key == Key.Enter)
        {
            // Skip debounce delay when user presses Enter so search triggers immediately.
            if (_vm.IsSearching)
            {
                _vm.TriggerImmediateSearch();
                e.Handled = true;
                return;
            }

            if (_vm.Results.Count > 0)
            {
                if (_vm.SelectedIndex < 0)
                    _vm.SelectedIndex = 0;

                StopWebViewVideo();
                _vm.OpenConfirmFor(_vm.SelectedGame);
                e.Handled = true;
            }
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
        var idx = MediaStrip.SelectedIndex;
        if (idx >= 0)
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
            {
                CenterThumbnailInStrip(idx);
            }));
        }
    }

    private void MediaStripScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // Smooth eased horizontal side-scrolling over the thumbnail strip.
        AddSmoothStripScrollDelta(-e.Delta * 0.42);
        e.Handled = true;
    }

    private void CenterThumbnailInStrip(int index)
    {
        const double itemStride = 84.0; // 78px thumbnail + 6px spacing
        var max = MediaStripScroll.ScrollableWidth;
        if (max <= 0) return;

        var viewport = Math.Max(84.0, MediaStripScroll.ViewportWidth);
        var desired = (index * itemStride) - ((viewport - 78.0) / 2.0);
        _targetStripOffset = Math.Clamp(desired, 0, max);
        StartSmoothScroll();
    }

    private void AddSmoothStripScrollDelta(double delta)
    {
        var max = MediaStripScroll.ScrollableWidth;
        if (max <= 0) return;

        if (!_isSmoothScrolling)
            _targetStripOffset = MediaStripScroll.HorizontalOffset;

        _targetStripOffset = Math.Clamp(_targetStripOffset + delta, 0, max);
        StartSmoothScroll();
    }

    private void StartSmoothScroll()
    {
        if (_isSmoothScrolling) return;
        _isSmoothScrolling = true;
        _lastScrollTimestamp = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnSmoothScrollFrame;
    }

    private void StopSmoothScroll()
    {
        if (!_isSmoothScrolling) return;
        _isSmoothScrolling = false;
        CompositionTarget.Rendering -= OnSmoothScrollFrame;
    }

    private void OnSmoothScrollFrame(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(_lastScrollTimestamp, now).TotalSeconds;
        if (elapsed < _targetFrameIntervalSeconds - 0.001)
            return;

        _lastScrollTimestamp = now;
        var max = MediaStripScroll.ScrollableWidth;
        _targetStripOffset = Math.Clamp(_targetStripOffset, 0, max);
        var current = MediaStripScroll.HorizontalOffset;
        var diff = _targetStripOffset - current;

        if (Math.Abs(diff) < 0.6)
        {
            MediaStripScroll.ScrollToHorizontalOffset(_targetStripOffset);
            StopSmoothScroll();
            return;
        }

        var factor = 1.0 - Math.Exp(-14.0 * Math.Clamp(elapsed, 0.001, 0.1));
        MediaStripScroll.ScrollToHorizontalOffset(current + diff * factor);
    }

    private void OpenFeedback_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new FeedbackDialog(_vm.Feedback, _vm.ConfigModel) { Owner = this };
        dlg.ShowDialog();
    }

    private void MediaStage_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && _vm.ConfirmGame?.IsActiveMediaScreenshot == true)
        {
            _vm.IsMediaExpanded = true;
            e.Handled = true;
        }
    }

    private void ExpandMedia_Click(object sender, RoutedEventArgs e)
    {
        StopWebViewVideo();
    }

    private void CloseExpandedMedia_Click(object sender, RoutedEventArgs e)
    {
        StopWebViewVideo();
        _vm.IsMediaExpanded = false;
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

    private void OpenCloudFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = _vm.GetOpenableCloudFolder();
        if (string.IsNullOrWhiteSpace(folder))
        {
            _vm.CloudStatusMessage = "Pick a Cloud Sync Folder in Step 1 first.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch
        {
            _vm.CloudStatusMessage = $"Backup folder path: {folder}";
        }
    }

    private void OpenPrerequisites_Click(object sender, RoutedEventArgs e)
    {
        var items = PrerequisiteService.CheckAll(_vm.SteamPathDisplay);
        var dlg = new PrerequisiteDialog(items, _vm.SteamPathDisplay) { Owner = this };
        dlg.ShowDialog();
    }

    private void OpenCrashLogsFolder_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderInExplorer(_vm.CrashLogDirDisplay, "Crash logs");
    }

    private void CopyRepairLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var text = _vm.RepairStatusMessage + Environment.NewLine + string.Join(Environment.NewLine, _vm.RepairLogs);
            Clipboard.SetText(text.Trim());
            _vm.StatusMessage = "Repair log copied.";
        }
        catch
        {
            // Clipboard unavailable.
        }
    }

    private void AddDefenderExclusion_Click(object sender, RoutedEventArgs e)
    {
        var steamPath = _vm.SteamPathDisplay;
        var choice = MessageBox.Show(
            this,
            $"This asks Windows Security to stop scanning files inside:\n\n{steamPath}\n\n" +
            "Only continue if you checked Protection History and trust every file in that folder. " +
            "Do not exclude folders containing flagged or unknown DLLs.\n\nAdd this exclusion now?",
            "Windows Security Exclusion",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (choice == MessageBoxResult.Yes && _vm.AddDefenderExclusionCommand.CanExecute(null))
            _vm.AddDefenderExclusionCommand.Execute(null);
    }

    private void OpenWorkspaceFolder_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderInExplorer(_vm.WorkspaceRootDisplay, "STLoader workspace");
    }

    private void OpenFolderInExplorer(string dir, string label)
    {
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch
        {
            _vm.StatusMessage = $"{label} directory: {dir}";
        }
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

    private void OpenCreditLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string url && !string.IsNullOrWhiteSpace(url))
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
                _vm.StatusMessage = $"Open in browser: {url}";
            }
        }
    }

    private async void PlayTrailer_Click(object sender, RoutedEventArgs e)
    {
        var active = _vm.ConfirmGame?.ActiveMediaItem;
        var url = active is not null && active.IsVideo
            ? active.MediaUrl
            : _vm.ConfirmGame?.TrailerUrl;

        if (string.IsNullOrWhiteSpace(url)) return;

        var targetView = _vm.IsMediaExpanded ? ExpandedTrailerWebView : TrailerWebView;
        var isExpanded = _vm.IsMediaExpanded;

        try
        {
            _vm.TrailerError = null;
            _vm.IsTrailerPlaying = true;

            if ((isExpanded && !_expandedWebViewReady) || (!isExpanded && !_compactWebViewReady))
            {
                var userData = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "STLoader", "WebView2");
                Directory.CreateDirectory(userData);
                var env = await CoreWebView2Environment.CreateAsync(userDataFolder: userData);
                if (_isClosed) return;
                await targetView.EnsureCoreWebView2Async(env);
                if (_isClosed)
                {
                    var dummyReady = true;
                    DisposeWebView(targetView, ref dummyReady);
                    return;
                }
                targetView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                targetView.CoreWebView2.Settings.AreDevToolsEnabled = false;
                if (isExpanded) _expandedWebViewReady = true;
                else _compactWebViewReady = true;
            }

            if (_isClosed) return;
            targetView.NavigateToString(BuildHlsPlayerHtml(url));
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
        ClearWebView(TrailerWebView, _compactWebViewReady);
        ClearWebView(ExpandedTrailerWebView, _expandedWebViewReady);
    }

    private static void ClearWebView(Microsoft.Web.WebView2.Wpf.WebView2 view, bool ready)
    {
        if (!ready || view.CoreWebView2 is null) return;
        try
        {
            view.NavigateToString("<html><body style='background:#07080B'></body></html>");
        }
        catch
        {
            // Ignore if disposing.
        }
    }

    private static void DisposeWebView(Microsoft.Web.WebView2.Wpf.WebView2? view, ref bool readyFlag)
    {
        if (view is null) return;
        var wasReady = readyFlag;
        readyFlag = false;
        try
        {
            if (wasReady && view.CoreWebView2 is not null)
                view.CoreWebView2.Stop();
        }
        catch
        {
            // Ignore errors while tearing down WebView2.
        }
        try
        {
            view.Dispose();
        }
        catch
        {
            // Best-effort disposal on window close.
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

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed)
                return typed;

            var nested = FindVisualChild<T>(child);
            if (nested is not null)
                return nested;
        }
        return null;
    }
}

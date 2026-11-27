using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using STLoader.ViewModels;

namespace STLoader.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel();
        DataContext = _vm;

        Loaded += (_, _) => SearchBox.Focus();
        Closed += (_, _) =>
        {
            TrailerPlayer.Stop();
            _vm.Dispose();
        };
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
                    TrailerPlayer.Stop();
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

            TrailerPlayer.Stop();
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
                    TrailerPlayer.Stop();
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
        if (sender is ListBoxItem item && item.DataContext is GameItemViewModel vm)
        {
            TrailerPlayer.Stop();
            _vm.OpenConfirmFor(vm);
        }
    }

    private void ChangeSteamPath_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Steam installation folder",
            InitialDirectory = System.IO.Directory.Exists(_vm.SteamPathDisplay)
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

    private void PlayTrailer_Click(object sender, RoutedEventArgs e)
    {
        var url = _vm.ConfirmGame?.TrailerUrl;
        if (string.IsNullOrWhiteSpace(url)) return;

        try
        {
            _vm.TrailerError = null;
            _vm.IsTrailerPlaying = true;
            TrailerPlayer.Source = new Uri(url);
            TrailerPlayer.Play();
        }
        catch (Exception ex)
        {
            _vm.IsTrailerPlaying = false;
            _vm.TrailerError = $"Playback unavailable ({ex.Message}). Use Browser.";
        }
    }

    private void StopTrailer_Click(object sender, RoutedEventArgs e)
    {
        TrailerPlayer.Stop();
        _vm.IsTrailerPlaying = false;
    }

    private void ToggleMuteTrailer_Click(object sender, RoutedEventArgs e)
    {
        _vm.IsTrailerMuted = !_vm.IsTrailerMuted;
    }

    private void OpenTrailerBrowser_Click(object sender, RoutedEventArgs e)
    {
        var url = _vm.ConfirmGame?.TrailerUrl;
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

    private void TrailerPlayer_MediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        _vm.IsTrailerPlaying = false;
        _vm.TrailerError = "Stream codec unsupported inline — click Browser to watch trailer.";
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
        var usableWidth = Math.Max(168, ResultsList.ActualWidth - 28);
        return Math.Max(1, (int)(usableWidth / 168.0));
    }
}

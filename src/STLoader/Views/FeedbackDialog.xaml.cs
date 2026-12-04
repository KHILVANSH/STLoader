using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using STLoader.Models;
using STLoader.Services;

namespace STLoader.Views;

public partial class FeedbackDialog : Window
{
    private readonly FeedbackService _feedback;
    private readonly AppConfig _config;

    public FeedbackDialog(
        FeedbackService feedback,
        AppConfig config,
        string initialKind = "feature",
        string? initialTitle = null,
        string? initialDetails = null)
    {
        InitializeComponent();
        ThemeService.HookTitleBarOnSourceInitialized(this);
        _feedback = feedback;
        _config = config;

        for (var i = 0; i < KindCombo.Items.Count; i++)
        {
            if (KindCombo.Items[i] is ComboBoxItem cbi &&
                string.Equals(cbi.Tag as string, initialKind, StringComparison.OrdinalIgnoreCase))
            {
                KindCombo.SelectedIndex = i;
                break;
            }
        }

        if (!string.IsNullOrWhiteSpace(initialTitle))
            TitleBox.Text = initialTitle;
        if (!string.IsNullOrWhiteSpace(initialDetails))
            DetailsBox.Text = initialDetails;

        RefreshQueueButton();
    }

    private void RefreshQueueButton()
    {
        var pending = _feedback.GetPendingQueueCount();
        RetryQueueBtn.Content = $"Retry Queued ({pending})";
        RetryQueueBtn.Visibility = pending > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void RetryQueue_Click(object sender, RoutedEventArgs e)
    {
        RetryQueueBtn.IsEnabled = false;
        SubmitBtn.IsEnabled = false;
        StatusText.Text = "Retrying queued feedback...";
        try
        {
            var (_, _, summary) = await _feedback.FlushQueueAsync();
            StatusText.Text = summary;
            RefreshQueueButton();
        }
        finally
        {
            RetryQueueBtn.IsEnabled = true;
            SubmitBtn.IsEnabled = true;
        }
    }

    private async void Submit_Click(object sender, RoutedEventArgs e)
    {
        var kind = (KindCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "feedback";
        SubmitBtn.IsEnabled = false;
        StatusText.Text = "Submitting feedback...";

        try
        {
            var res = await _feedback.SubmitAsync(
                kind,
                TitleBox.Text,
                DetailsBox.Text,
                AttachDiagCheck.IsChecked == true);

            StatusText.Text = res.IssueUrl is not null
                ? $"{res.Message} ({res.IssueUrl})"
                : res.Message;

            if (res.Succeeded)
            {
                TitleBox.Clear();
                DetailsBox.Clear();
            }
            RefreshQueueButton();
        }
        finally
        {
            SubmitBtn.IsEnabled = true;
        }
    }

    private void OpenGitHubIssues_Click(object sender, RoutedEventArgs e)
    {
        var kind = (KindCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "feedback";
        var label = kind == "bug" ? "bug" : "enhancement";
        var repo = string.IsNullOrWhiteSpace(_config.UpdateRepo) ? "KHILVANSH/STLoader" : _config.UpdateRepo;
        var title = Uri.EscapeDataString(TitleBox.Text.Trim());
        var body = Uri.EscapeDataString(DetailsBox.Text.Trim() +
            (AttachDiagCheck.IsChecked == true ? "\n\n```\n" + _feedback.BuildSanitizedDiagnostics() + "\n```" : string.Empty));
        var url = $"https://github.com/{repo}/issues/new?labels={label}&title={title}&body={body}";

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            StatusText.Text = "Could not launch browser.";
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}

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

    public FeedbackDialog(FeedbackService feedback, AppConfig config)
    {
        InitializeComponent();
        _feedback = feedback;
        _config = config;

        if (string.IsNullOrWhiteSpace(_config.FeedbackEndpointUrl))
        {
            StatusText.Text = "No FeedbackEndpointUrl set in Settings yet — Submit requires your Cloudflare Worker URL, or click 'Open GitHub Issues' to submit directly.";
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

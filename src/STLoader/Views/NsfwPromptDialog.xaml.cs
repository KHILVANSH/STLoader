using System.Windows;

namespace STLoader.Views;

public partial class NsfwPromptDialog : Window
{
    public NsfwPromptDialog(int filteredCount, string query)
    {
        InitializeComponent();
        STLoader.Services.ThemeService.HookTitleBarOnSourceInitialized(this);
        MessageText.Text = filteredCount > 0
            ? $"Your search for \"{query}\" matched {filteredCount} NSFW / Adult-Only game(s), which are hidden because 'Show NSFW Content' is off by default.\n\nWould you like to enable 'Show NSFW Content' in Settings and view these results?"
            : $"Your search \"{query}\" appears to target NSFW / Adult-Only content, which is currently off by default.\n\nWould you like to enable 'Show NSFW Content' in Settings and re-run the search?";
    }

    private void EnableNsfw_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void KeepHidden_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}

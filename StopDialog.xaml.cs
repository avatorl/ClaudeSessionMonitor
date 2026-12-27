// Asks whether a program really should be stopped. ShowDialog gives true only if "Stop" was chosen.
using System.Windows;

namespace ClaudeSessionMonitor;

public partial class StopDialog : Window
{
    // "question" names what would be stopped. "warning" is an extra sentence in red, or nothing.
    public StopDialog(string question, string? warning)
    {
        InitializeComponent();
        // Wider with larger text, so that the lines don't break into small pieces.
        Width = 26 * Settings.Current.FontSize;
        Question.Text = question;
        if (warning != null) (Extra.Text, Extra.Visibility) = (warning, Visibility.Visible);
        Loaded += (_, _) => Keep.Focus();
    }

    private void StopClicked(object sender, RoutedEventArgs e) => DialogResult = true;
}

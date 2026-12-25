using Avalonia.Controls;

namespace Hp20.App;

/// <summary>A question, with or without a line of text to fill in.</summary>
public sealed partial class Dialog : Window
{
    public Dialog()
    {
        InitializeComponent();
        Accept.Click += (_, _) => Close(true);
        Cancel.Click += (_, _) => Close(false);
        Opened += (_, _) => (Answer.IsVisible ? (Control)Answer : Cancel).Focus();
    }

    public static Task<bool> ConfirmAsync(Window owner, string question)
    {
        var dialog = new Dialog();
        dialog.Question.Text = question;
        return dialog.ShowDialog<bool>(owner);
    }

    /// <summary>Returns the trimmed text, or null if it was cancelled or left empty.</summary>
    public static async Task<string?> AskAsync(Window owner, string question, string initial)
    {
        var dialog = new Dialog();
        dialog.Question.Text = question;
        dialog.Answer.Text = initial;
        dialog.Answer.IsVisible = true;
        var text = await dialog.ShowDialog<bool>(owner) ? dialog.Answer.Text?.Trim() : null;
        return string.IsNullOrEmpty(text) ? null : text;
    }
}

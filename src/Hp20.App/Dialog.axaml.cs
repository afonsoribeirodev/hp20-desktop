using Avalonia.Controls;

namespace Hp20.App;

/// <summary>Asks before doing something that matters.</summary>
public sealed partial class Dialog : Window
{
    public Dialog()
    {
        InitializeComponent();
        Accept.Click += (_, _) => Close(true);
        Cancel.Click += (_, _) => Close(false);
        Opened += (_, _) => Cancel.Focus();
    }

    public static Task<bool> ConfirmAsync(Window owner, string question)
    {
        var dialog = new Dialog();
        dialog.Question.Text = question;
        return dialog.ShowDialog<bool>(owner);
    }
}

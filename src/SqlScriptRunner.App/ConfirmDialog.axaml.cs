using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SqlScriptRunner.App;

/// <summary>
/// A question for the confirm dialog. <paramref name="Act"/> names the action; <paramref name="Keep"/> says what stays.
/// <paramref name="Danger"/> marks an action that destroys data or stops Scripts part-way.
/// </summary>
public sealed record Confirmation(string Question, string Act, string Keep, bool Danger = false)
{
    /// <summary>A question that deletes something, with the buttons Delete and Keep.</summary>
    public static Confirmation Delete(string question) => new(question, "Delete", "Keep", Danger: true);
}

/// <summary>Asks a question with a button that acts and a safe default button. Closes with true to act; closing the window keeps.</summary>
public sealed partial class ConfirmDialog : Window
{
    // For the XAML previewer.
    public ConfirmDialog() => InitializeComponent();

    public ConfirmDialog(Confirmation confirmation) : this()
    {
        Question.Text = confirmation.Question;
        ActButton.Content = confirmation.Act;
        KeepButton.Content = confirmation.Keep;
        ActButton.Classes.Set("danger", confirmation.Danger);
    }

    private void Act(object? sender, RoutedEventArgs e) => Close(true);

    private void Keep(object? sender, RoutedEventArgs e) => Close(false);
}

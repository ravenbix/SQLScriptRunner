using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SqlScriptRunner.App;

/// <summary>Asks the user to confirm a deletion. Closes with true to delete; Cancel is the default, and closing the window cancels.</summary>
public sealed partial class ConfirmDialog : Window
{
    public ConfirmDialog() => InitializeComponent();

    public ConfirmDialog(string question) : this() => Question.Text = question;

    private void Delete(object? sender, RoutedEventArgs e) => Close(true);

    private void Cancel(object? sender, RoutedEventArgs e) => Close(false);
}

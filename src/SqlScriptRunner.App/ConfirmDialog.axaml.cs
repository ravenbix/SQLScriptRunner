using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SqlScriptRunner.App;

/// <summary>Asks a question with Yes and No. Closes with true for Yes; closing the window is No.</summary>
public sealed partial class ConfirmDialog : Window
{
    // For the XAML previewer.
    public ConfirmDialog() => InitializeComponent();

    public ConfirmDialog(string question) : this() => Question.Text = question;

    private void Yes(object? sender, RoutedEventArgs e) => Close(true);

    private void No(object? sender, RoutedEventArgs e) => Close(false);
}

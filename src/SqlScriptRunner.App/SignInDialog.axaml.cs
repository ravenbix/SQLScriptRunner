using Avalonia.Controls;
using Avalonia.Interactivity;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>Asks for a Connection's password before a Pass. Closes with the password, or null when cancelled.</summary>
public sealed partial class SignInDialog : Window
{
    // For the XAML previewer.
    public SignInDialog() => InitializeComponent();

    public SignInDialog(Connection connection) : this()
    {
        ConnectionName.Text = connection.Name;
        Server.Text = $"({connection.Server})";
        Login.Text = connection.Login;
        Opened += (_, _) => Password.Focus();
    }

    private void OnSignIn(object? sender, RoutedEventArgs e) => Close(Password.Text ?? "");

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}

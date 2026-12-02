using Avalonia.Controls;
using Avalonia.Interactivity;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>The password the user entered in the Sign in dialog, and whether to remember it.</summary>
public sealed record SignInAnswer(string Password, bool Remember)
{
    // Keep the password out of logs and debugger output.
    public override string ToString() => $"SignInAnswer {{ Remember = {Remember} }}";
}

/// <summary>Asks for a Connection's password before a Pass. Closes with a <see cref="SignInAnswer"/>, or null when cancelled.</summary>
public sealed partial class SignInDialog : Window
{
    // For the XAML previewer.
    public SignInDialog() => InitializeComponent();

    /// <param name="canRemember">False when this computer has no secret store: Remember password is unavailable.</param>
    public SignInDialog(Connection connection, bool canRemember) : this()
    {
        ConnectionName.Text = connection.Name;
        Server.Text = $"({connection.Server})";
        Login.Text = connection.Login;
        Remember.IsEnabled = canRemember;
        ToolTip.SetTip(Remember, canRemember
            ? "Off by default. Ticking it takes effect at once: the next Pass does not ask."
            : "Unavailable: this computer has no secret store, so you are asked for the password each time a Pass starts.");
        Note.Text = canRemember
            ? "A remembered password is encrypted. The operating system holds the key."
            : "The password is not saved. You are asked for it each time a Pass starts.";
        Opened += (_, _) => Password.Focus();
    }

    private void OnSignIn(object? sender, RoutedEventArgs e) => Close(new SignInAnswer(Password.Text ?? "", Remember.IsChecked == true));

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}

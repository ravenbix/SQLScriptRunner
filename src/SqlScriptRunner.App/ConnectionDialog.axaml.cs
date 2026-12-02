using Avalonia.Controls;
using Avalonia.Interactivity;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>Adds a Connection. Closes with the added Connection, or null when cancelled.</summary>
public sealed partial class ConnectionDialog : Window
{
    private readonly ScriptRunner runner = null!;

    // For the XAML previewer.
    public ConnectionDialog() => InitializeComponent();

    public ConnectionDialog(ScriptRunner runner) : this()
    {
        this.runner = runner;
        // Windows sign-in is offered only on Windows.
        SignInMethod.IsEnabled = OperatingSystem.IsWindows();
        ToolTip.SetTip(SignInMethod, OperatingSystem.IsWindows()
            ? "SQL login asks for a password. Windows sign-in uses the user who is signed in to Windows."
            : $"Unavailable: {Connection.WindowsOnly}.");
        Remember.IsEnabled = runner.CanRememberPasswords;
        ToolTip.SetTip(Remember, runner.CanRememberPasswords
            ? "Off by default. A remembered password is encrypted, and the operating system holds the key. Otherwise you are asked each time a Pass starts."
            : "Unavailable: this computer has no secret store, so you are asked for the password each time a Pass starts.");
        Opened += (_, _) => ConnectionName.Focus();
    }

    private static string Text(TextBox box) => box.Text?.Trim() ?? "";

    private SignIn SignIn => SignInMethod.SelectedIndex == 1 ? SignIn.Windows : SignIn.SqlLogin;

    private string LoginText => SignIn == SignIn.Windows ? "" : Text(Login);

    private void OnSignInChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (LoginField is null) return; // while the XAML loads
        LoginField.IsVisible = PasswordField.IsVisible = SignIn == SignIn.SqlLogin;
    }

    private async void OnTest(object? sender, RoutedEventArgs e)
    {
        TestResult.Text = "Connecting…";
        TestResult.Foreground = (Avalonia.Media.IBrush?)this.FindResource("Muted");
        var target = new Target(Text(Server), Text(DefaultDatabase), LoginText, Password.Text ?? "", TrustServerCertificate.IsChecked == true, SignIn);
        var reason = await runner.TestConnectionAsync(target);
        TestResult.Text = reason is null ? "Connected." : $"The connection failed. {reason}";
        TestResult.Foreground = (Avalonia.Media.IBrush?)this.FindResource(reason is null ? "SucceededInk" : "FailedInk");
    }

    private void OnAdd(object? sender, RoutedEventArgs e)
    {
        var remember = SignIn == SignIn.SqlLogin && Remember.IsChecked == true;
        var problem = Text(ConnectionName) == "" || Text(Server) == "" || (SignIn == SignIn.SqlLogin && LoginText == "")
            ? "Enter a name, a server and a login."
            : remember && string.IsNullOrEmpty(Password.Text) ? "Enter the password to remember it." : null;
        if (problem is not null)
        {
            ProblemText.Text = problem;
            Problem.IsVisible = true;
            return;
        }
        var connection = runner.AddConnection(Text(ConnectionName), Text(Server), LoginText, Text(DefaultDatabase), TrustServerCertificate.IsChecked == true,
            SignIn);
        Close(remember ? runner.UpdateConnection(connection with { PasswordRemembered = true }, Password.Text) : connection);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}

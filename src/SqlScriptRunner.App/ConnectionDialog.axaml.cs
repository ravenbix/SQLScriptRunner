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
        ToolTip.SetTip(SignInMethod, OperatingSystem.IsWindows() ? ConnectionForm.SignInTip : ConnectionForm.SignInUnavailable);
        Remember.IsEnabled = runner.CanRememberPasswords;
        ToolTip.SetTip(Remember, ConnectionForm.RememberTipFor(runner.CanRememberPasswords));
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

    // The brushes are in theme dictionaries, which FindResource without a theme variant does not search.
    private Avalonia.Media.IBrush? Brush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var brush) ? brush as Avalonia.Media.IBrush : null;

    private async void OnTest(object? sender, RoutedEventArgs e)
    {
        TestResult.Text = "Connecting…";
        TestResult.Foreground = Brush("Muted");
        (TestDot.Tag, TestDot.IsVisible) = ("Running", true);
        var target = new Target(Text(Server), Text(DefaultDatabase), LoginText, Password.Text ?? "", TrustServerCertificate.IsChecked == true, SignIn);
        var reason = await runner.TestConnectionAsync(target);
        TestResult.Text = reason is null ? "Connected." : $"The connection failed. {reason}";
        TestResult.Foreground = Brush(reason is null ? "SucceededInk" : "FailedInk");
        TestDot.Tag = reason is null ? "Succeeded" : "Failed";
    }

    private void OnAdd(object? sender, RoutedEventArgs e)
    {
        var remember = SignIn == SignIn.SqlLogin && Remember.IsChecked == true;
        var problem = ConnectionForm.Problem(Text(ConnectionName), Text(Server), SignIn, LoginText, remember, Password.Text);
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

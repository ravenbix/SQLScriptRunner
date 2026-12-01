using Avalonia.Controls;
using Avalonia.Interactivity;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>Adds a Connection with a SQL login. Closes with the added Connection, or null when cancelled.</summary>
public sealed partial class ConnectionDialog : Window
{
    private readonly ScriptRunner runner = null!;

    // For the XAML previewer.
    public ConnectionDialog() => InitializeComponent();

    public ConnectionDialog(ScriptRunner runner) : this()
    {
        this.runner = runner;
        Opened += (_, _) => ConnectionName.Focus();
    }

    private static string Text(TextBox box) => box.Text?.Trim() ?? "";

    private async void OnTest(object? sender, RoutedEventArgs e)
    {
        TestResult.Text = "Connecting…";
        TestResult.Foreground = (Avalonia.Media.IBrush?)this.FindResource("Muted");
        var target = new Target(Text(Server), Text(DefaultDatabase), Text(Login), Password.Text ?? "", TrustServerCertificate.IsChecked == true);
        var reason = await runner.TestConnectionAsync(target);
        TestResult.Text = reason is null ? "Connected." : $"The connection failed. {reason}";
        TestResult.Foreground = (Avalonia.Media.IBrush?)this.FindResource(reason is null ? "SucceededInk" : "FailedInk");
    }

    private void OnAdd(object? sender, RoutedEventArgs e)
    {
        if (Text(ConnectionName) == "" || Text(Server) == "" || Text(Login) == "")
        {
            ProblemText.Text = "Enter a name, a server and a login.";
            Problem.IsVisible = true;
            return;
        }
        Close(runner.AddConnection(Text(ConnectionName), Text(Server), Text(Login), Text(DefaultDatabase), TrustServerCertificate.IsChecked == true));
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}

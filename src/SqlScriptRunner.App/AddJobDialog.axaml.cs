using Avalonia.Controls;
using Avalonia.Interactivity;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>Adds a Job. Closes with the added Job, or null when cancelled.</summary>
public sealed partial class AddJobDialog : Window
{
    private readonly ScriptRunner runner = null!;

    // For the XAML previewer.
    public AddJobDialog() => InitializeComponent();

    public AddJobDialog(ScriptRunner runner) : this()
    {
        this.runner = runner;
        ConnectionBox.SelectionChanged += (_, _) =>
        {
            if (ConnectionBox.SelectedItem is Connection c) Database.Text = c.DefaultDatabase;
        };
        ConnectionBox.ItemsSource = runner.Connections();
        ConnectionBox.SelectedIndex = 0;
        Opened += (_, _) => JobName.Focus();
    }

    private async void OnNewConnection(object? sender, RoutedEventArgs e)
    {
        if (await new ConnectionDialog(runner).ShowDialog<Connection?>(this) is not { } added) return;
        var connections = runner.Connections();
        ConnectionBox.ItemsSource = connections;
        ConnectionBox.SelectedItem = connections.Single(c => c.Id == added.Id);
    }

    private void OnAdd(object? sender, RoutedEventArgs e)
    {
        var (name, database, folder) = (JobName.Text?.Trim() ?? "", Database.Text?.Trim() ?? "", Folder.Text ?? "");
        if (name == "" || ConnectionBox.SelectedItem is not Connection connection || database == "" || folder.Trim() == "")
        {
            ProblemText.Text = "Enter a name, choose a Connection, and enter a database and a folder.";
            Problem.IsVisible = true;
            return;
        }
        Close(runner.AddJob(name, connection.Id, database, folder));
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}

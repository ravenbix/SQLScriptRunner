using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SQLScriptRunner.Engine;
using SQLScriptRunner.Views;
using Xunit;

namespace SQLScriptRunner.UITests;

public sealed class ExportFileTests : IDisposable
{
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private string ExportPath => _folder.PathOf("export.json");

    /// <summary>The Settings view of a Workspace with two Connections and two Jobs. The file picker gives <paramref name="picked"/>.</summary>
    private MainWindow StartInSettings(string? picked)
    {
        var path = _folder.PathOf("releases.ssrw");
        using (var workspace = Workspace.Create(path))
        {
            var uat = workspace.SaveConnection(new(0, "Sales UAT", "sql-uat-02.corp.example", "SalesDb_UAT", AuthMode.Sql, "deploy_uat", false, null, false));
            workspace.SaveConnection(new(0, "Sales Test", "sql-test-01.corp.example", "SalesDb_Test", AuthMode.Windows, null, false, null, false));
            workspace.SaveJob(new(0, "Deploy", "scripts", uat));
            workspace.SaveJob(new(0, "Hotfix", "hotfix", uat));
        }

        var window = _folder.Start(path);
        window.PickExportFile = () => Task.FromResult(picked);
        window.FindControl<RadioButton>("SettingsTab")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static void Click(Window window, Control control)
    {
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static T InDialog<T>(Window window, string content) where T : ContentControl =>
        window.FindControl<Control>("Dialog")!.GetVisualDescendants().OfType<T>().Single(c => Equals(c.Content, content));

    private static bool DialogIsOpen(Window window) => window.FindControl<Control>("DialogBackdrop")!.IsEffectivelyVisible;

    private JsonElement ExportedFile() => JsonDocument.Parse(File.ReadAllText(ExportPath)).RootElement;

    private static string[] NamesIn(JsonElement root, string array) =>
        [.. root.GetProperty(array).EnumerateArray().Select(item => item.GetProperty("name").GetString()!)];

    [AvaloniaFact]
    public void Export_to_a_file_writes_the_selected_Job_and_its_Connection()
    {
        var window = StartInSettings(picked: ExportPath);

        Click(window, window.FindControl<Button>("ExportCommand")!);
        Click(window, InDialog<CheckBox>(window, "Hotfix"));
        Click(window, InDialog<CheckBox>(window, "Sales UAT"));
        Click(window, InDialog<CheckBox>(window, "Sales Test"));
        Click(window, InDialog<Button>(window, "Export"));

        Assert.False(DialogIsOpen(window));
        var root = ExportedFile();
        Assert.Equal("sqlscriptrunner-export", root.GetProperty("format").GetString());
        Assert.Equal(["Deploy"], NamesIn(root, "jobs"));
        Assert.Equal(["Sales UAT"], NamesIn(root, "connections")); // not selected, but the Job uses it
        Assert.Equal(
            root.GetProperty("connections")[0].GetProperty("key").GetString(),
            root.GetProperty("jobs")[0].GetProperty("connectionKey").GetString());
        Assert.Equal("scripts", root.GetProperty("jobs")[0].GetProperty("scriptFolder").GetString());
    }

    [AvaloniaFact]
    public void With_no_file_selected_nothing_is_written_and_Cancel_closes_the_dialog()
    {
        var window = StartInSettings(picked: null);

        Click(window, window.FindControl<Button>("ExportCommand")!);
        Click(window, InDialog<Button>(window, "Export"));

        Assert.True(DialogIsOpen(window));
        Assert.True(InDialog<CheckBox>(window, "Deploy").IsChecked); // the selection stays
        Click(window, InDialog<Button>(window, "Cancel"));
        Assert.False(DialogIsOpen(window));
        Assert.False(File.Exists(ExportPath));
    }

    [AvaloniaFact]
    public void Export_is_not_available_with_nothing_selected()
    {
        var window = StartInSettings(picked: ExportPath);

        Click(window, window.FindControl<Button>("ExportCommand")!);
        foreach (var name in (string[])["Deploy", "Hotfix", "Sales UAT", "Sales Test"])
            Click(window, InDialog<CheckBox>(window, name));

        Assert.False(InDialog<Button>(window, "Export").IsEffectivelyEnabled);
        Click(window, InDialog<CheckBox>(window, "Sales Test"));
        Assert.True(InDialog<Button>(window, "Export").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public void A_file_that_cannot_be_written_gives_a_message()
    {
        var window = StartInSettings(picked: _folder.PathOf(Path.Combine("no-such-folder", "export.json")));

        Click(window, window.FindControl<Button>("ExportCommand")!);
        Click(window, InDialog<Button>(window, "Export"));

        Assert.True(DialogIsOpen(window));
        Assert.Contains(
            window.FindControl<Control>("Dialog")!.GetVisualDescendants().OfType<TextBlock>(),
            t => t.Text == "The Export file was not written");
    }
}

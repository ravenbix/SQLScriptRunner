using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SQLScriptRunner.Engine;
using SQLScriptRunner.ViewModels;
using SQLScriptRunner.Views;
using Xunit;

namespace SQLScriptRunner.UITests;

public sealed class SettingsViewTests : IDisposable
{
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private string NewWorkspaceFile(string name = "releases.ssrw")
    {
        Workspace.Create(_folder.PathOf(name)).Dispose();
        return _folder.PathOf(name);
    }

    /// <summary>App start with the Settings view open.</summary>
    private MainWindow StartInSettings(string? argument = null, string? picked = null)
    {
        var window = _folder.Start(argument, picked);
        window.FindControl<RadioButton>("SettingsTab")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static void Click(Window window, string name)
    {
        var control = window.FindControl<Control>(name)!;
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Type(Window window, string name, string text)
    {
        var box = window.FindControl<TextBox>(name)!;
        box.Focus();
        box.Clear();
        if (text.Length > 0)
            window.KeyTextInput(text);
        Dispatcher.UIThread.RunJobs();
    }

    private static string? TextOf(Window window, string name) => window.FindControl<TextBox>(name)!.Text;

    private static bool IsEnabled(Window window, string name) => window.FindControl<Control>(name)!.IsEffectivelyEnabled;

    private static string[] Texts(Window window) =>
        [.. window.FindControl<Control>("SettingsView")!.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "")];

    [AvaloniaFact]
    public void The_form_shows_the_Workspace_file_the_settings_and_the_help_texts()
    {
        var path = NewWorkspaceFile();

        var window = StartInSettings(path);

        var texts = Texts(window);
        Assert.Contains("These settings are stored in the Workspace and apply to all its Jobs.", texts);
        Assert.Contains(path, texts);
        Assert.Contains("A Connection or a Job can set its own value", texts);
        Assert.Contains("1 to 1,000. Older Runs are removed at the start of a new Run", texts);
        Assert.Contains("Stored on this computer", texts);
        Assert.Equal("2", TextOf(window, "DefaultParallelism"));
        Assert.Equal("20", TextOf(window, "HistoryRunCount"));
        Assert.Equal("System", window.FindControl<ComboBox>("ThemeSelector")!.SelectedItem);
        Assert.Equal(["System", "Light", "Dark"], window.FindControl<ComboBox>("ThemeSelector")!.Items.Cast<string>());
    }

    [AvaloniaTheory]
    [InlineData(StorageKind.Local, "On local storage")]
    [InlineData(StorageKind.Network, "On network storage")]
    [InlineData(StorageKind.Synced, "On synced storage")]
    [InlineData(StorageKind.Unknown, "Storage type not known")]
    public void The_form_shows_the_result_of_the_storage_probe(StorageKind kind, string expected)
    {
        var window = _folder.Start(NewWorkspaceFile(), probe: _ => new(kind, "The reason of the probe."));
        window.FindControl<RadioButton>("SettingsTab")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(expected, window.FindControl<TextBlock>("StorageProbeResult")!.Text);
    }

    [AvaloniaFact]
    public void A_changed_setting_is_stored_at_Save_and_shows_after_a_reopen()
    {
        var path = NewWorkspaceFile();
        var window = StartInSettings(path);
        Assert.False(IsEnabled(window, "SaveSettings"));
        Assert.False(IsEnabled(window, "DiscardSettings"));

        Type(window, "DefaultParallelism", "8");
        Type(window, "HistoryRunCount", "1000");

        // No immediate save.
        Assert.Equal(2, ((MainViewModel)window.DataContext!).Workspace!.DefaultParallelism);
        Click(window, "SaveSettings");
        Assert.False(IsEnabled(window, "SaveSettings"));
        Assert.False(IsEnabled(window, "DiscardSettings"));
        window.Close();

        var reopened = StartInSettings(path);
        Assert.Equal("8", TextOf(reopened, "DefaultParallelism"));
        Assert.Equal("1000", TextOf(reopened, "HistoryRunCount"));
    }

    [AvaloniaFact]
    public void A_change_without_Save_is_not_stored()
    {
        var path = NewWorkspaceFile();
        var window = StartInSettings(path);

        Type(window, "DefaultParallelism", "8");
        window.Close();

        Assert.Equal("2", TextOf(StartInSettings(path), "DefaultParallelism"));
    }

    [AvaloniaFact]
    public void Discard_puts_the_stored_values_back()
    {
        var window = StartInSettings(NewWorkspaceFile());
        Type(window, "DefaultParallelism", "8");
        Type(window, "HistoryRunCount", "5");

        Click(window, "DiscardSettings");

        Assert.Equal("2", TextOf(window, "DefaultParallelism"));
        Assert.Equal("20", TextOf(window, "HistoryRunCount"));
        Assert.False(IsEnabled(window, "SaveSettings"));
    }

    [AvaloniaTheory]
    [InlineData("DefaultParallelism", "0")]
    [InlineData("DefaultParallelism", "two")]
    [InlineData("DefaultParallelism", "")]
    [InlineData("HistoryRunCount", "0")]
    [InlineData("HistoryRunCount", "1001")]
    [InlineData("HistoryRunCount", "1.5")]
    public void A_value_that_is_not_permitted_cannot_be_saved_and_the_form_tells_why(string field, string value)
    {
        var window = StartInSettings(NewWorkspaceFile());
        var error = window.FindControl<TextBlock>("SettingsError")!;
        Assert.False(error.IsEffectivelyVisible);

        Type(window, field, "7");
        Assert.True(IsEnabled(window, "SaveSettings"));
        Type(window, field, value);

        Assert.False(IsEnabled(window, "SaveSettings"));
        Assert.True(IsEnabled(window, "DiscardSettings"));
        Assert.True(error.IsEffectivelyVisible);
        Assert.Contains("whole number", error.Text);
    }

    [AvaloniaFact]
    public void A_Theme_selection_changes_the_theme_immediately_and_stays_after_a_restart()
    {
        var path = NewWorkspaceFile();
        var window = StartInSettings(path);

        window.FindControl<ComboBox>("ThemeSelector")!.SelectedItem = "Dark";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
        using (var state = JsonDocument.Parse(File.ReadAllText(_folder.AppStatePath)))
            Assert.Equal("Dark", state.RootElement.GetProperty("Theme").GetString());
        window.Close();

        var restarted = _folder.Start();
        Assert.Equal(ThemeVariant.Dark, restarted.ActualThemeVariant);
        Assert.Equal("Dark", restarted.FindControl<ComboBox>("ThemeSelector")!.SelectedItem);

        restarted.FindControl<ComboBox>("ThemeSelector")!.SelectedItem = "Light";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ThemeVariant.Light, restarted.ActualThemeVariant);
    }

    [AvaloniaFact]
    public void A_Theme_that_the_app_does_not_know_gives_System()
    {
        File.WriteAllText(_folder.AppStatePath, """{ "Theme": "Purple" }""");

        var window = StartInSettings(NewWorkspaceFile());

        Assert.Equal("System", window.FindControl<ComboBox>("ThemeSelector")!.SelectedItem);
    }

    [AvaloniaFact]
    public void Open_a_different_Workspace_closes_the_current_Workspace_and_opens_the_other_one()
    {
        var first = NewWorkspaceFile("first.ssrw");
        var second = NewWorkspaceFile("second.ssrw");
        using (var workspace = Workspace.Open(second))
            workspace.SaveSettings(defaultParallelism: 6, historyRunCount: 20);
        var window = StartInSettings(first, picked: second);
        Type(window, "DefaultParallelism", "9"); // not saved: the switch drops it

        Click(window, "OpenDifferentWorkspaceCommand");

        Assert.Equal("second.ssrw", window.FindControl<TextBlock>("WorkspaceFileName")!.Text);
        Assert.Contains(second, Texts(window));
        Assert.Equal("6", TextOf(window, "DefaultParallelism"));
        Assert.False(IsEnabled(window, "SaveSettings"));
        // A clean close: the lock of the first Workspace is free, and SQLite left no -wal file.
        Assert.False(File.Exists(first + ".lock"));
        Assert.False(File.Exists(first + "-wal"));
        using var free = Workspace.Open(first);
        Assert.Equal(2, free.DefaultParallelism);
    }

    [AvaloniaFact]
    public void New_Workspace_closes_the_current_Workspace_and_opens_a_new_one()
    {
        var first = NewWorkspaceFile("first.ssrw");
        var created = _folder.PathOf("created.ssrw");
        var window = StartInSettings(first, picked: created);

        Click(window, "NewWorkspaceFromSettingsCommand");

        Assert.True(File.Exists(created));
        Assert.Equal("created.ssrw", window.FindControl<TextBlock>("WorkspaceFileName")!.Text);
        Assert.Contains(created, Texts(window));
        Assert.False(File.Exists(first + ".lock"));
        Workspace.Open(first).Dispose();
    }

    [AvaloniaFact]
    public void Open_a_different_Workspace_with_the_open_Workspace_changes_nothing()
    {
        var path = NewWorkspaceFile();
        var window = StartInSettings(path, picked: path);

        Click(window, "OpenDifferentWorkspaceCommand");

        Assert.False(window.FindControl<Control>("DialogBackdrop")!.IsEffectivelyVisible);
        Assert.Equal("releases.ssrw", window.FindControl<TextBlock>("WorkspaceFileName")!.Text);
    }

    [AvaloniaFact]
    public void The_whole_form_is_in_view_at_the_minimum_window_size()
    {
        var window = StartInSettings(NewWorkspaceFile());
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Dispatcher.UIThread.RunJobs();

        var last = window.FindControl<Control>("NewWorkspaceFromSettingsCommand")!;
        var bottom = last.TranslatePoint(new Point(0, last.Bounds.Height), window)!.Value.Y;
        Assert.True(bottom <= window.ClientSize.Height, $"The last command ends at {bottom}, the window at {window.ClientSize.Height}");
    }
}

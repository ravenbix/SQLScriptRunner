using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SQLScriptRunner.Engine;
using SQLScriptRunner.ViewModels;
using SQLScriptRunner.Views;
using Xunit;

namespace SQLScriptRunner.UITests;

public sealed class JobsViewTests : IDisposable
{
    private static readonly Connection SalesUat = new(
        0, "Sales UAT", "sql-uat-02.corp.example", "SalesDb_UAT", AuthMode.Sql, "deploy_uat", false, null, false);

    private static readonly Connection Production = new(
        0, "Production", "sql-prod-01.corp.example", "SalesDb", AuthMode.Entra, null, true, 8, true);

    private readonly TestFolder _folder = new();

    private string WorkspacePath => _folder.PathOf("releases.ssrw");

    private string Scripts => _folder.PathOf("scripts");

    public void Dispose() => _folder.Dispose();

    /// <summary>App start in the Jobs view. The first call makes the Workspace, and <paramref name="seed"/> fills it.</summary>
    private MainWindow Open(Action<Workspace>? seed = null)
    {
        if (!File.Exists(WorkspacePath))
        {
            using var workspace = Workspace.Create(WorkspacePath);
            seed?.Invoke(workspace);
        }

        var window = _folder.Start(WorkspacePath);
        window.PickFolder = () => Task.FromResult<string?>(Scripts);
        return window;
    }

    /// <summary>Sales UAT with the Job "Release", and Production with the Job "Hotfix".</summary>
    private void TwoJobs(Workspace workspace)
    {
        workspace.SaveJob(new(0, "Release", Scripts, workspace.SaveConnection(SalesUat)));
        workspace.SaveJob(new(0, "Hotfix", _folder.PathOf("hotfix"), workspace.SaveConnection(Production)));
    }

    // The editor is in its own view, so FindControl of the window does not see its names.
    private static T Find<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Click(Window window, Control control)
    {
        Assert.True(control.IsEffectivelyVisible && control.IsEffectivelyEnabled, $"{control.Name} is not available");
        control.BringIntoView(); // the editor can be higher than the window
        Dispatcher.UIThread.RunJobs();
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Click(Window window, string name) => Click(window, Find<Control>(window, name));

    private static void ClickDialogButton(Window window, string text) => Click(
        window, window.FindControl<Control>("Dialog")!.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, text)));

    /// <summary>Replaces the text of a field with keyboard input.</summary>
    private static void Type(Window window, string name, string text)
    {
        var field = Find<TextBox>(window, name);
        Assert.True(field.Focus());
        field.SelectAll();
        if (text.Length == 0)
            window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        else
            window.KeyTextInput(text);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Select(Window window, string name, int index)
    {
        Find<ComboBox>(window, name).SelectedIndex = index;
        Dispatcher.UIThread.RunJobs();
    }

    private static string[] VisibleTexts(Control control) =>
        [.. control.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "")];

    /// <summary>One entry for each row of the left list: the name and the state line.</summary>
    private static string[] Rows(Window window) =>
    [
        .. window.FindControl<ListBox>("JobList")!.GetVisualDescendants().OfType<ListBoxItem>()
            .Select(row => string.Join("|", VisibleTexts(row))),
    ];

    // A view that never showed has no controls.
    private static bool IsVisible(Window window, string name) =>
        window.GetVisualDescendants().OfType<Control>().SingleOrDefault(c => c.Name == name)?.IsEffectivelyVisible ?? false;

    private static MainViewModel MainOf(Window window) => (MainViewModel)window.DataContext!;

    [AvaloniaFact]
    public void The_user_builds_a_Job_and_it_is_there_after_a_reopen()
    {
        var window = Open(workspace => workspace.SaveConnection(SalesUat));
        Assert.Empty(Rows(window));
        Assert.False(IsVisible(window, "JobForm"));
        Assert.Contains("No Job is selected. Use New Job to make one.", VisibleTexts(window));

        Click(window, "NewJobCommand");
        Type(window, "JobName", "Release 2026.12");
        Click(window, "BrowseCommand");
        Select(window, "JobConnection", 0);
        Click(window, "SaveJobCommand");

        Assert.Equal(["Release 2026.12|No Runs"], Rows(window));
        window.Close();

        var reopened = Open();
        Assert.Equal(["Release 2026.12|No Runs"], Rows(reopened));
        Assert.Equal("Release 2026.12", reopened.FindControl<TextBlock>("JobTitle")!.Text);
        Click(reopened, "EditJobCommand");
        Assert.Equal("Release 2026.12", Find<TextBox>(reopened, "JobName").Text);
        Assert.Equal(Scripts, Find<TextBox>(reopened, "JobScriptFolder").Text);
        Assert.Equal("Sales UAT", Assert.IsType<Connection>(Find<ComboBox>(reopened, "JobConnection").SelectedItem).Name);
        // The defaults of a new Job.
        Assert.Equal("", Find<TextBox>(reopened, "JobParallelism").Text ?? "");
        Assert.True(Find<RadioButton>(reopened, "AllInParallel").IsChecked);
        Assert.True(Find<RadioButton>(reopened, "StopOnFirstFailure").IsChecked);
        Assert.Equal("2", Find<TextBox>(reopened, "JobDeadlockRetryCount").Text);
        Assert.Equal("", Find<TextBox>(reopened, "JobTimeLimit").Text ?? "");
        Assert.Equal("50", Find<TextBox>(reopened, "JobFileSizeLimit").Text);
        Assert.Equal("windows-1252", Find<ComboBox>(reopened, "JobFallbackEncoding").SelectedItem);
    }

    [AvaloniaFact]
    public void The_left_list_shows_the_name_and_the_state_line_with_New_Job_at_the_foot()
    {
        var window = Open(TwoJobs);

        Assert.Equal(["Hotfix|No Runs", "Release|No Runs"], Rows(window));
        var list = window.FindControl<ListBox>("JobList")!;
        var foot = Find<Button>(window, "NewJobCommand");
        Assert.Equal("New Job", foot.Content);
        Assert.True(foot.TranslatePoint(default, window)!.Value.Y >= list.TranslatePoint(new Point(0, list.Bounds.Height), window)!.Value.Y);
    }

    [AvaloniaFact]
    public void The_Run_view_of_a_Job_with_no_Runs_shows_the_empty_text_and_Edit_Job_opens_the_editor()
    {
        var window = Open(TwoJobs);

        Assert.Contains("This Job has no Runs. Select Run to start the first one.", VisibleTexts(window.FindControl<Control>("RunView")!));
        Assert.False(window.FindControl<Control>("RunMap")!.IsEffectivelyVisible);
        Assert.False(window.FindControl<Control>("ScriptList")!.IsEffectivelyVisible);
        Assert.False(IsVisible(window, "JobForm"));

        Click(window, "EditJobCommand");

        Assert.True(IsVisible(window, "JobForm"));
        Assert.False(window.FindControl<Control>("RunView")!.IsEffectivelyVisible);
        Assert.True(window.FindControl<Control>("JobList")!.IsEffectivelyVisible); // the left list stays

        Click(window, "BackCommand");

        Assert.False(IsVisible(window, "JobForm"));
        Assert.True(window.FindControl<Control>("RunView")!.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void The_editor_has_the_fields_of_the_spec_with_the_labels_on_the_left_and_the_help_texts()
    {
        var window = Open(TwoJobs);
        Click(window, "EditJobCommand");
        var form = Find<Control>(window, "JobForm");

        var labels = form.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("label")).ToArray();
        Assert.Equal(
            ["Name", "Script folder", "Connection", "Parallelism", "Order", "On failure", "Deadlock retry count",
                "Time limit for a Script", "File size limit (MB)", "Fallback encoding"],
            labels.Select(l => l.Text));
        string[] fields =
        [
            "JobName", "JobScriptFolder", "JobConnection", "JobParallelism", "AllInParallel", "StopOnFirstFailure",
            "JobDeadlockRetryCount", "JobTimeLimit", "JobFileSizeLimit", "JobFallbackEncoding",
        ];
        var lastTop = double.MinValue;
        for (var i = 0; i < fields.Length; i++)
        {
            var label = new Rect(labels[i].TranslatePoint(default, window)!.Value, labels[i].Bounds.Size);
            var field = Find<Control>(window, fields[i]);
            var at = new Rect(field.TranslatePoint(default, window)!.Value, field.Bounds.Size);
            Assert.True(label.Right <= at.Left, $"The label of {fields[i]} is not on the left");
            Assert.True(label.Top < at.Bottom && at.Top < label.Bottom, $"The label of {fields[i]} is not in the row of its field");
            Assert.True(at.Top > lastTop, $"{fields[i]} is not below the field before it");
            lastTop = at.Top;
        }

        Assert.Equal("Browse", Find<Button>(window, "BrowseCommand").Content);
        Assert.Equal(["All in parallel", "Folder by folder"], new[] { "AllInParallel", "FolderByFolder" }.Select(n => Find<RadioButton>(window, n).Content));
        Assert.Equal(
            ["Stop on first failure", "Continue and collect failures"],
            new[] { "StopOnFirstFailure", "ContinueOnFailure" }.Select(n => Find<RadioButton>(window, n).Content));
        // Hotfix uses Production, which has the default parallelism 8.
        Assert.Equal("Connection default: 8", Find<TextBlock>(window, "ParallelismHelp").Text);
        // One line of help text for Parallelism, Order, On failure, Deadlock retry count, Time limit and Fallback encoding.
        var help = form.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("help") && t.IsEffectivelyVisible).ToArray();
        Assert.Equal(6, help.Length);
        Assert.All(help, h => Assert.False(string.IsNullOrWhiteSpace(h.Text)));
        // All code pages that .NET supplies.
        Assert.Equal(ScriptFileReader.FallbackEncodings, Find<ComboBox>(window, "JobFallbackEncoding").Items.Cast<string>());
    }

    [AvaloniaFact]
    public void Parallelism_shows_the_Workspace_setting_for_a_Connection_with_no_default()
    {
        var window = Open(TwoJobs);
        MainOf(window).Jobs!.Selected = MainOf(window).Jobs!.Items[1]; // Release, on Sales UAT
        Dispatcher.UIThread.RunJobs();
        Click(window, "EditJobCommand");

        Assert.Equal("Connection default: 2", Find<TextBlock>(window, "ParallelismHelp").Text);
    }

    [AvaloniaFact]
    public void A_change_goes_to_the_Workspace_only_with_Save_and_Discard_puts_the_saved_values_back()
    {
        var window = Open(TwoJobs);
        var workspace = MainOf(window).Workspace!;
        var saved = workspace.Jobs()[0];
        Click(window, "EditJobCommand");
        Assert.False(Find<Button>(window, "SaveJobCommand").IsEffectivelyEnabled);
        Assert.False(Find<Button>(window, "DiscardJobCommand").IsEffectivelyEnabled);

        Type(window, "JobName", "Hotfix 2");
        Click(window, "FolderByFolder");

        Assert.Equal(saved, workspace.Jobs()[0]);
        // The changes are not lost: the user saves or discards them first.
        Assert.False(window.FindControl<ListBox>("JobList")!.IsEffectivelyEnabled);
        Assert.False(Find<Button>(window, "NewJobCommand").IsEffectivelyEnabled);
        Assert.False(Find<Button>(window, "BackCommand").IsEffectivelyEnabled);

        Click(window, "DiscardJobCommand");

        Assert.Equal("Hotfix", Find<TextBox>(window, "JobName").Text);
        Assert.True(Find<RadioButton>(window, "AllInParallel").IsChecked);
        Assert.True(window.FindControl<ListBox>("JobList")!.IsEffectivelyEnabled);

        Type(window, "JobName", "Hotfix 2");
        Select(window, "JobConnection", 1); // Sales UAT
        Type(window, "JobParallelism", "6");
        Click(window, "FolderByFolder");
        Click(window, "ContinueOnFailure");
        Type(window, "JobDeadlockRetryCount", "0");
        Type(window, "JobTimeLimit", "30");
        Type(window, "JobFileSizeLimit", "10");
        Find<ComboBox>(window, "JobFallbackEncoding").SelectedItem = "utf-16";
        Dispatcher.UIThread.RunJobs();
        Click(window, "SaveJobCommand");

        var sales = workspace.Connections().Single(c => c.Name == "Sales UAT").Id;
        Assert.Equal(
            new Job(saved.Id, "Hotfix 2", saved.ScriptFolder, sales, 6, true, FailureMode.Continue, 0, 30, 10, "utf-16"),
            workspace.Jobs()[0]);
        Assert.Equal(["Hotfix 2|No Runs", "Release|No Runs"], Rows(window));
        Assert.True(IsVisible(window, "JobForm")); // the editor stays open
        Assert.False(Find<Button>(window, "SaveJobCommand").IsEffectivelyEnabled);

        // Back to "All in parallel" and "Stop on first failure" with the first radio button of each pair.
        Click(window, "AllInParallel");
        Click(window, "StopOnFirstFailure");
        Click(window, "SaveJobCommand");

        Assert.Equal((false, FailureMode.Stop), (workspace.Jobs()[0].FolderByFolder, workspace.Jobs()[0].FailureMode));
    }

    [AvaloniaTheory]
    [InlineData("JobName", " ")]
    [InlineData("JobScriptFolder", "")]
    [InlineData("JobParallelism", "0")]
    [InlineData("JobDeadlockRetryCount", "")]
    [InlineData("JobDeadlockRetryCount", "-1")]
    [InlineData("JobTimeLimit", "0")]
    [InlineData("JobFileSizeLimit", "")]
    [InlineData("JobFileSizeLimit", "many")]
    public void Save_is_not_available_for_a_Job_with_a_value_that_is_not_valid(string field, string value)
    {
        var window = Open(TwoJobs);
        Click(window, "EditJobCommand");

        Type(window, field, value);

        Assert.False(Find<Button>(window, "SaveJobCommand").IsEffectivelyEnabled);
        Assert.True(Find<Button>(window, "DiscardJobCommand").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public void Discard_of_a_new_Job_goes_back_to_the_selected_Job()
    {
        var window = Open(TwoJobs);

        Click(window, "NewJobCommand");
        Assert.Equal("", Find<TextBox>(window, "JobName").Text ?? "");
        Assert.False(Find<Button>(window, "SaveJobCommand").IsEffectivelyEnabled); // no name, no folder, no Connection
        Type(window, "JobName", "Not wanted");
        Click(window, "DiscardJobCommand");

        Assert.Equal(["Hotfix|No Runs", "Release|No Runs"], Rows(window));
        Assert.Equal("Hotfix", window.FindControl<TextBlock>("JobTitle")!.Text);
        Assert.True(window.FindControl<Control>("RunView")!.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void A_Duplicate_Job_gets_one_warning_line_and_Save_is_available()
    {
        var window = Open(TwoJobs);
        Click(window, "EditJobCommand");
        Assert.False(IsVisible(window, "DuplicateLine"));

        // The script folder and the Connection of the Job "Release".
        Click(window, "BrowseCommand");
        Assert.False(IsVisible(window, "DuplicateLine")); // the same folder, a different Connection
        Select(window, "JobConnection", 1);

        Assert.True(IsVisible(window, "DuplicateLine"));
        Assert.Equal(
            "Duplicate Job: \"Release\" has the same script folder and Connection.", Find<TextBlock>(window, "DuplicateLine").Text);

        Click(window, "SaveJobCommand");

        Assert.Null(MainOf(window).Dialog);
        Assert.Equal([Scripts, Scripts], MainOf(window).Workspace!.Jobs().Select(j => j.ScriptFolder));
        Assert.True(IsVisible(window, "DuplicateLine"));
    }

    [AvaloniaFact]
    public void Delete_is_at_the_bottom_right_and_asks_for_a_confirmation()
    {
        var window = Open(TwoJobs);
        var backdrop = window.FindControl<Control>("DialogBackdrop")!;
        Click(window, "EditJobCommand");
        var delete = Find<Button>(window, "DeleteJobCommand");
        var form = Find<Control>(window, "JobForm");
        Assert.True(delete.TranslatePoint(default, form)!.Value.X > form.Bounds.Width / 2);
        Assert.True(delete.TranslatePoint(default, window)!.Value.Y > Find<Control>(window, "JobFallbackEncoding").TranslatePoint(default, window)!.Value.Y);

        Click(window, "DeleteJobCommand");
        Assert.True(backdrop.IsEffectivelyVisible);
        Assert.Contains(VisibleTexts(window.FindControl<Control>("Dialog")!), t => t.Contains("Hotfix", StringComparison.Ordinal));
        ClickDialogButton(window, "Cancel");
        Assert.False(backdrop.IsEffectivelyVisible);
        Assert.Equal(["Hotfix|No Runs", "Release|No Runs"], Rows(window));

        Click(window, "DeleteJobCommand");
        ClickDialogButton(window, "Delete");

        Assert.False(backdrop.IsEffectivelyVisible);
        Assert.Equal(["Release|No Runs"], Rows(window));
        Assert.False(IsVisible(window, "JobForm"));
        Assert.Equal("Release", window.FindControl<TextBlock>("JobTitle")!.Text);
        window.Close();
        Assert.Equal(["Release|No Runs"], Rows(Open()));
    }

    [AvaloniaFact]
    public void The_band_follows_the_selected_Job_and_the_Connection_name_goes_to_that_Connection()
    {
        var window = Open(TwoJobs);
        var band = window.FindControl<Border>("Band")!;

        // Hotfix is first in the list. Its Connection has Display warning, and Entra ID with no account hint.
        Assert.Contains("warn", band.Classes);
        Assert.Equal(
            ["WARNING", "Connection", "Production", "Database", "SalesDb", "Server", "sql-prod-01.corp.example",
                "Microsoft Entra ID", "account selected at sign-in"],
            VisibleTexts(band));

        MainOf(window).Jobs!.Selected = MainOf(window).Jobs!.Items[1];
        Dispatcher.UIThread.RunJobs();

        Assert.DoesNotContain("warn", band.Classes);
        Assert.Equal(
            ["Connection", "Sales UAT", "Database", "SalesDb_UAT", "Server", "sql-uat-02.corp.example", "SQL Server login", "deploy_uat"],
            VisibleTexts(band));

        Click(window, "GoToConnectionCommand");

        Assert.True(window.FindControl<RadioButton>("ConnectionsTab")!.IsChecked);
        Assert.Equal("Sales UAT", MainOf(window).Connections!.Selected!.Name);
        Assert.Equal("Sales UAT", Find<TextBox>(window, "ConnectionName").Text);
        Assert.True(Find<Control>(window, "ConnectionForm").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void A_Job_row_shows_a_warning_triangle_when_its_Connection_has_Display_warning()
    {
        var window = Open(TwoJobs);
        Control[] Marks() =>
        [
            .. window.FindControl<ListBox>("JobList")!.GetVisualDescendants().OfType<Control>()
                .Where(c => c.Name == "WarningMark" && c.IsEffectivelyVisible),
        ];

        // Hotfix (first) uses Production, which has Display warning. Release uses Sales UAT.
        var mark = Assert.IsType<Avalonia.Controls.Shapes.Path>(Assert.Single(Marks()));
        Assert.Equal("Hotfix", VisibleTexts(mark.FindAncestorOfType<ListBoxItem>()!)[0]);
        Assert.Same(window.FindResource(window.ActualThemeVariant, "Quiet"), mark.Stroke);
        Assert.Equal("The Connection of this Job has Display warning on: Run asks for the database name", ToolTip.GetTip(mark));
        Assert.Equal(["Hotfix|No Runs", "Release|No Runs"], Rows(window));

        // Display warning off for Production.
        window.FindControl<RadioButton>("ConnectionsTab")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Find<CheckBox>(window, "DisplayWarning").IsChecked = false;
        Click(window, "SaveCommand");
        window.FindControl<RadioButton>("JobsTab")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(Marks());
    }

    [AvaloniaFact]
    public async Task An_Active_Run_of_a_different_Job_does_not_change_the_band()
    {
        Directory.CreateDirectory(_folder.PathOf("hotfix"));
        File.WriteAllText(_folder.PathOf("hotfix/a.sql"), "SELECT 1");
        _folder.Executor.Run = async (_, _) =>
        {
            await _folder.Hold.Task;
            return new ScriptOutcome.Succeeded();
        };
        var window = Open(TwoJobs);
        var jobs = MainOf(window).Jobs!;
        var band = window.FindControl<Border>("Band")!;

        // Hotfix uses Production, which has Display warning.
        _ = jobs.StartRunAsync(jobs.Items.Single(j => j.Name == "Hotfix"), password: null);
        jobs.Selected = jobs.Items.Single(j => j.Name == "Release");
        while (jobs.Rows.Single(r => r.Job.Name == "Hotfix").Running == 0)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.DoesNotContain("warn", band.Classes);
        Assert.DoesNotContain("WARNING", VisibleTexts(band));
    }

    [AvaloniaFact]
    public void The_band_shows_a_change_of_the_Connection()
    {
        var window = Open(TwoJobs);
        window.FindControl<RadioButton>("ConnectionsTab")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();

        Type(window, "ConnectionName", "Live"); // Production, the Connection of Hotfix
        Click(window, "SaveCommand");
        window.FindControl<RadioButton>("JobsTab")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();

        Assert.Contains("Live", VisibleTexts(window.FindControl<Border>("Band")!));
        Click(window, "EditJobCommand");
        Assert.Equal("Live", Assert.IsType<Connection>(Find<ComboBox>(window, "JobConnection").SelectedItem).Name);
        Assert.False(Find<Button>(window, "SaveJobCommand").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public void The_Connection_form_lists_the_Jobs_that_use_the_Connection_and_a_row_opens_the_Job()
    {
        var window = Open(workspace =>
        {
            TwoJobs(workspace);
            workspace.SaveConnection(SalesUat with { Name = "Not used" });
        });
        var connections = MainOf(window).Connections!;
        window.FindControl<RadioButton>("ConnectionsTab")!.IsChecked = true;
        connections.Selected = connections.Items.Single(c => c.Name == "Not used");
        Dispatcher.UIThread.RunJobs();
        var section = Find<Control>(window, "UsingJobs");

        Assert.Equal(["Jobs that use this Connection", "No Job uses this Connection."], VisibleTexts(section));
        Assert.True(Find<Button>(window, "DeleteCommand").IsEffectivelyEnabled);

        connections.Selected = connections.Items.Single(c => c.Name == "Sales UAT");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(["Jobs that use this Connection", "Release", "No Runs"], VisibleTexts(section));
        var delete = Find<Button>(window, "DeleteCommand");
        Assert.False(delete.IsEffectivelyEnabled);
        Assert.Equal("Used by 1 Job", ToolTip.GetTip(delete));

        Click(window, section.GetVisualDescendants().OfType<Button>().Single());

        Assert.True(window.FindControl<RadioButton>("JobsTab")!.IsChecked);
        Assert.Equal("Release", window.FindControl<TextBlock>("JobTitle")!.Text);
        Assert.True(window.FindControl<Control>("RunView")!.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void The_Connection_form_follows_a_change_of_a_Job()
    {
        var window = Open(TwoJobs);

        // Hotfix goes from Production to Sales UAT.
        Click(window, "EditJobCommand");
        Select(window, "JobConnection", 1);
        Click(window, "SaveJobCommand");
        window.FindControl<RadioButton>("ConnectionsTab")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();

        // Production is selected.
        Assert.Contains("No Job uses this Connection.", VisibleTexts(Find<Control>(window, "UsingJobs")));
        Assert.True(Find<Button>(window, "DeleteCommand").IsEffectivelyEnabled);

        MainOf(window).Connections!.Selected = MainOf(window).Connections!.Items[1];
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Used by 2 Jobs", ToolTip.GetTip(Find<Button>(window, "DeleteCommand")));
    }
}

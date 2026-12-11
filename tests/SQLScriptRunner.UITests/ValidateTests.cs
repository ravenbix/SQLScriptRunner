using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SQLScriptRunner.Engine;
using SQLScriptRunner.Engine.Tests;
using SQLScriptRunner.ViewModels;
using SQLScriptRunner.Views;
using Xunit;

namespace SQLScriptRunner.UITests;

public sealed class ValidateTests : IDisposable
{
    private readonly TestFolder _folder = new();
    // The server of the server phase. The default is: no Batch has an error.
    private readonly FakeExecutor _executor = new();
    private readonly List<(string Connection, string? Password)> _signIns = [];

    private string Scripts => _folder.PathOf("scripts");

    public void Dispose() => _folder.Dispose();

    private void Add(string relativePath, string text)
    {
        var path = Path.GetFullPath(Path.Combine(Scripts, relativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>Two Scripts with three errors and one warning, and one Script with a warning only.</summary>
    private void AddScriptsWithErrors()
    {
        Add("01_tables.sql", "CREATE TABLE t (id int);\nGO 0\nSELECT $(Name);\nGO;");
        Add("02_data/insert.sql", "INSERT INTO t VALUES (1);\nGO\n:r more.sql");
        Add("03_empty.sql", "-- nothing");
    }

    /// <summary>App start in the Run view of the Job "Release", which has no Runs.</summary>
    private MainWindow Open()
    {
        var path = _folder.PathOf("releases.ssrw");
        if (!File.Exists(path))
        {
            using var workspace = Workspace.Create(path);
            workspace.SaveJob(new(0, "Release", Scripts, workspace.SaveConnection(
                new(0, "Sales UAT", "sql-uat-02.corp.example", "SalesDb_UAT", AuthMode.Sql, "deploy_uat", false, null, false))));
        }

        var window = _folder.Start(path);
        MainOf(window).Jobs!.Executor = (connection, password) =>
        {
            _signIns.Add((connection.Name, password));
            return _executor;
        };
        return window;
    }

    private static T Find<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static bool IsVisible(Window window, string name) =>
        window.GetVisualDescendants().OfType<Control>().SingleOrDefault(c => c.Name == name)?.IsEffectivelyVisible ?? false;

    private static void Click(Window window, Control control)
    {
        Assert.True(control.IsEffectivelyVisible && control.IsEffectivelyEnabled, $"{control.Name} is not available");
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Click(Window window, string name) => Click(window, Find<Control>(window, name));

    private static string Text(Window window, string name) => Find<TextBlock>(window, name).Text ?? "";

    /// <summary>Gives the UI thread back until the condition is true.</summary>
    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.True(condition(), "The condition did not become true in 5 seconds.");
    }

    /// <summary>Selects Validate, gives the password and waits for the end of the check.</summary>
    private static async Task RunValidate(Window window, string command = "ValidateCommand")
    {
        Click(window, command);
        await SignIn(window);
        await Until(() => IsVisible(window, "ValidateTotals"));
    }

    /// <summary>Waits for the inline sign-in, types the password and selects Connect.</summary>
    private static async Task SignIn(Window window)
    {
        await Until(() => IsVisible(window, "PromptPassword") && Find<TextBox>(window, "PromptPassword").IsFocused);
        window.KeyTextInput("s3cret");
        Dispatcher.UIThread.RunJobs();
        Click(window, "PromptConnect");
    }

    private void ServerGives(Func<string, IReadOnlyList<ServerError>?> errors) =>
        _executor.CheckSyntax = batch => Task.FromResult(errors(batch));

    private static MainViewModel MainOf(Window window) => (MainViewModel)window.DataContext!;

    private static readonly string[] AllRows =
    [
        "✕ Error|01_tables.sql:2|Bad GO count '0': the count must be an integer from 1 to 2147483647|Open in editor",
        "✕ Error|01_tables.sql:4|GO; is not permitted: remove the semicolon|Open in editor",
        "! Warning|01_tables.sql:3|Script contains $(Name); v1 does not substitute variables|Open in editor",
        "✕ Error|02_data/insert.sql:3|SQLCMD command lines are not permitted in a Script|Open in editor",
        "! Warning|03_empty.sql|Script has no Batches|Open in editor",
    ];

    /// <summary>One entry for each row of the result list: the tag, the path with the line, and the message.</summary>
    private static string[] Rows(Window window) =>
    [
        .. Find<ListBox>(window, "ValidateResults").GetVisualDescendants().OfType<ListBoxItem>()
            .Select(row => string.Join("|", row.GetVisualDescendants().OfType<TextBlock>()
                .Where(t => t.IsEffectivelyVisible).Select(t => t.Text))),
    ];

    [AvaloniaFact]
    public async Task Validate_on_a_folder_with_errors_shows_the_totals_and_one_row_for_each_result()
    {
        AddScriptsWithErrors();
        var window = Open();

        await RunValidate(window);

        Assert.True(Find<Control>(window, "Dialog").IsEffectivelyVisible);
        Assert.Equal("3 Scripts checked, 2 with errors. The Run cannot start.", Text(window, "ValidateTotals"));
        Assert.False(IsVisible(window, "SyntaxNotChecked"));
        Assert.Equal(AllRows, Rows(window));
        // The Scripts with a local error did not go to the server.
        Assert.Equal(["SET NOEXEC ON", "SET PARSEONLY ON"], _executor.Checked);
        // The dialog host does not cut the panel to the width of a message dialog.
        Assert.Equal(860, window.GetVisualDescendants().OfType<ValidateView>().Single().Bounds.Width);
    }

    [AvaloniaFact]
    public async Task During_the_check_the_panel_shows_the_phase_and_the_Script_number_and_Cancel_stops_the_check()
    {
        AddScriptsWithErrors();
        var window = Open();
        using var gate = new SemaphoreSlim(0);
        MainOf(window).Jobs!.LocalPhase = (job, progress, cancel) =>
        {
            progress(2, 3);
            gate.Wait(cancel);
            return Validate.Local(job, progress, cancel);
        };

        Click(window, "ValidateCommand");
        await Until(() => Text(window, "ValidateProgress") == "Script 2 of 3");

        Assert.Equal("Local phase", Text(window, "ValidatePhase"));
        Assert.False(IsVisible(window, "ValidateTotals"));
        Assert.False(Find<Button>(window, "ValidateAgain").IsEffectivelyEnabled);
        Click(window, "CancelValidate");
        await Until(() => IsVisible(window, "ValidateMessage"));

        Assert.Equal("Validate was cancelled.", Text(window, "ValidateMessage"));
        Assert.False(IsVisible(window, "ValidatePhase"));
        Assert.False(IsVisible(window, "ValidateTotals"));
        Click(window, "CloseValidate");
        Assert.False(IsVisible(window, "ValidateStatus"));
    }

    [AvaloniaFact]
    public async Task The_Errors_and_Warnings_counters_filter_the_list_one_at_a_time_and_a_second_click_clears()
    {
        AddScriptsWithErrors();
        var window = Open();
        await RunValidate(window);
        var errors = Find<ToggleButton>(window, "ErrorsCounter");
        var warnings = Find<ToggleButton>(window, "WarningsCounter");
        Assert.Equal(["Errors", "3"], errors.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        Assert.Equal(["Warnings", "2"], warnings.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

        Click(window, errors);
        Assert.Equal([AllRows[0], AllRows[1], AllRows[3]], Rows(window));

        Click(window, warnings);
        Assert.Equal([AllRows[2], AllRows[4]], Rows(window));
        Assert.False(errors.IsChecked);

        Click(window, warnings);
        Assert.Equal(AllRows, Rows(window));
    }

    [AvaloniaFact]
    public async Task Copy_all_puts_the_results_on_the_clipboard_and_Validate_again_does_the_check_again_in_the_open_modal()
    {
        AddScriptsWithErrors();
        var window = Open();
        await RunValidate(window);

        Click(window, "ErrorsCounter"); // the filter does not change the copy
        Click(window, "CopyAll");

        Assert.Equal(
            string.Join(
                Environment.NewLine,
                "3 Scripts checked, 2 with errors. The Run cannot start.",
                "Error\t01_tables.sql:2\tBad GO count '0': the count must be an integer from 1 to 2147483647",
                "Error\t01_tables.sql:4\tGO; is not permitted: remove the semicolon",
                "Warning\t01_tables.sql:3\tScript contains $(Name); v1 does not substitute variables",
                "Error\t02_data/insert.sql:3\tSQLCMD command lines are not permitted in a Script",
                "Warning\t03_empty.sql\tScript has no Batches"),
            await window.Clipboard!.TryGetTextAsync());

        // The user corrects the files.
        Add("01_tables.sql", "CREATE TABLE t (id int);");
        Add("02_data/insert.sql", "INSERT INTO t VALUES (1);");
        Add("03_empty.sql", "SELECT 1;");
        Click(window, "ValidateAgain");
        await SignIn(window);
        await Until(() => IsVisible(window, "ValidateTotals") && Text(window, "ValidateTotals").StartsWith("No", StringComparison.Ordinal));

        Assert.Equal("No findings in 3 Scripts", Text(window, "ValidateTotals"));
        Assert.False(IsVisible(window, "SyntaxNotChecked"));
        Assert.False(IsVisible(window, "ValidateResults"));
        Assert.False(IsVisible(window, "ErrorsCounter"));
        Assert.False(IsVisible(window, "CopyAll"));
    }

    [AvaloniaFact]
    public async Task Open_in_editor_opens_the_Script_of_the_row_and_a_failure_is_one_inline_message()
    {
        AddScriptsWithErrors();
        var window = Open();
        string? opened = null;
        window.OpenInEditor = path =>
        {
            opened = path;
            return Task.FromResult(opened.EndsWith("insert.sql", StringComparison.Ordinal));
        };
        await RunValidate(window);
        Button OpenInEditor(int row) => Find<ListBox>(window, "ValidateResults").GetVisualDescendants().OfType<ListBoxItem>()
            .ElementAt(row).GetVisualDescendants().OfType<Button>().Single();

        Click(window, OpenInEditor(3));
        Assert.Equal(Path.Combine(Scripts, "02_data", "insert.sql"), opened);
        Assert.False(IsVisible(window, "ValidateMessage"));

        Click(window, OpenInEditor(0));
        Assert.Equal(Path.Combine(Scripts, "01_tables.sql"), opened);
        Assert.Equal("No program opened the file. Set a default program for .sql files.", Text(window, "ValidateMessage"));

        File.Delete(Path.Combine(Scripts, "03_empty.sql"));
        Click(window, OpenInEditor(4));
        Assert.Equal($"File not found: {Path.Combine(Scripts, "03_empty.sql")}", Text(window, "ValidateMessage"));
    }

    [AvaloniaFact]
    public async Task The_Run_view_shows_the_status_line_of_the_last_result_and_a_click_opens_the_result_again()
    {
        AddScriptsWithErrors();
        var window = Open();
        Assert.False(IsVisible(window, "ValidateStatus"));
        await RunValidate(window);

        Click(window, "CloseValidate");

        Assert.False(Find<Control>(window, "Dialog").IsEffectivelyVisible);
        Assert.Matches(@"^Validate \d\d:\d\d: 3 errors, 2 warnings$", Assert.IsType<string>(Find<Button>(window, "ValidateStatus").Content));

        MainOf(window).Jobs!.LocalPhase = (_, _, _) => throw new InvalidOperationException("The click must not do the check again.");
        Click(window, "ValidateStatus");
        Assert.Equal("3 Scripts checked, 2 with errors. The Run cannot start.", Text(window, "ValidateTotals"));
        Assert.Equal(AllRows, Rows(window));
        Click(window, "CloseValidate");

        // The result is not in the Workspace.
        window.Close();
        Assert.False(IsVisible(Open(), "ValidateStatus"));
    }

    [AvaloniaFact]
    public async Task The_status_line_clears_when_the_Job_changes()
    {
        Add("a.sql", "SELECT $(Name);");
        var window = Open();
        await RunValidate(window);
        Assert.Equal("1 Scripts checked, 0 with errors.", Text(window, "ValidateTotals"));
        Click(window, "CloseValidate");
        Assert.Matches(@"^Validate \d\d:\d\d: 0 errors, 1 warning$", Assert.IsType<string>(Find<Button>(window, "ValidateStatus").Content));

        Click(window, "EditJobCommand");
        var name = Find<TextBox>(window, "JobName");
        name.Focus();
        name.SelectAll();
        window.KeyTextInput("Release 2");
        Dispatcher.UIThread.RunJobs();
        Click(window, "SaveJobCommand");
        Click(window, "BackCommand");

        Assert.Equal("Release 2", Text(window, "JobTitle"));
        Assert.False(IsVisible(window, "ValidateStatus"));
    }

    [AvaloniaFact]
    public void Validate_is_not_available_while_the_Job_has_an_Active_Run()
    {
        var validate = Find<Button>(Open(), "ValidateCommand");
        Assert.True(validate.IsEffectivelyEnabled);
        Assert.Equal("Check all Scripts of this Job. Executes nothing.", ToolTip.GetTip(validate));

        // The Run view shows a Job that has Runs as a Job with an Active Run, until the Run ticket.
        validate = Find<Button>(_folder.OpenRunView(), "ValidateCommand");
        Assert.False(validate.IsEffectivelyEnabled);
        Assert.Equal("This Job has an Active Run", ToolTip.GetTip(validate));
    }

    [AvaloniaFact]
    public async Task The_result_list_makes_rows_only_for_the_results_in_view()
    {
        for (var i = 0; i < 300; i++)
            Add($"{i:000}.sql", "SELECT $(Name);");
        var window = Open();

        await RunValidate(window);

        Assert.Equal(300, Find<ListBox>(window, "ValidateResults").ItemCount);
        Assert.InRange(Rows(window).Length, 1, 60);
    }

    [AvaloniaFact]
    public async Task After_the_inline_sign_in_the_server_checks_each_Batch_and_the_panel_shows_the_server_results()
    {
        Add("a.sql", "SELECT 1;\nGO 3\nSELECT 2;\nSELEC x;");
        Add("b.sql", "USE gone;");
        Add("c.sql", "SELECT 1;\nGO;");
        var gate = new TaskCompletionSource();
        _executor.CheckSyntax = async batch =>
        {
            if (batch == "USE gone;")
                await gate.Task;
            return batch.Contains("SELEC x", StringComparison.Ordinal) ? [new(102, 15, 2, "Incorrect syntax near 'x'.")]
                : batch == "USE gone;" ? [new(911, 16, 1, "Database 'gone' does not exist. Make sure that the name is entered correctly.")]
                : [];
        };
        var window = Open();

        Click(window, "ValidateCommand");
        await Until(() => IsVisible(window, "PromptPassword"));

        // The sign-in is in the Validate modal, not in a dialog of its own.
        Assert.IsType<ValidateViewModel>(MainOf(window).Dialog);
        Assert.Equal("Password for deploy_uat", Text(window, "PromptTitle"));
        Assert.Equal("Starts after the sign-in. The server checks the syntax of each Batch.", Text(window, "ValidateSignInHint"));
        Assert.False(IsVisible(window, "ValidateTotals"));
        Assert.Empty(_executor.Targets);

        await SignIn(window);
        await Until(() => Text(window, "ValidateProgress") == "Script 2 of 3");

        Assert.Equal("Server phase", Text(window, "ValidatePhase"));
        Assert.False(IsVisible(window, "ValidateSignInHint"));
        Assert.False(IsVisible(window, "PromptPassword"));
        gate.SetResult();
        await Until(() => IsVisible(window, "ValidateTotals"));

        Assert.Equal("3 Scripts checked, 2 with errors. The Run cannot start.", Text(window, "ValidateTotals"));
        Assert.False(IsVisible(window, "SyntaxNotChecked"));
        Assert.False(IsVisible(window, "ValidateMessage"));
        Assert.Equal(
            [
                "✕ Error|a.sql:4, Batch 2, error 102|Incorrect syntax near 'x'.|Open in editor",
                "! Warning|b.sql:1, Batch 1, error 911|Database 'gone' does not exist or the login has no access. "
                + "The rest of this Batch was not checked.|Open in editor",
                "✕ Error|c.sql:2|GO; is not permitted: remove the semicolon|Open in editor",
            ],
            Rows(window));
        // One connection, with the password of the prompt. Each Batch one time, and no Batch of the Script with a local error.
        Assert.Equal([("Sales UAT", "s3cret")], _signIns);
        Assert.Equal([new RunTarget(1, "sql-uat-02.corp.example", "SalesDb_UAT", "deploy_uat")], _executor.Targets);
        Assert.Equal(
            [
                "SET NOEXEC ON", "SET PARSEONLY ON", "SET QUOTED_IDENTIFIER ON", "SELECT 1;", "SELECT 2;\nSELEC x;",
                "SET QUOTED_IDENTIFIER ON", "USE gone;",
            ],
            _executor.Checked);
        await Until(() => _executor.OpenSessions == 0);
        Click(window, "CloseValidate");
        Assert.Matches(@"^Validate \d\d:\d\d: 2 errors, 1 warning$", Assert.IsType<string>(Find<Button>(window, "ValidateStatus").Content));
    }

    [AvaloniaFact]
    public async Task A_sign_in_that_fails_keeps_the_local_results_with_Syntax_not_checked()
    {
        Add("a.sql", "SELECT $(Name);");
        _executor.Open = _ => throw new InvalidOperationException("Login failed for user 'deploy_uat'.");
        var window = Open();

        Click(window, "ValidateCommand");
        await SignIn(window);
        await Until(() => IsVisible(window, "PromptError"));

        Assert.Equal("Login failed for user 'deploy_uat'.", Text(window, "PromptError"));
        Click(window, "PromptCancel");
        await Until(() => IsVisible(window, "ValidateTotals"));

        Assert.Equal("Syntax not checked", Text(window, "SyntaxNotChecked"));
        Assert.Equal("No connection: Login failed for user 'deploy_uat'.", Text(window, "ValidateMessage"));
        Assert.Equal(["! Warning|a.sql:1|Script contains $(Name); v1 does not substitute variables|Open in editor"], Rows(window));
        Assert.False(IsVisible(window, "PromptTitle"));
        Assert.Empty(_executor.Checked);
        Click(window, "CopyAll");
        Assert.Contains($"{Environment.NewLine}Syntax not checked{Environment.NewLine}", await window.Clipboard!.TryGetTextAsync());
    }

    [AvaloniaFact]
    public async Task A_connection_that_drops_in_the_server_phase_keeps_the_local_results_with_Syntax_not_checked()
    {
        Add("a.sql", "SELEC 1;");
        Add("b.sql", "SELECT $(Name);");
        ServerGives(batch => batch.Contains("SELEC ", StringComparison.Ordinal) ? [new(102, 15, 1, "Incorrect syntax.")]
            : batch.Contains("Name", StringComparison.Ordinal) ? null
            : []);
        var window = Open();

        await RunValidate(window);

        Assert.Equal("Syntax not checked", Text(window, "SyntaxNotChecked"));
        Assert.Equal("The connection to the server failed during the server phase.", Text(window, "ValidateMessage"));
        Assert.Equal(["! Warning|b.sql:1|Script contains $(Name); v1 does not substitute variables|Open in editor"], Rows(window));
        await Until(() => _executor.OpenSessions == 0);
    }

    [AvaloniaFact]
    public async Task Cancel_stops_the_server_phase_and_closes_the_connection()
    {
        Add("a.sql", "SELECT 1;");
        Add("b.sql", "SELECT 2;");
        var gate = new TaskCompletionSource();
        _executor.CheckSyntax = async batch =>
        {
            if (batch == "SELECT 1;")
                await gate.Task;
            return [];
        };
        var window = Open();
        Click(window, "ValidateCommand");
        await SignIn(window);
        await Until(() => Text(window, "ValidateProgress") == "Script 1 of 2");

        Click(window, "CancelValidate");
        await Until(() => _executor.Aborted == 1); // the cancel closes the connection: the Batch in work ends
        gate.SetResult();
        await Until(() => IsVisible(window, "ValidateMessage"));

        Assert.Equal("Validate was cancelled.", Text(window, "ValidateMessage"));
        Assert.False(IsVisible(window, "ValidateTotals"));
        Assert.DoesNotContain("SELECT 2;", _executor.Checked);
        await Until(() => _executor.OpenSessions == 0);
        Click(window, "CloseValidate");
        Assert.False(IsVisible(window, "ValidateStatus"));
    }

    [AvaloniaFact]
    public async Task A_saved_password_starts_the_server_phase_with_no_prompt()
    {
        Add("a.sql", "SELECT 1;");
        var window = Open();
        var main = MainOf(window);
        var workspace = main.Workspace!;
        workspace.SetUseKeystore(1, true);
        ((FakeKeystore)main.Keystore).Entries[workspace.KeystoreKey(1)] = "saved";

        Click(window, "ValidateCommand");
        await Until(() => IsVisible(window, "ValidateTotals"));

        Assert.Equal("No findings in 1 Scripts", Text(window, "ValidateTotals"));
        Assert.False(IsVisible(window, "SyntaxNotChecked"));
        Assert.Equal([("Sales UAT", "saved")], _signIns);
        Assert.Contains("SELECT 1;", _executor.Checked);
    }
}

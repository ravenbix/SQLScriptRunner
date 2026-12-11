using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Path = System.IO.Path;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SQLScriptRunner.Controls;
using SQLScriptRunner.Engine;
using SQLScriptRunner.Engine.Tests;
using SQLScriptRunner.ViewModels;
using SQLScriptRunner.Views;
using Xunit;

namespace SQLScriptRunner.UITests;

/// <summary>The pre-run summary and the Run view, with a fake sign-in and the fake Executor.</summary>
/// <remarks>The sign-in of the summary is the connection of the server phase of Validate: <see cref="_server"/>.</remarks>
public sealed class RunTests : IDisposable
{
    private static readonly Connection SalesUat = new(
        0, "Sales UAT", "sql-uat-02.corp.example", "SalesDb_UAT", AuthMode.Sql, "deploy_uat", false, null, false);

    private static readonly ScriptOutcome Succeeded = new ScriptOutcome.Succeeded();

    private readonly TestFolder _folder = new();
    private readonly FakeSignIn _signIn = new();
    // The server of the Validate in the pre-run summary. The default is: no Batch has an error.
    private readonly FakeExecutor _server = new();
    private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Dispose()
    {
        _gate.TrySetResult();
        _folder.Dispose();
    }

    private string Scripts => _folder.PathOf("scripts");

    /// <summary>App start with the Jobs "Release" and "Hotfix" on one Connection. They have the same 3 Scripts and parallelism 1.</summary>
    private MainWindow Open(Connection? connection = null, string jobs = "Release,Hotfix")
    {
        foreach (var script in (string[])["a.sql", "b.sql", "c.sql"])
        {
            Directory.CreateDirectory(Scripts);
            File.WriteAllText(Path.Combine(Scripts, script), "SELECT 1");
        }

        var path = _folder.PathOf("releases.ssrw");
        using (var workspace = Workspace.Create(path))
        {
            var id = workspace.SaveConnection(connection ?? SalesUat);
            foreach (var job in jobs.Split(','))
                workspace.SaveJob(new(0, job, Scripts, id, Parallelism: 1));
        }

        var window = _folder.Start(path);
        MainOf(window).Jobs!.Executor = (connection, password) =>
        {
            _server.Open = _ => _signIn.TestAsync(connection, password);
            return _server;
        };
        Select(window, jobs.Split(',')[0]);
        return window;
    }

    private static MainViewModel MainOf(Window window) => (MainViewModel)window.DataContext!;

    private static void Select(Window window, string job)
    {
        MainOf(window).Jobs!.Selected = MainOf(window).Jobs!.Items.Single(j => j.Name == job);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The second Script and the third Script wait for the gate.</summary>
    private void HoldAfterTheFirstScript() => _folder.Executor.Run = async (script, _) =>
    {
        if (script.RelativePath != "a.sql")
            await _gate.Task;
        return Succeeded;
    };

    private static T Find<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static bool Shows(Window window, string name) =>
        window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name && c.IsEffectivelyVisible);

    private static string? Text(Window window, string name) => Find<TextBlock>(window, name).Text;

    private static void Click(Window window, string name)
    {
        var control = Find<Control>(window, name);
        Assert.True(control.IsEffectivelyVisible && control.IsEffectivelyEnabled, $"{name} is not available");
        control.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static string[] VisibleTexts(Control control) =>
        [.. control.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "")];

    /// <summary>One entry for each row of the left list: the name and the state line.</summary>
    private static string[] Rows(Window window) =>
        [.. JobRows(window).Select(row => string.Join("|", VisibleTexts(row)))];

    private static IEnumerable<ListBoxItem> JobRows(Window window) =>
        window.FindControl<ListBox>("JobList")!.GetVisualDescendants().OfType<ListBoxItem>();

    /// <summary>The state tag and the path of each row of the Script list.</summary>
    private static string[] ScriptRows(Window window) =>
    [
        .. window.FindControl<ListBox>("ScriptList")!.GetVisualDescendants().OfType<ListBoxItem>()
            .Select(row => $"{row.GetVisualDescendants().OfType<StateTag>().Single().State}|{VisibleTexts(row)[1]}"),
    ];

    /// <summary>Succeeded, Running, Failed or Interrupted, Pending, Resolved or Skipped.</summary>
    private static string Counters(Window window) => string.Join(
        " ", ((string[])["SucceededCount", "RunningCount", "FailedCount", "PendingCount", "MarkedCount"]).Select(name => Text(window, name)));

    /// <summary>The work of a Run is not on the UI thread: let the UI thread work until the condition is true.</summary>
    private static async Task Until(Func<bool> condition, string what)
    {
        var time = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(time.Elapsed < TimeSpan.FromSeconds(10), $"Not in 10 s: {what}");
            await Task.Delay(10, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>Run, the sign-in with a password, then Start Run.</summary>
    private async Task StartRunAsync(Window window)
    {
        Click(window, "RunCommand");
        await TypePasswordAsync(window);
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "the sign-in works");
        Click(window, "PreRunStart");
    }

    /// <summary>The local phase of Validate ends, then the prompt asks for the password: type it and select Connect.</summary>
    private static async Task TypePasswordAsync(Window window, string password = "s3cret")
    {
        await Until(() => Shows(window, "PromptPassword") && Find<TextBox>(window, "PromptPassword").IsFocused, "the prompt shows");
        window.KeyTextInput(password);
        Click(window, "PromptConnect");
    }

    [AvaloniaFact]
    public async Task Run_opens_the_pre_run_summary_and_Cancel_starts_nothing()
    {
        var window = Open(jobs: "Release");

        Click(window, "RunCommand");

        Assert.True(Shows(window, "DialogBackdrop"));
        Assert.Equal("Start a new Run", Text(window, "PreRunTitle"));
        Assert.Equal("Release", Text(window, "PreRunJob"));
        await Until(() => VisibleTexts(Find<Control>(window, "PreRunBox")).Contains("3"), "the Script count shows");
        Assert.Equal(
            [
                "Server", "sql-uat-02.corp.example", "Database", "SalesDb_UAT", "Login", "deploy_uat", "Script count", "3",
                "Parallelism", "1", "Order", "All in parallel", "On failure", "Stop on first failure",
            ],
            VisibleTexts(Find<Control>(window, "PreRunBox")));
        Assert.False(Shows(window, "PreRunDuplicate"));
        Assert.False(Shows(window, "PreRunConfirm"));
        await Until(() => Shows(window, "PromptPassword") && Find<TextBox>(window, "PromptPassword").IsFocused, "the prompt shows");
        Assert.Equal("Password for deploy_uat", Text(window, "PromptTitle"));
        // The Validate panel: the server phase waits for the sign-in.
        Assert.Equal("Starts after the sign-in. The server checks the syntax of each Batch.", Text(window, "ValidateSignInHint"));
        Assert.False(Find<Button>(window, "PreRunStart").IsEffectivelyEnabled);

        Click(window, "PreRunCancel");

        Assert.False(Shows(window, "DialogBackdrop"));
        Assert.Equal(["Release|No Runs"], Rows(window));
        Assert.Empty(_signIn.Calls);
        Assert.Empty(_folder.Executor.Targets);
        Assert.True(Find<Button>(window, "RunCommand").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task Start_Run_is_available_only_after_the_sign_in_works_and_the_Run_goes_to_Completed()
    {
        var window = Open(jobs: "Release");
        _signIn.Failures.Enqueue("Login failed for user 'deploy_uat'.");
        _signIn.Gate = new TaskCompletionSource();
        Assert.Equal("All in parallel · Parallelism 1 · Stop on first failure", Text(window, "JobSettings"));
        Assert.Equal("Start a new Run of this Job", ToolTip.GetTip(Find<Button>(window, "RunCommand")));

        Click(window, "RunCommand");
        await TypePasswordAsync(window, "wrong");

        // A sign-in is in progress.
        Assert.False(Find<Button>(window, "PreRunStart").IsEffectivelyEnabled);
        Assert.False(Find<TextBox>(window, "PromptPassword").IsEffectivelyEnabled);
        _signIn.Gate.SetResult();
        await Until(() => Shows(window, "PromptError"), "the failure shows");
        Assert.Equal("Login failed for user 'deploy_uat'.", Text(window, "PromptError"));
        Assert.False(Find<Button>(window, "PreRunStart").IsEffectivelyEnabled);

        Click(window, "PromptRetry");
        window.KeyTextInput("s3cret");
        Click(window, "PromptConnect");
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "the sign-in works");

        // The sign-in is the connection of the server phase of Validate. The prompt goes. No worker started.
        Assert.Equal([(SalesUat with { Id = 1 }, "wrong"), (SalesUat with { Id = 1 }, "s3cret")], _signIn.Calls);
        Assert.False(Shows(window, "PromptPassword"));
        Assert.Equal("No findings in 3 Scripts", Text(window, "ValidateTotals"));
        Assert.True(Find<Button>(window, "PreRunStart").IsFocused);
        Assert.Empty(_folder.Executor.Targets);

        Click(window, "PreRunStart");
        await Until(() => Text(window, "RunPillText") == "Succeeded", "the Run is Completed");

        Assert.False(Shows(window, "DialogBackdrop"));
        Assert.Equal([new RunTarget(1, "sql-uat-02.corp.example", "SalesDb_UAT", "deploy_uat")], _folder.Executor.Targets.Distinct());
        Assert.Contains("Completed", Find<Border>(window, "RunPill").Classes);
        Assert.False(Shows(window, "Spinner"));
        Assert.Equal("3 0 0 0 0", Counters(window));
        Assert.Matches(@"^\d\d:\d\d:\d\d$", Text(window, "Elapsed"));
        Assert.DoesNotContain("alert", Find<Control>(window, "FailedTile").Classes);
        Assert.Equal(["Succeeded|a.sql", "Succeeded|b.sql", "Succeeded|c.sql"], ScriptRows(window));
        Assert.Equal(3, window.FindControl<RunMap>("RunMap")!.States!.Count);
        Assert.Equal([$"Release|Succeeded, {DateTime.Now:d}"], Rows(window));
        Assert.DoesNotContain(JobRows(window).Single().GetVisualDescendants().OfType<Shape>(), s => s.IsEffectivelyVisible);
        Assert.True(Find<Button>(window, "RunCommand").IsEffectivelyEnabled);
        Assert.False(Shows(window, "NoRuns"));
    }

    [AvaloniaFact]
    public async Task With_Display_warning_Start_Run_is_available_only_when_the_typed_name_is_the_database_name()
    {
        var window = Open(SalesUat with { DisplayWarning = true }, jobs: "Release");

        Click(window, "RunCommand");
        await TypePasswordAsync(window);
        await Until(() => Shows(window, "ValidateTotals"), "Validate is complete");

        Assert.Equal("Type the database name to start", Text(window, "PreRunConfirmLabel"));
        var field = Find<TextBox>(window, "PreRunConfirm");
        Assert.True(field.IsEffectivelyVisible);
        Assert.NotEqual("SalesDb_UAT", field.PlaceholderText);
        Assert.False(Find<Button>(window, "PreRunStart").IsEffectivelyEnabled);
        Assert.Equal("Type the database name to start", ToolTip.GetTip(Find<Button>(window, "PreRunStart")));
        await Until(() => field.IsFocused, "the focus moves to the field");

        window.KeyTextInput("salesdb_uat"); // the case is different
        Assert.False(Find<Button>(window, "PreRunStart").IsEffectivelyEnabled);
        field.Text = "";
        window.KeyTextInput("SalesDb_UAT");
        Assert.True(Find<Button>(window, "PreRunStart").IsEffectivelyEnabled);
        Assert.Equal("Start the Run.", ToolTip.GetTip(Find<Button>(window, "PreRunStart")));

        Click(window, "PreRunStart");
        await Until(() => Text(window, "RunPillText") == "Succeeded", "the Run is Completed");
    }

    [AvaloniaFact]
    public async Task A_Validate_error_blocks_Start_Run_and_after_the_correction_a_warning_does_not_block()
    {
        var window = Open(jobs: "Release");
        File.WriteAllText(Path.Combine(Scripts, "b.sql"), "SELECT 1;\nGO;");

        Click(window, "RunCommand");
        await TypePasswordAsync(window);
        await Until(() => Shows(window, "ValidateTotals"), "Validate is complete");

        Assert.Equal("3 Scripts checked, 1 with errors. The Run cannot start.", Text(window, "ValidateTotals"));
        Assert.False(Find<Button>(window, "PreRunStart").IsEffectivelyEnabled);
        Assert.Equal(
            "Start the Run. Available when Validate is complete with no Validate error.", ToolTip.GetTip(Find<Button>(window, "PreRunStart")));

        // The user corrects the file. A warning stays.
        File.WriteAllText(Path.Combine(Scripts, "b.sql"), "SELECT '$(Name)';");
        Click(window, "ValidateAgain");
        await TypePasswordAsync(window, "again");
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "Validate passes");

        Assert.Equal("3 Scripts checked, 0 with errors.", Text(window, "ValidateTotals"));
        await Until(() => Find<Button>(window, "PreRunStart").IsFocused, "the focus moves to Start Run");
        Click(window, "PreRunStart");
        await Until(() => Text(window, "RunPillText") == "Succeeded", "the Run is Completed");
        // The Run uses the password of the sign-in that passed.
        Assert.Equal(["s3cret", "again"], _signIn.Calls.Select(call => call.Password));
    }

    [AvaloniaFact]
    public async Task At_the_minimum_window_size_the_summary_with_the_prompt_and_the_results_fits_in_the_window()
    {
        var window = Open(SalesUat with { DisplayWarning = true });
        window.Width = 960;
        window.Height = 600;
        for (var i = 0; i < 300; i++)
            File.WriteAllText(Path.Combine(Scripts, $"w{i:000}.sql"), "SELECT '$(Name)';");
        bool Fits(string name)
        {
            var control = Find<Control>(window, name);
            var top = control.TranslatePoint(default, window)!.Value.Y;
            return top >= 0 && top + control.Bounds.Height <= window.ClientSize.Height;
        }

        Click(window, "RunCommand");
        await Until(() => Shows(window, "PromptConnect"), "the prompt shows");
        Assert.True(Fits("PromptConnect") && Fits("PreRunConfirm") && Fits("PreRunStart") && Fits("PreRunTitle"));

        window.KeyTextInput("s3cret");
        Click(window, "PromptConnect");
        await Until(() => Shows(window, "ValidateResults"), "the results show");
        Assert.True(Fits("ValidateResults") && Fits("PreRunStart") && Fits("PreRunTitle"));
        Assert.InRange(Find<ListBox>(window, "ValidateResults").GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 60);
    }

    [AvaloniaFact]
    public async Task Syntax_not_checked_is_not_a_pass_and_Start_Run_stays_unavailable()
    {
        var window = Open(SalesUat with { AuthMode = AuthMode.Windows, Login = null }, jobs: "Release");
        _server.CheckSyntax = batch => Task.FromResult<IReadOnlyList<ServerError>?>(batch == "SELECT 1" ? null : []);

        Click(window, "RunCommand");
        await Until(() => Shows(window, "ValidateTotals"), "Validate is complete");

        Assert.Equal("No findings in 3 Scripts", Text(window, "ValidateTotals"));
        Assert.True(Shows(window, "SyntaxNotChecked"));
        Assert.False(Find<Button>(window, "PreRunStart").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task Rerun_failed_only_and_Resume_validate_only_the_Scripts_that_will_run()
    {
        var window = Open(SalesUat with { AuthMode = AuthMode.Windows, Login = null }, jobs: "Release");
        _folder.Executor.Run = (script, _) => Task.FromResult(
            script.RelativePath == "b.sql" ? new ScriptOutcome.Failed(50000, 16, 1, 1, 0) : Succeeded);
        Click(window, "RunCommand");
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "Validate passes");
        Click(window, "PreRunStart");
        await Until(() => Text(window, "RunPillText") == "Unfinished", "the Run is Unfinished");
        File.WriteAllText(Path.Combine(Scripts, "a.sql"), "GO;"); // Succeeded: it does not run again
        File.WriteAllText(Path.Combine(Scripts, "b.sql"), "SELECT 'b';"); // Failed
        File.WriteAllText(Path.Combine(Scripts, "c.sql"), "SELECT 'c';\nGO;"); // Pending
        while (_server.Checked.TryDequeue(out _))
        {
        }

        Click(window, "RerunFailedCommand");
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "Validate passes");

        Assert.Equal("No findings in 1 Scripts", Text(window, "ValidateTotals"));
        Assert.Equal(["SELECT 'b';"], _server.Checked.Where(batch => !batch.StartsWith("SET ", StringComparison.Ordinal)));
        Click(window, "PreRunCancel");

        Click(window, "ResumeCommand");
        await Until(() => Shows(window, "ValidateTotals"), "Validate is complete");

        Assert.Equal("2 Scripts checked, 1 with errors. The Run cannot start.", Text(window, "ValidateTotals"));
        Assert.False(Find<Button>(window, "PreRunStart").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task The_status_line_of_Validate_clears_when_a_Run_starts()
    {
        var window = Open(SalesUat with { AuthMode = AuthMode.Windows, Login = null }, jobs: "Release");
        Click(window, "RunCommand");
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "Validate passes");
        Click(window, "PreRunCancel");
        Assert.True(Shows(window, "ValidateStatus")); // the check of the summary is the last result

        Click(window, "RunCommand");
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "Validate passes");
        Click(window, "PreRunStart");
        await Until(() => Text(window, "RunPillText") == "Succeeded", "the Run is Completed");

        Assert.False(Shows(window, "ValidateStatus"));
    }

    [AvaloniaFact]
    public async Task A_Run_with_a_failed_Script_goes_to_Unfinished_and_no_sign_in_section_shows_without_a_prompt()
    {
        var window = Open(SalesUat with { AuthMode = AuthMode.Windows, Login = null }, jobs: "Release");
        _folder.Executor.Run = (script, _) => Task.FromResult(
            script.RelativePath == "b.sql" ? new ScriptOutcome.Failed(50000, 16, 1, 1, 0) : Succeeded);

        Click(window, "RunCommand");
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "the sign-in works");
        Assert.False(Shows(window, "PromptPassword"));
        Assert.Equal([(SalesUat with { Id = 1, AuthMode = AuthMode.Windows, Login = null }, null)], _signIn.Calls);
        Click(window, "PreRunStart");
        await Until(() => Text(window, "RunPillText") == "Unfinished", "the Run is Unfinished");

        Assert.Contains("Unfinished", Find<Border>(window, "RunPill").Classes);
        Assert.Equal("1 0 1 1 0", Counters(window));
        Assert.Contains("alert", Find<Control>(window, "FailedTile").Classes);
        // The Run ended with failures: the filter shows them.
        Assert.Equal(["Failed|b.sql"], ScriptRows(window));
        Click(window, "ShowAllScripts");
        Assert.Equal(["Succeeded|a.sql", "Failed|b.sql", "Pending|c.sql"], ScriptRows(window));
        Assert.Equal(["Release|Unfinished: 1 failed, 1 pending"], Rows(window));
        // The red dot shows, the spinner does not.
        Assert.Equal(["FailureDot"], JobRows(window).Single().GetVisualDescendants().OfType<Shape>().Where(s => s.IsEffectivelyVisible).Select(s => s.Name));
        Assert.True(Find<Button>(window, "RunCommand").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task Rerun_failed_only_then_Resume_continue_an_Unfinished_Run_with_its_stored_Script_list()
    {
        var window = Open(SalesUat with { AuthMode = AuthMode.Windows, Login = null }, jobs: "Release");
        Assert.False(Shows(window, "ResumeCommand"));
        Assert.False(Shows(window, "RerunFailedCommand"));
        _folder.Executor.Run = (script, _) => Task.FromResult(
            script.RelativePath == "b.sql" ? new ScriptOutcome.Failed(50000, 16, 1, 1, 0) : Succeeded);
        Click(window, "RunCommand");
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "the sign-in works");
        Click(window, "PreRunStart");
        await Until(() => Text(window, "RunPillText") == "Unfinished", "the Run is Unfinished");
        var createdAt = (await MainOf(window).Engine!.WorkspaceAsync(w => w.LatestRuns())).Single().CreatedAt;
        var started = DateTimeOffset.FromUnixTimeMilliseconds(createdAt).LocalDateTime.ToString("d MMM, HH:mm", CultureInfo.CurrentCulture);

        // A new Run warns and does not block.
        Click(window, "RunCommand");
        Assert.Equal("Start a new Run", Text(window, "PreRunTitle"));
        Assert.Equal($"The Run from {started} is Unfinished. After this start you cannot Resume it.", Text(window, "PreRunUnfinished"));
        Click(window, "PreRunCancel");

        _folder.Executor.Run = (_, _) => Task.FromResult(Succeeded);
        while (_folder.Executor.Started.TryDequeue(out _))
        {
        }

        Click(window, "RerunFailedCommand");
        Assert.Equal("Rerun failed Scripts only", Text(window, "PreRunTitle"));
        Assert.Contains("1 to run, of 3", VisibleTexts(Find<Control>(window, "PreRunBox")));
        Assert.False(Shows(window, "PreRunUnfinished"));
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "the sign-in works");
        Click(window, "PreRunStart");
        await Until(() => Text(window, "RunPillText") == "Unfinished" && !Shows(window, "Spinner"), "the Run is Unfinished again");

        Assert.Equal(["b.sql"], _folder.Executor.Started);
        Click(window, "ShowAllScripts"); // the filter of the first Run end is still on
        Assert.Equal(["Succeeded|a.sql", "Succeeded|b.sql", "Pending|c.sql"], ScriptRows(window));
        Assert.False(Find<Button>(window, "RerunFailedCommand").IsEffectivelyEnabled);

        File.WriteAllText(Path.Combine(Scripts, "d.sql"), "SELECT 1");
        Click(window, "ResumeCommand");
        Assert.Equal($"Resume the Run from {started}", Text(window, "PreRunTitle"));
        Assert.Contains("1 to run, of 3", VisibleTexts(Find<Control>(window, "PreRunBox")));
        await Until(() => Shows(window, "PreRunAdded"), "the line for the added file shows");
        Assert.Equal("1 file was added after this Run started. It does not run in this Run.", Text(window, "PreRunAdded"));
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "the sign-in works");
        Click(window, "PreRunStart");
        await Until(() => Text(window, "RunPillText") == "Succeeded", "the Run is Completed");

        Assert.Equal(["b.sql", "c.sql"], _folder.Executor.Started);
        Assert.Equal(["Succeeded|a.sql", "Succeeded|b.sql", "Succeeded|c.sql"], ScriptRows(window));
        Assert.Equal("3 0 0 0 0", Counters(window));
        Assert.False(Shows(window, "ResumeCommand"));
        Assert.False(Shows(window, "RerunFailedCommand"));
    }

    [AvaloniaFact]
    public async Task Resume_of_a_Run_that_last_ran_on_a_different_machine_asks_each_time_then_records_this_machine()
    {
        var window = Open(SalesUat with { AuthMode = AuthMode.Windows, Login = null }, jobs: "Release");
        _folder.Executor.Run = (script, _) => Task.FromResult(
            script.RelativePath == "b.sql" ? new ScriptOutcome.Failed(50000, 16, 1, 1, 0) : Succeeded);
        Click(window, "RunCommand");
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "the sign-in works");
        Click(window, "PreRunStart");
        await Until(() => Text(window, "RunPillText") == "Unfinished", "the Run is Unfinished");
        var engine = MainOf(window).Engine!;
        await engine.WorkspaceAsync(w => SqlOf(w, "UPDATE run SET machine_name = 'BUILD-07'"));
        _folder.Executor.Run = (_, _) => Task.FromResult(Succeeded);
        var message = $"This Run last ran on BUILD-07. This computer is {Environment.MachineName}. Make sure that SQL Script Runner "
            + "does not still run this Run on BUILD-07. Scripts that were running there are now Interrupted and will start again "
            + "from their first Batch.";

        // Cancel ends the Resume: no pre-run summary.
        Click(window, "ResumeCommand");
        Assert.Contains(message, VisibleTexts(Find<Control>(window, "Dialog")));
        Assert.Equal(["Cancel", "Resume"], DialogButtons(window).Select(b => b.Content));
        ClickDialogButton(window, "Cancel");
        Assert.False(Shows(window, "DialogBackdrop"));

        // Each time: the dialog shows again, also for rerun-failed-only.
        Click(window, "RerunFailedCommand");
        Assert.Contains(message, VisibleTexts(Find<Control>(window, "Dialog")));
        ClickDialogButton(window, "Resume");
        Assert.Equal("Rerun failed Scripts only", Text(window, "PreRunTitle"));
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "the sign-in works");
        Click(window, "PreRunStart");
        await Until(() => Text(window, "RunPillText") == "Unfinished" && !Shows(window, "Spinner"), "the Run is Unfinished again");

        Assert.Equal(Environment.MachineName, await engine.WorkspaceAsync(w => SqlOf(w, "SELECT machine_name FROM run")));
        // The Run last ran on this machine: Resume opens the pre-run summary directly.
        Click(window, "ResumeCommand");
        Assert.StartsWith("Resume the Run from", Text(window, "PreRunTitle"));
    }

    private static string? SqlOf(Workspace workspace, string sql)
    {
        using var command = workspace.Connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar() as string;
    }

    private static Button[] DialogButtons(Window window) =>
        [.. Find<Control>(window, "Dialog").GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)];

    private static void ClickDialogButton(Window window, string text)
    {
        var button = DialogButtons(window).Single(b => Equals(b.Content, text));
        var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task The_Run_view_and_the_left_list_show_an_Active_Run_and_a_second_Job_runs_at_the_same_time()
    {
        var window = Open();
        HoldAfterTheFirstScript();

        await StartRunAsync(window);
        await Until(() => Rows(window).Contains("Release|Running 1 / 3"), "the first Script is done");

        Assert.Equal("Running", Text(window, "RunPillText"));
        Assert.Contains("Running", Find<Border>(window, "RunPill").Classes);
        Assert.True(Shows(window, "Spinner"));
        Assert.Equal("1 1 0 1 0", Counters(window));
        Assert.Equal(["Succeeded|a.sql", "Running|b.sql", "Pending|c.sql"], ScriptRows(window));
        var row = JobRows(window).Single(r => VisibleTexts(r)[0] == "Release");
        Assert.Equal(["RowSpinner"], row.GetVisualDescendants().OfType<Shape>().Where(s => s.IsEffectivelyVisible).Select(s => s.Name));
        Assert.Same(window.FindResource(window.ActualThemeVariant, "Quiet"), row.GetVisualDescendants().OfType<Arc>().Single().Stroke);
        var run = Find<Button>(window, "RunCommand");
        Assert.False(run.IsEffectivelyEnabled);
        Assert.Equal("This Job has an Active Run", ToolTip.GetTip(run));

        // The second Job has the same script folder and Connection.
        Select(window, "Hotfix");
        Assert.True(Shows(window, "NoRuns"));
        Click(window, "RunCommand");
        Assert.Equal("Duplicate Job: \"Release\" has the same script folder and Connection.", Text(window, "PreRunDuplicate"));
        Click(window, "PreRunCancel");
        await StartRunAsync(window);
        await Until(() => Rows(window).SequenceEqual(["Hotfix|Running 1 / 3", "Release|Running 1 / 3"]), "the two Jobs run");
        Assert.Equal("1 1 0 1 0", Counters(window));

        _gate.SetResult();
        await Until(
            () => Rows(window).SequenceEqual([$"Hotfix|Succeeded, {DateTime.Now:d}", $"Release|Succeeded, {DateTime.Now:d}"]),
            "the two Runs are Completed");
        Assert.Equal("Succeeded", Text(window, "RunPillText"));
        Select(window, "Release");
        Assert.Equal("3 0 0 0 0", Counters(window));
        Assert.Equal(["Succeeded|a.sql", "Succeeded|b.sql", "Succeeded|c.sql"], ScriptRows(window));
    }

    [AvaloniaFact]
    public async Task A_Script_in_a_deadlock_retry_shows_retry_1_of_2_and_stays_running()
    {
        var window = Open(jobs: "Release");
        var attempts = 0;
        _folder.Executor.Run = async (script, _) =>
        {
            if (script.RelativePath != "a.sql")
                return Succeeded;
            if (Interlocked.Increment(ref attempts) == 1)
                return new ScriptOutcome.Failed(1205, 13, 1, 1, 1);
            await _gate.Task;
            return Succeeded;
        };

        await StartRunAsync(window);
        await Until(() => ScriptRowTexts(window).Contains("a.sql|retry 1 of 2"), "the retry shows");

        Assert.Equal(["Running|a.sql", "Pending|b.sql", "Pending|c.sql"], ScriptRows(window));
        Assert.Equal("0 1 0 2 0", Counters(window));

        _gate.SetResult();
        await Until(() => Rows(window).Contains($"Release|Succeeded, {DateTime.Now:d}"), "the Run is Completed");
        Assert.DoesNotContain(ScriptRowTexts(window), text => text.Contains("retry", StringComparison.Ordinal));
    }

    /// <summary>The path and the retry text of each row of the Script list.</summary>
    private static string[] ScriptRowTexts(Window window) =>
    [
        .. window.FindControl<ListBox>("ScriptList")!.GetVisualDescendants().OfType<ListBoxItem>().Select(row =>
            $"{VisibleTexts(row)[1]}|{row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "ScriptRetry").Text}"),
    ];

    [AvaloniaFact]
    public async Task The_counters_filter_the_Script_list_as_a_live_view()
    {
        var window = Open(jobs: "Release");
        HoldAfterTheFirstScript();
        await StartRunAsync(window);
        await Until(() => Rows(window).Contains("Release|Running 1 / 3"), "the first Script is done");
        Assert.Equal("All Scripts", Text(window, "ListHeading"));
        Assert.False(Shows(window, "ShowAllScripts"));
        Assert.False(Find<ToggleButton>(window, "ElapsedTile").IsEffectivelyEnabled);

        Click(window, "RunningTile");
        Assert.Equal(["Running|b.sql"], ScriptRows(window));
        Assert.Equal("Running, 1 of 3", Text(window, "ListHeading"));

        Click(window, "SucceededTile");
        Assert.Equal(["Succeeded|a.sql", "Running|b.sql"], ScriptRows(window));
        Assert.Equal("Succeeded + Running, 2 of 3", Text(window, "ListHeading"));

        // A click on a counter that is on removes only that counter.
        Click(window, "RunningTile");
        Click(window, "PendingTile");
        Assert.Equal(["Succeeded|a.sql", "Pending|c.sql"], ScriptRows(window));
        Assert.Equal("Succeeded + Pending, 2 of 3", Text(window, "ListHeading"));
        Assert.Equal([true, false, false, true, false], TileStates(window));

        // b.sql enters the list. c.sql leaves when it runs and enters again when it succeeds.
        _gate.SetResult();
        await Until(() => Text(window, "RunPillText") == "Succeeded", "the Run is Completed");
        Assert.Equal(["Succeeded|a.sql", "Succeeded|b.sql", "Succeeded|c.sql"], ScriptRows(window));
        Assert.Equal("Succeeded + Pending, 3 of 3", Text(window, "ListHeading"));

        Click(window, "ShowAllScripts");
        Assert.Equal("All Scripts", Text(window, "ListHeading"));
        Assert.Equal([false, false, false, false, false], TileStates(window));
        Assert.False(Shows(window, "ShowAllScripts"));
    }

    [AvaloniaFact]
    public async Task When_a_Run_ends_with_failures_Failed_or_Interrupted_is_the_only_counter_that_is_on()
    {
        var window = Open(SalesUat with { AuthMode = AuthMode.Windows, Login = null }, jobs: "Release");
        _folder.Executor.Run = async (script, _) =>
        {
            if (script.RelativePath == "a.sql")
                return Succeeded;
            await _gate.Task;
            return new ScriptOutcome.Failed(50000, 16, 1, 1, 0);
        };
        Click(window, "RunCommand");
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "the sign-in works");
        Click(window, "PreRunStart");
        await Until(() => Rows(window).Contains("Release|Running 1 / 3"), "the first Script is done");
        Click(window, "SucceededTile");
        Click(window, "PendingTile");

        _gate.SetResult();
        await Until(() => Text(window, "RunPillText") == "Unfinished", "the Run is Unfinished");

        Assert.Equal([false, false, true, false, false], TileStates(window));
        Assert.Equal(["Failed|b.sql"], ScriptRows(window));
        Assert.Equal("Failed or Interrupted, 1 of 3", Text(window, "ListHeading"));
    }

    /// <summary>Succeeded, Running, Failed or Interrupted, Pending, Resolved or Skipped: on or off.</summary>
    private static bool[] TileStates(Window window) =>
    [
        .. ((string[])["SucceededTile", "RunningTile", "FailedTile", "PendingTile", "MarkedTile"])
            .Select(name => Find<ToggleButton>(window, name).IsChecked == true),
    ];

    [AvaloniaFact]
    public async Task A_Job_with_an_Active_Run_and_its_Connection_are_read_only()
    {
        var window = Open(jobs: "Release");
        HoldAfterTheFirstScript();
        await StartRunAsync(window);
        await Until(() => Rows(window).Contains("Release|Running 1 / 3"), "the first Script is done");

        Click(window, "EditJobCommand");

        Assert.Equal("Read-only: this Job has an Active Run", Text(window, "JobReadOnly"));
        Assert.False(Find<TextBox>(window, "JobName").IsEffectivelyEnabled);
        Assert.False(Find<ComboBox>(window, "JobFallbackEncoding").IsEffectivelyEnabled);
        var delete = Find<Button>(window, "DeleteJobCommand");
        Assert.False(delete.IsEffectivelyEnabled);
        Assert.Equal("Read-only: this Job has an Active Run", ToolTip.GetTip(delete));

        window.FindControl<RadioButton>("ConnectionsTab")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Read-only: used by an Active Run of Release", Text(window, "ConnectionReadOnly"));
        Assert.False(Find<TextBox>(window, "ConnectionServer").IsEffectivelyEnabled);
        Assert.False(Find<CheckBox>(window, "TrustServerCertificate").IsEffectivelyEnabled);
        Assert.Equal("Read-only: used by an Active Run of Release", ToolTip.GetTip(Find<Button>(window, "DeleteCommand")));
        Assert.Equal(["Jobs that use this Connection", "Release", "Running 1 / 3"], VisibleTexts(Find<Control>(window, "UsingJobs")));

        _gate.SetResult();
        await Until(() => !Shows(window, "ConnectionReadOnly"), "the Run ends");

        Assert.True(Find<TextBox>(window, "ConnectionServer").IsEffectivelyEnabled);
        Assert.Equal("Used by 1 Job", ToolTip.GetTip(Find<Button>(window, "DeleteCommand")));
        window.FindControl<RadioButton>("JobsTab")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.False(Shows(window, "JobReadOnly"));
        Assert.True(Find<TextBox>(window, "JobName").IsEffectivelyEnabled);
        Assert.True(Find<Button>(window, "DeleteJobCommand").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task A_saved_password_needs_no_prompt_and_Cancel_of_the_prompt_leaves_the_syntax_not_checked()
    {
        var window = Open(jobs: "Release");

        Click(window, "RunCommand");
        await Until(() => Shows(window, "PromptCancel"), "the prompt shows");
        Click(window, "PromptCancel");
        await Until(() => Shows(window, "SyntaxNotChecked"), "the local results show");
        Assert.Equal("No connection: the sign-in was cancelled.", Text(window, "ValidateMessage"));
        Assert.False(Find<Button>(window, "PreRunStart").IsEffectivelyEnabled);
        Click(window, "PreRunCancel");
        Assert.False(Shows(window, "DialogBackdrop"));

        var main = MainOf(window);
        await main.Keystore.SaveAsync(main.Workspace!.KeystoreKey(1), "s3cret");
        await main.Engine!.WorkspaceAsync(workspace =>
        {
            workspace.SetUseKeystore(1, true);
            return true;
        });
        Click(window, "RunCommand");
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "the sign-in works");

        Assert.False(Shows(window, "PromptPassword"));
        Assert.Equal([(SalesUat with { Id = 1 }, "s3cret")], _signIn.Calls);
        Click(window, "PreRunCancel");
        Assert.Equal(["Release|No Runs"], Rows(window));
    }

    [AvaloniaFact]
    public async Task A_Run_that_cannot_start_gives_a_dialog_and_the_Job_has_no_Active_Run()
    {
        var window = Open(jobs: "Release");

        Click(window, "RunCommand");
        await TypePasswordAsync(window);
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "Validate passes");
        // The folder goes after Validate: the start reads it again.
        Directory.Delete(Scripts, recursive: true);
        Click(window, "PreRunStart");
        await Until(() => Shows(window, "DialogBackdrop"), "the dialog shows");

        Assert.Equal(
            ["The Run did not start", $"Script folder not found: {Scripts}", "Close"],
            VisibleTexts(window.FindControl<Control>("Dialog")!));
        Assert.Equal(["Release|No Runs"], Rows(window));
        Assert.Empty(_folder.Executor.Targets);
    }

    [AvaloniaFact]
    public void A_long_Job_name_is_cut_and_the_rows_above_the_Run_keep_their_height()
    {
        var window = Open(jobs: new string('W', 300));

        var title = window.FindControl<TextBlock>("JobTitle")!;
        var edit = window.FindControl<Button>("EditJobCommand")!;
        var settings = window.FindControl<TextBlock>("JobSettings")!;

        Assert.Equal(TextTrimming.CharacterEllipsis, title.TextTrimming);
        Assert.Equal(34, ((Control)title.Parent!.Parent!).Bounds.Height);
        Assert.True(title.TranslatePoint(new Point(title.Bounds.Width, 0), window)!.Value.X <= edit.TranslatePoint(default, window)!.Value.X);
        Assert.True(edit.TranslatePoint(new Point(edit.Bounds.Width, 0), window)!.Value.X <= window.ClientSize.Width);
        Assert.Equal(32, ((Control)window.FindControl<Button>("RunCommand")!.Parent!).Bounds.Height);
        Assert.Equal(18, settings.Bounds.Height);
        Assert.Equal(TextTrimming.CharacterEllipsis, settings.TextTrimming);
    }

    [AvaloniaFact]
    public async Task The_Run_selector_shows_an_older_Run_view_only_and_the_view_goes_back_to_the_newest()
    {
        var window = Open(SalesUat with { AuthMode = AuthMode.Windows, Login = null }, jobs: "Release");
        Assert.False(Shows(window, "RunSelector"));
        _folder.Executor.Run = (script, _) => Task.FromResult(
            script.RelativePath == "b.sql" ? new ScriptOutcome.Failed(50000, 16, 1, 1, 0) : Succeeded);
        Click(window, "RunCommand");
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "the sign-in works");
        Click(window, "PreRunStart");
        await Until(() => Text(window, "RunPillText") == "Unfinished", "the first Run is Unfinished");
        var main = MainOf(window);
        await main.Engine!.WorkspaceAsync(w =>
        {
            using var command = w.Connection.CreateCommand();
            command.CommandText = "UPDATE run SET machine_name = 'OTHER-PC'";
            return command.ExecuteNonQuery();
        });
        _folder.Executor.Run = (_, _) => Task.FromResult(Succeeded);
        Click(window, "RunCommand");
        await Until(() => Find<Button>(window, "PreRunStart").IsEffectivelyEnabled, "the sign-in works");
        Click(window, "PreRunStart");
        await Until(() => Text(window, "RunPillText") == "Succeeded", "the second Run is Completed");
        var starts = (await main.Engine.WorkspaceAsync(w => w.Runs(1)))
            .Select(run => DateTimeOffset.FromUnixTimeMilliseconds(run.CreatedAt).LocalDateTime.ToString("d MMM, HH:mm", CultureInfo.CurrentCulture))
            .ToArray();
        var newest = $"Release|Succeeded, {DateTime.Now:d}";

        // The selector shows the Run in view. Its list has each Run, newest first. Only the other machine shows.
        var selector = Find<ComboBox>(window, "RunSelector");
        Assert.True(selector.IsEffectivelyEnabled);
        Assert.Equal($"Run: {starts[0]}", Text(window, "RunSelectorText"));
        selector.IsDropDownOpen = true;
        Dispatcher.UIThread.RunJobs();
        var items = Enumerable.Range(0, 2).Select(i => VisibleTexts(selector.ContainerFromIndex(i)!)).ToArray();
        Assert.Equal([starts[0], "Succeeded", "0 of 3 failed or Interrupted"], items[0][..3]);
        Assert.Equal([starts[1], "Unfinished", "1 of 3 failed or Interrupted"], items[1][..3]);
        Assert.Matches(@"^\d\d:\d\d:\d\d$", items[0][3]);
        Assert.Equal(4, items[0].Length);
        Assert.Equal("OTHER-PC", items[1][4]);

        // An older Run is view-only. The left list does not change.
        selector.SelectedIndex = 1;
        selector.IsDropDownOpen = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal($"Run: {starts[1]}", Text(window, "RunSelectorText"));
        Assert.Equal("Unfinished", Text(window, "RunPillText"));
        Assert.Equal("Older Run", Text(window, "OlderRun"));
        Assert.True(Shows(window, "GoToNewest"));
        Assert.Equal("1 0 1 1 0", Counters(window));
        Assert.Equal(["Succeeded|a.sql", "Failed|b.sql", "Pending|c.sql"], ScriptRows(window));
        Assert.Equal([newest], Rows(window));
        foreach (var name in (string[])["ValidateCommand", "RunCommand", "ResumeCommand", "RerunFailedCommand", "StopCommand", "ForceStopCommand"])
        {
            var button = Find<Button>(window, name);
            Assert.True(button.IsEffectivelyVisible, name);
            Assert.False(button.IsEffectivelyEnabled, name);
            Assert.Equal("Only the latest Run of a Job can change. Select Go to newest.", ToolTip.GetTip(button));
        }

        Assert.True(selector.IsEffectivelyEnabled);
        Assert.True(Find<Button>(window, "EditJobCommand").IsEffectivelyEnabled);

        Click(window, "GoToNewest");
        Assert.False(Shows(window, "OlderRun"));
        Assert.Equal($"Run: {starts[0]}", Text(window, "RunSelectorText"));
        Assert.Equal("3 0 0 0 0", Counters(window));
        Assert.True(Find<Button>(window, "RunCommand").IsEffectivelyEnabled);
        Assert.Equal("Let the Scripts in flight finish. Start nothing new.", ToolTip.GetTip(Find<Button>(window, "StopCommand")));

        // A click on the Job in the left list goes back to the newest Run.
        selector.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.True(Shows(window, "OlderRun"));
        var job = JobRows(window).Single();
        var at = job.TranslatePoint(new Point(job.Bounds.Width / 2, job.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.False(Shows(window, "OlderRun"));
        Assert.Equal("Succeeded", Text(window, "RunPillText"));

        // An Active Run that starts for the Job goes back to it.
        selector.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        HoldAfterTheFirstScript();
        _ = main.Jobs!.StartRunAsync(main.Jobs.Selected!, password: null);
        await Until(() => Text(window, "RunPillText") == "Running", "the Active Run shows");
        Assert.False(Shows(window, "OlderRun"));
        Assert.Equal([3, 3], new[] { main.Jobs.Rows.Single().Total, main.Jobs.SelectedRow!.Total });
        Assert.Same(main.Jobs.Rows.Single(), main.Jobs.SelectedRow);
    }

    private sealed class FakeSignIn : ISignIn
    {
        public List<(Connection Connection, string? Password)> Calls { get; } = [];

        /// <summary>One entry for each call, in order. No entry: the call succeeds.</summary>
        public Queue<string> Failures { get; } = new();

        /// <summary>When set, each call waits for it.</summary>
        public TaskCompletionSource? Gate { get; set; }

        public async Task TestAsync(Connection connection, string? password)
        {
            lock (Calls)
                Calls.Add((connection, password));
            if (Gate is { } gate)
                await gate.Task;
            if (Failures.TryDequeue(out var failure))
                throw new InvalidOperationException(failure);
        }

        public Task<IReadOnlyList<string>> DatabasesAsync(Connection connection, string? password) => throw new NotSupportedException();
    }
}

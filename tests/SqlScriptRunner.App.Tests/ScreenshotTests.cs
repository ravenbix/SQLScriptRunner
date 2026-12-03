using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.App.Tests;

/// <summary>
/// Renders each screen with fake data to a PNG in artifacts/screenshots, for a person to check against VERDICT.md.
/// Later tickets add their screens here.
/// </summary>
public sealed class ScreenshotTests : IDisposable
{
    private readonly Screens screens = new();

    public void Dispose()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
        screens.Dispose();
    }

    /// <summary>Three Jobs: one never executed, one that succeeded, and the selected one with a failed Script.</summary>
    private async Task<MainViewModel> FakeJobs()
    {
        var runner = screens.Runner;
        screens.Target.ServerName = _ => "SQL01";
        screens.Target.BatchError = sql => sql.Contains("dbo.missing") ? "Invalid object name 'dbo.missing'." : null;
        var test = runner.AddConnection("SQL01 test", "sql01.corp.local", "deploy_svc", "Sales");
        var docker = runner.AddConnection("Local Docker", "localhost,1433", "sa", "Sales_Dev", trustServerCertificate: true);
        var hotfix = runner.AddJob("Hotfix 43.2", docker.Id, "Sales_Dev", screens.Folder("hotfix", ("fix.sql", "update dbo.orders set x = 1")));
        await runner.Start(hotfix.Id, new FakePassPrompts()).Completion;
        var release = runner.AddJob("Release 44", test.Id, "Sales", screens.Folder("release-44",
            ("01_Tables/customers.sql", "create table dbo.customers (id int)"),
            ("01_Tables/orders.sql", "create table dbo.orders (id int)"),
            ("02_Views/v_orders.sql", "create view dbo.v_orders as select * from dbo.missing"),
            ("03_Procs/p_report.sql", "create procedure dbo.p_report as select 1")));
        await runner.Start(release.Id, new FakePassPrompts()).Completion;
        runner.AddJob("Nightly maintenance", test.Id, "Sales", screens.Folder("nightly"));
        runner.AddJob("Reporting views", test.Id, "Reporting", Path.Combine(screens.Folder("moved"), "reporting"));
        var viewModel = new MainViewModel(runner) { JobTab = MainViewModel.ExecutionTab };
        viewModel.SelectedJob = viewModel.Jobs.Single(j => j.Name == "Release 44");
        return viewModel;
    }

    /// <summary>The visible unsaved dot uses the Dirty token: signal colours mean status only.</summary>
    private static void AssertUnsavedDotIsDirty(Window window)
    {
        var dot = window.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>()
            .Single(e => e.IsEffectivelyVisible && ToolTip.GetTip(e) as string == "Unsaved changes");
        Assert.True(window.TryFindResource("Dirty", window.ActualThemeVariant, out var dirty));
        Assert.Same(dirty, dot.Fill);
    }

    [AvaloniaFact]
    public async Task Main_window_light()
    {
        var window = screens.MainWindow(await FakeJobs());

        Assert.True(File.Exists(Screens.Png(window, "main-window")));
    }

    [AvaloniaFact]
    public async Task Crash_recovery_warning_under_the_header_until_it_is_dismissed()
    {
        await FakeJobs();
        var runner = screens.Runner;
        runner.SaveGlobalDefaults(runner.GlobalDefaults() with { Threads = 1 });
        var crashed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        screens.Target.WhileRunning = _ =>
        {
            crashed.TrySetResult();
            return new TaskCompletionSource().Task; // the app "crashes" while the first Script runs
        };
        var job = runner.AddJob("Index rebuild", runner.Connections()[0].Id, "Sales", screens.Folder("rebuild",
            ("01_drop.sql", "drop index ix on dbo.orders"), ("02_rebuild.sql", "alter index all on dbo.orders rebuild"),
            ("03_stats.sql", "update statistics dbo.orders")));
        _ = runner.Start(job.Id, new FakePassPrompts()).Completion;
        await crashed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var warning = runner.RecoverInterrupted(); // at startup, before the window opens
        var viewModel = new MainViewModel(runner) { JobTab = MainViewModel.ExecutionTab, CrashWarning = warning };
        var window = screens.MainWindow(viewModel);
        var band = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "CrashBand");

        Assert.True(band.IsVisible);
        Assert.True(File.Exists(Screens.Png(window, "crash-warning")));
        viewModel.DismissCrashWarningCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(band.IsVisible);
    }

    [AvaloniaFact]
    public async Task Setup_tab_with_unsaved_changes()
    {
        var viewModel = await FakeJobs();
        viewModel.JobTab = MainViewModel.SetupTab;
        var window = screens.MainWindow(viewModel);
        viewModel.SelectedJob!.SetupPattern = "0*.sql";

        Assert.True(File.Exists(Screens.Png(window, "setup-unsaved")));
        AssertUnsavedDotIsDirty(window);
        viewModel.SelectedJob.DiscardCommand.Execute(null); // so the window closes without the question
    }

    [AvaloniaFact]
    public async Task No_save_bar_shows_a_dot_when_all_changes_are_saved()
    {
        var viewModel = await FakeJobs();
        viewModel.JobTab = MainViewModel.SetupTab;
        var window = screens.MainWindow(viewModel);
        IEnumerable<Avalonia.Controls.Shapes.Ellipse> SaveBarDots() => window.GetVisualDescendants().OfType<Border>()
            .Where(b => b.Classes.Contains("savebar") && b.IsEffectivelyVisible)
            .SelectMany(b => b.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>()).Where(e => e.IsEffectivelyVisible);

        Assert.Empty(SaveBarDots());
        Assert.True(File.Exists(Screens.Png(window, "setup-saved")));
        await viewModel.GoCommand.ExecuteAsync(Section.Connections);
        viewModel.SelectedConnection = viewModel.ConnectionItems.First();
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(SaveBarDots());
        await viewModel.GoCommand.ExecuteAsync(Section.Settings);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(SaveBarDots());
    }

    [AvaloniaFact]
    public async Task History_with_no_Execution_selected_shows_a_prompt_at_1280_by_600()
    {
        var viewModel = await FakeJobs();
        viewModel.JobTab = MainViewModel.HistoryTab;
        var window = screens.MainWindow(viewModel);
        window.Height = 600;
        viewModel.SelectedJob!.SelectedHistory = null;
        Dispatcher.UIThread.RunJobs();

        var prompt = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Select an Execution to see its Passes.");
        Assert.True(prompt.IsEffectivelyVisible);
        Assert.Contains("muted", prompt.Classes);
        Assert.True(File.Exists(Screens.Png(window, "history-no-selection")));
        viewModel.SelectedJob.SelectedHistory = viewModel.SelectedJob.History[0];
        Dispatcher.UIThread.RunJobs();
        Assert.False(prompt.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task The_Validate_help_text_wraps_inside_the_window_at_1280_px()
    {
        var viewModel = await FakeJobs();
        viewModel.JobTab = MainViewModel.ValidateTab;
        var window = screens.MainWindow(viewModel);
        Assert.Equal(1280, window.Width);

        var help = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text?.StartsWith("Checks the Connection") == true);
        var right = help.TranslatePoint(new Point(help.Bounds.Width, 0), window)!.Value.X;
        Assert.True(right <= window.Bounds.Width, $"The help text ends at {right:0} px, outside the window.");
        Assert.True(help.TextLayout.TextLines.Count > 1, "The help text is on one line.");
        Assert.True(File.Exists(Screens.Png(window, "validate-help-wraps")));
    }

    [AvaloniaFact]
    public async Task Setup_tab_with_the_script_list_and_an_exclusion()
    {
        var viewModel = await FakeJobs();
        viewModel.JobTab = MainViewModel.SetupTab;
        var window = screens.MainWindow(viewModel);
        viewModel.SelectedJob!.SetupFiles[2].IsIncluded = false;

        Assert.True(File.Exists(Screens.Png(window, "setup-script-list")));
        viewModel.SelectedJob.DiscardCommand.Execute(null);
    }

    [AvaloniaFact]
    public async Task Setup_tab_with_a_folder_pattern_and_subfolders_off()
    {
        var viewModel = await FakeJobs();
        viewModel.JobTab = MainViewModel.SetupTab;
        var window = screens.MainWindow(viewModel);
        (viewModel.SelectedJob!.SetupPattern, viewModel.SelectedJob.SetupIncludeSubfolders) = ("02_Views/*.sql", false);

        Assert.True(viewModel.SelectedJob.PatternNamesFolder);
        Assert.True(File.Exists(Screens.Png(window, "setup-pattern-names-folder")));
        viewModel.SelectedJob.DiscardCommand.Execute(null);
    }

    [AvaloniaFact]
    public async Task Setup_tab_with_the_folder_not_found()
    {
        var viewModel = await FakeJobs();
        viewModel.JobTab = MainViewModel.SetupTab;
        viewModel.SelectedJob = viewModel.Jobs.Single(j => j.Name == "Reporting views");
        var window = screens.MainWindow(viewModel);

        Assert.True(File.Exists(Screens.Png(window, "setup-folder-not-found")));
    }

    [AvaloniaFact]
    public async Task Job_list_marks_a_job_with_an_error_to_review_while_another_job_is_selected()
    {
        var viewModel = await FakeJobs();
        viewModel.SelectedJob = viewModel.Jobs.Single(j => j.Name == "Hotfix 43.2");
        var window = screens.MainWindow(viewModel);

        Assert.True(viewModel.Jobs.Single(j => j.Name == "Release 44").HasError);
        Assert.True(File.Exists(Screens.Png(window, "job-list-error-to-review")));
    }

    [AvaloniaFact]
    public async Task Job_list_search()
    {
        var viewModel = await FakeJobs();
        viewModel.JobTab = MainViewModel.SetupTab;
        var window = screens.MainWindow(viewModel);
        viewModel.JobSearch = "sales";

        Assert.True(File.Exists(Screens.Png(window, "job-list-search")));
    }

    [AvaloniaFact]
    public void Delete_job_dialog()
    {
        var dialog = screens.Show(new ConfirmDialog(Confirmation.Delete("Delete the Job 'Release 44' and all of its Execution history? This cannot be undone.")));

        Assert.True(File.Exists(Screens.Png(dialog, "dialog-delete-job")));
    }

    [AvaloniaFact]
    public void Unsaved_changes_dialog()
    {
        var dialog = screens.Show(new UnsavedDialog());

        Assert.True(File.Exists(Screens.Png(dialog, "dialog-unsaved-changes")));
    }

    [AvaloniaFact]
    public async Task Main_window_dark()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        var window = screens.MainWindow(await FakeJobs());

        Assert.True(File.Exists(Screens.Png(window, "main-window-dark")));
    }

    [AvaloniaFact]
    public async Task Main_window_tall_with_the_full_progress_band()
    {
        var window = screens.MainWindow(await FakeJobs());
        window.Height = 900;

        Assert.True(File.Exists(Screens.Png(window, "main-window-tall")));
    }

    [AvaloniaTheory]
    [InlineData(MainViewModel.ExecutionTab, "small-execution")]
    [InlineData(MainViewModel.SetupTab, "small-setup")]
    [InlineData(MainViewModel.HistoryTab, "small-history")]
    public async Task Main_window_at_the_minimum_size_of_1280_by_600(int tab, string name)
    {
        var viewModel = await FakeJobs();
        viewModel.JobTab = tab;
        var window = screens.MainWindow(viewModel);
        window.Height = 600;

        Assert.True(File.Exists(Screens.Png(window, name)));
    }

    [AvaloniaFact]
    public async Task Job_never_executed()
    {
        var viewModel = await FakeJobs();
        viewModel.SelectedJob = viewModel.Jobs.Single(j => j.Name == "Nightly maintenance");
        var window = screens.MainWindow(viewModel);

        Assert.True(File.Exists(Screens.Png(window, "job-never-executed")));
    }

    /// <summary>60 Scripts on 4 threads with Stop on first failure off: 20 finished, one of them Failed, 4 Running and the rest Queued.</summary>
    [AvaloniaFact]
    public async Task Execution_in_progress()
    {
        screens.Runner.SaveGlobalDefaults(screens.Runner.GlobalDefaults() with { Threads = 4, StopOnFailure = false });
        screens.Target.ServerName = _ => "SQL01";
        screens.Target.BatchError = sql => sql.Contains("dbo.missing") ? "Invalid object name 'dbo.missing'." : null;
        var hold = new TaskCompletionSource();
        screens.Target.WhileRunning = sql => int.Parse(sql.Split(' ')[^1]) > 20 ? hold.Task : Task.CompletedTask;
        var connection = screens.Runner.AddConnection("SQL01 test", "sql01.corp.local", "deploy_svc", "Sales");
        screens.Runner.AddJob("Release 45", connection.Id, "Sales", screens.Folder("release-45", Enumerable.Range(1, 60)
            .Select(i => ($"{(i - 1) / 20 + 1:00}_Part/{i:000}_change.sql", i == 7 ? "select * from dbo.missing where 7 = 7" : $"select {i}"))
            .ToArray()));
        var viewModel = new MainViewModel(screens.Runner);
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw"); // The window set the Sign in dialog.
        var job = viewModel.SelectedJob!;

        var start = job.StartCommand.ExecuteAsync(null);
        for (var waited = 0; job.Shown.Running < 4 || job.Shown.Succeeded + job.Shown.Failed < 20; waited += 20)
        {
            Assert.True(waited < 10_000, $"The Execution did not reach 4 Running Scripts: {job.Shown.Running} running, {job.Shown.Succeeded + job.Shown.Failed} finished, {job.LastError}, {start.Exception}.");
            await Task.Delay(20);
        }
        var path = Screens.Png(window, "execution-in-progress");
        hold.SetResult();
        await start;

        Assert.True(File.Exists(path));
    }

    /// <summary>
    /// 60 Scripts on 4 threads with Stop on first failure on: Script 7 failed while 5, 6 and 8 run, so the band says it is stopping and
    /// the queued Scripts are Cancelled.
    /// </summary>
    [AvaloniaFact]
    public async Task Execution_stopping_after_a_failure()
    {
        screens.Runner.SaveGlobalDefaults(screens.Runner.GlobalDefaults() with { Threads = 4, StopOnFailure = true });
        screens.Target.ServerName = _ => "SQL01";
        screens.Target.BatchError = sql => sql.Contains("dbo.missing") ? "Invalid object name 'dbo.missing'." : null;
        var eighthRunning = new TaskCompletionSource();
        var hold = new TaskCompletionSource();
        screens.Target.WhileRunning = async sql =>
        {
            if (sql.Contains("dbo.missing")) await eighthRunning.Task;
            else if (int.Parse(sql.Split(' ')[^1]) is var i && i > 4)
            {
                if (i == 8) eighthRunning.SetResult();
                await hold.Task;
            }
        };
        var connection = screens.Runner.AddConnection("SQL01 test", "sql01.corp.local", "deploy_svc", "Sales");
        screens.Runner.AddJob("Release 45", connection.Id, "Sales", screens.Folder("release-45", Enumerable.Range(1, 60)
            .Select(i => ($"{(i - 1) / 20 + 1:00}_Part/{i:000}_change.sql", i == 7 ? "select * from dbo.missing where 7 = 7" : $"select {i}"))
            .ToArray()));
        var viewModel = new MainViewModel(screens.Runner);
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw"); // The window set the Sign in dialog.
        var job = viewModel.SelectedJob!;

        var start = job.StartCommand.ExecuteAsync(null);
        for (var waited = 0; !job.Shown.IsStopping; waited += 20)
        {
            Assert.True(waited < 10_000, $"The Execution did not stop: {job.Shown.Running} running, {job.Shown.Failed} failed, {job.LastError}, {start.Exception}.");
            await Task.Delay(20);
        }
        var path = Screens.Png(window, "execution-stopping");
        hold.SetResult();
        await start;

        Assert.Equal((7, 1, 52), (job.Shown.Succeeded, job.Shown.Failed, job.Shown.Cancelled));
        Assert.True(File.Exists(path));
    }

    /// <summary>
    /// 60 Scripts on 4 threads: Script 7 failed in Pass 1, so 52 were Cancelled. First, Scripts 7 and 9 are selected for Rerun selected.
    /// Then the Resume Pass runs with Script 7 selected: Scripts that succeeded earlier are a darker green and Script 7 shows both Attempts.
    /// </summary>
    [AvaloniaFact]
    public async Task Execution_resumed()
    {
        screens.Runner.SaveGlobalDefaults(screens.Runner.GlobalDefaults() with { Threads = 4, StopOnFailure = true });
        screens.Target.ServerName = _ => "SQL01";
        var broken = true;
        screens.Target.BatchError = sql => broken && sql.Contains("dbo.missing") ? "Invalid object name 'dbo.missing'." : null;
        var connection = screens.Runner.AddConnection("SQL01 test", "sql01.corp.local", "deploy_svc", "Sales");
        screens.Runner.AddJob("Release 45", connection.Id, "Sales", screens.Folder("release-45", Enumerable.Range(1, 60)
            .Select(i => ($"{(i - 1) / 20 + 1:00}_Part/{i:000}_change.sql", i == 7 ? "select * from dbo.missing where 7 = 7" : $"select {i}"))
            .ToArray()));
        var viewModel = new MainViewModel(screens.Runner);
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw"); // The window set the Sign in dialog.
        var job = viewModel.SelectedJob!;
        await job.StartCommand.ExecuteAsync(null);
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ScriptsList");
        list.SelectedItems!.Add(job.Scripts[6]);
        list.SelectedItems!.Add(job.Scripts[8]);
        var selection = Screens.Png(window, "execution-rerun-selection");
        Assert.True(job.RerunSelectedCommand.CanExecute(null));

        broken = false;
        var hold = new TaskCompletionSource();
        screens.Target.WhileRunning = sql => int.Parse(sql.Split(' ')[^1]) > 12 ? hold.Task : Task.CompletedTask;
        var resume = job.ResumeCommand.ExecuteAsync(null);
        for (var waited = 0; job.Shown.Running < 4; waited += 20)
        {
            Assert.True(waited < 10_000, $"The Resume did not reach 4 Running Scripts: {job.Shown.Running} running, {job.LastError}, {resume.Exception}.");
            await Task.Delay(20);
        }
        job.SelectedScript = job.Scripts[6];
        var resumed = Screens.Png(window, "execution-resumed");
        hold.SetResult();
        await resume;

        Assert.Equal(["Pass 1: Failed", "Pass 2: Succeeded"], job.Scripts[6].Attempts.Select(a => a.Text));
        Assert.True(File.Exists(selection) && File.Exists(resumed));
    }

    /// <summary>60 Scripts on 4 threads: the user cancelled while 5 to 8 run, so the band says Cancelling… and the rest are Cancelled.</summary>
    [AvaloniaFact]
    public async Task Execution_cancelling()
    {
        screens.Runner.SaveGlobalDefaults(screens.Runner.GlobalDefaults() with { Threads = 4 });
        screens.Target.ServerName = _ => "SQL01";
        var hold = new TaskCompletionSource();
        screens.Target.WhileRunning = sql => int.Parse(sql.Split(' ')[^1]) > 4 ? hold.Task : Task.CompletedTask;
        var connection = screens.Runner.AddConnection("SQL01 test", "sql01.corp.local", "deploy_svc", "Sales");
        screens.Runner.AddJob("Release 45", connection.Id, "Sales", screens.Folder("release-45", Enumerable.Range(1, 60)
            .Select(i => ($"{(i - 1) / 20 + 1:00}_Part/{i:000}_change.sql", $"select {i}")).ToArray()));
        var viewModel = new MainViewModel(screens.Runner);
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw"); // The window set the Sign in dialog.
        viewModel.AskConfirm = _ => Task.FromResult(true);
        var job = viewModel.SelectedJob!;

        var start = job.StartCommand.ExecuteAsync(null);
        for (var waited = 0; (job.Shown.Succeeded, job.Shown.Running) != (4, 4); waited += 20)
        {
            Assert.True(waited < 10_000, $"The Scripts did not start: {job.Shown.Running} running, {job.Shown.Succeeded} succeeded, {start.Exception}.");
            await Task.Delay(20);
        }
        await job.CancelCommand.ExecuteAsync(null);
        for (var waited = 0; job.Shown.Cancelled != 52; waited += 20)
        {
            Assert.True(waited < 10_000, $"The queued Scripts were not cancelled: {job.Shown.Cancelled} cancelled.");
            await Task.Delay(20);
        }
        var path = Screens.Png(window, "execution-cancelling");
        hold.SetResult();
        await start;

        Assert.Equal(("Cancelled", 8, 52), (job.Shown.ResultText, job.Shown.Succeeded, job.Shown.Cancelled));
        Assert.True(File.Exists(path));
    }

    [AvaloniaFact]
    public void Cancel_force_stop_and_close_during_a_pass_dialogs()
    {
        foreach (var (question, name) in new[] { (JobItem.CancelQuestion, "dialog-cancel"), (JobItem.ForceStopQuestion, "dialog-force-stop"),
                     (MainViewModel.ClosePassQuestion, "dialog-close-during-pass") })
            Assert.True(File.Exists(Screens.Png(screens.Show(new ConfirmDialog(question)), name)));
    }

    /// <summary>
    /// Two Jobs run at once against the same database: the job list shows the progress of each, and the second one asked first.
    /// </summary>
    [AvaloniaFact]
    public async Task Two_jobs_in_progress_and_the_same_target_warning()
    {
        screens.Runner.SaveGlobalDefaults(screens.Runner.GlobalDefaults() with { Threads = 2 });
        screens.Target.ServerName = _ => "SQL01";
        var hold = new TaskCompletionSource();
        // Release 45 runs 1-16 of 40; Hotfix 45.1 runs 1-3 of 10.
        screens.Target.WhileRunning = sql => sql.Contains("hotfix") ? (int.Parse(sql.Split(' ')[^1]) > 3 ? hold.Task : Task.CompletedTask)
            : int.Parse(sql.Split(' ')[^1]) > 16 ? hold.Task : Task.CompletedTask;
        var connection = screens.Runner.AddConnection("SQL01 test", "sql01.corp.local", "deploy_svc", "Sales");
        screens.Runner.AddJob("Release 45", connection.Id, "Sales", screens.Folder("release-45", Enumerable.Range(1, 40)
            .Select(i => ($"{i:000}_change.sql", $"select {i}")).ToArray()));
        screens.Runner.AddJob("Hotfix 45.1", connection.Id, "Sales", screens.Folder("hotfix-45-1", Enumerable.Range(1, 10)
            .Select(i => ($"{i:00}_fix.sql", $"select 'hotfix', {i}")).ToArray()));
        var viewModel = new MainViewModel(screens.Runner);
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw"); // The window set the Sign in dialog.
        Confirmation? question = null;
        viewModel.AskConfirm = q => Task.FromResult((question = q) is not null);
        var (release, hotfix) = (viewModel.Jobs.Single(j => j.Name == "Release 45"), viewModel.Jobs.Single(j => j.Name == "Hotfix 45.1"));

        var first = release.StartCommand.ExecuteAsync(null);
        await Until(() => (release.Shown.Succeeded, release.Shown.Running) == (16, 2));
        viewModel.SelectedJob = hotfix;
        var second = hotfix.StartCommand.ExecuteAsync(null);
        await Until(() => (hotfix.Shown.Succeeded, hotfix.Shown.Running) == (3, 2));
        var list = Screens.Png(window, "jobs-two-in-progress");
        var dialog = Screens.Png(screens.Show(new ConfirmDialog(question!)), "dialog-same-target");
        hold.SetResult();
        await Task.WhenAll(first, second);

        Assert.True(File.Exists(list) && File.Exists(dialog));

        static async Task Until(Func<bool> condition)
        {
            for (var waited = 0; !condition(); waited += 20)
            {
                Assert.True(waited < 10_000, "The Scripts did not start.");
                await Task.Delay(20);
            }
        }
    }

    /// <summary>The Selected Script pane: a running Script with its messages so far, and a failed Script with its error.</summary>
    [AvaloniaFact]
    public async Task Selected_script_running_and_failed()
    {
        screens.Runner.SaveGlobalDefaults(screens.Runner.GlobalDefaults() with { Threads = 2, StopOnFailure = false });
        screens.Target.ServerName = _ => "SQL01";
        screens.Target.BatchError = sql => sql.Contains("dbo.missing") ? "Invalid object name 'dbo.missing'." : null;
        screens.Target.Messages = sql => sql.Contains("dbo.missing")
            ? ["Checking dbo.orders"]
            : ["Adding column region to dbo.customers", "(1200 rows affected)", "Rebuilding index ix_customers_region", "(1200 rows affected)"];
        var hold = new TaskCompletionSource();
        screens.Target.WhileRunning = sql => sql.Contains("hold") ? hold.Task : Task.CompletedTask;
        var connection = screens.Runner.AddConnection("SQL01 test", "sql01.corp.local", "deploy_svc", "Sales");
        screens.Runner.AddJob("Release 45", connection.Id, "Sales", screens.Folder("release-45",
            ("01_Tables/customers.sql", "alter table dbo.customers add region int"),
            ("02_Views/v_orders.sql", "create view dbo.v_orders as select * from dbo.missing"),
            ("03_Data/backfill_region.sql", "update dbo.customers set region = 1 -- hold"),
            ("04_Procs/p_report.sql", "create procedure dbo.p_report as select 1")));
        var viewModel = new MainViewModel(screens.Runner);
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw"); // The window set the Sign in dialog.
        var job = viewModel.SelectedJob!;

        var start = job.StartCommand.ExecuteAsync(null);
        for (var waited = 0; job.Scripts is not [_, { StatusKey: "Failed" }, { StatusKey: "Running" }, ..]; waited += 20)
        {
            Assert.True(waited < 10_000, "The backfill Script did not start.");
            await Task.Delay(20);
        }
        job.SelectedScript = job.Scripts[2];
        var running = Screens.Png(window, "selected-script-running");
        job.SelectedScript = job.Scripts[1];
        var failed = Screens.Png(window, "selected-script-failed");
        hold.SetResult();
        await start;

        Assert.True(File.Exists(running) && File.Exists(failed));
    }

    [AvaloniaFact]
    public void Main_window_without_jobs()
    {
        var window = screens.MainWindow();

        Assert.True(File.Exists(Screens.Png(window, "main-window-empty")));
    }

    [AvaloniaFact]
    public async Task Add_job_dialog()
    {
        await FakeJobs();
        var dialog = screens.Show(new AddJobDialog(screens.Runner));
        dialog.Get<TextBox>("Folder").Text = "D:/Deploy/Release 45";
        dialog.Get<TextBox>("JobName").Text = "Release 45";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Sales_Dev", dialog.Get<TextBox>("Database").Text); // The first Connection by name is Local Docker.
        Assert.True(File.Exists(Screens.Png(dialog, "dialog-add-job")));
    }

    [AvaloniaFact]
    public void New_connection_dialog()
    {
        var dialog = screens.Show(new ConnectionDialog(screens.Runner));

        Assert.False(dialog.Get<CheckBox>("TrustServerCertificate").IsChecked);
        Assert.True(File.Exists(Screens.Png(dialog, "dialog-new-connection")));
    }

    [AvaloniaFact]
    public async Task New_connection_dialog_with_a_failed_test_and_an_error()
    {
        var dialog = screens.Show(new ConnectionDialog(screens.Runner));
        dialog.Get<TextBox>("Server").Text = "sql01.corp.local";
        screens.Target.ConnectError = _ => "Login failed for user ''.";
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Test Connection").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(50);
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Add Connection").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal("Failed", dialog.Get<Avalonia.Controls.Shapes.Ellipse>("TestDot").Tag);
        Assert.True(File.Exists(Screens.Png(dialog, "dialog-new-connection-tested")));
    }

    [AvaloniaFact]
    public async Task Connections_tab()
    {
        screens.Runner.AddConnection("Archive", "sql03.corp.local", "reader", "Archive");
        var viewModel = await FakeJobs();
        var window = screens.MainWindow(viewModel);
        await viewModel.GoCommand.ExecuteAsync(Section.Connections);
        viewModel.SelectedConnection = viewModel.ConnectionItems.Single(c => c.Name == "SQL01 test");
        screens.Target.ConnectError = _ => "Login failed for user 'deploy_svc'.";
        await viewModel.SelectedConnection.TestCommand.ExecuteAsync(null);

        Assert.True(File.Exists(Screens.Png(window, "connections-tab")));
    }

    [AvaloniaFact]
    public async Task Connections_tab_with_unsaved_changes_on_an_unused_connection()
    {
        var viewModel = await FakeJobs();
        var window = screens.MainWindow(viewModel);
        // After the window, which sets the real dialog.
        viewModel.AskNewConnection = () => Task.FromResult<Core.Connection?>(screens.Runner.AddConnection("Archive", "sql03.corp.local", "reader", "Archive"));
        await viewModel.GoCommand.ExecuteAsync(Section.Connections);
        await viewModel.NewConnectionCommand.ExecuteAsync(null);
        viewModel.SelectedConnection!.EditServer = "sql04.corp.local";

        Assert.True(File.Exists(Screens.Png(window, "connections-unsaved")));
        AssertUnsavedDotIsDirty(window);
        viewModel.SelectedConnection.DiscardCommand.Execute(null); // so the window closes without the question
    }

    [AvaloniaFact]
    public async Task Saving_a_connection_leaves_the_setup_form_of_its_jobs_without_changes()
    {
        var viewModel = await FakeJobs();
        viewModel.JobTab = MainViewModel.SetupTab;
        screens.MainWindow(viewModel);
        await viewModel.GoCommand.ExecuteAsync(Section.Connections);
        viewModel.SelectedConnection = viewModel.ConnectionItems.Single(c => c.Name == "SQL01 test");
        viewModel.SelectedConnection.EditServer = "sql09.corp.local";
        viewModel.SelectedConnection.SaveCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        await viewModel.GoCommand.ExecuteAsync(Section.Jobs);
        Dispatcher.UIThread.RunJobs();

        var job = viewModel.SelectedJob!;
        Assert.Equal(("Release 44", "Sales", false), (job.Name, job.SetupDatabase, job.IsDirty));
        Assert.Equal("sql09.corp.local, SQL login deploy_svc", job.SetupServerText);
    }

    [AvaloniaFact]
    public void Confirm_dialog()
    {
        var dialog = screens.Show(new ConfirmDialog(Confirmation.Delete("Delete the Connection 'Archive'?")));

        Assert.True(File.Exists(Screens.Png(dialog, "dialog-confirm")));
    }

    [AvaloniaFact]
    public void Sign_in_dialog()
    {
        var connection = screens.Runner.AddConnection("SQL01 test", "sql01.corp.local", "deploy_svc", "Sales");
        var dialog = screens.Show(new SignInDialog(connection, canRemember: true));

        Assert.True(dialog.Get<CheckBox>("Remember").IsEnabled);
        Assert.False(dialog.Get<CheckBox>("Remember").IsChecked);
        Assert.True(File.Exists(Screens.Png(dialog, "dialog-sign-in")));
    }

    [AvaloniaFact]
    public async Task Connections_tab_with_a_remembered_password()
    {
        var viewModel = await FakeJobs();
        var window = screens.MainWindow(viewModel);
        await viewModel.GoCommand.ExecuteAsync(Section.Connections);
        viewModel.SelectedConnection = viewModel.ConnectionItems.Single(c => c.Name == "SQL01 test");
        (viewModel.SelectedConnection.EditRememberPassword, viewModel.SelectedConnection.Password) = (true, "pw");
        viewModel.SelectedConnection.SaveCommand.Execute(null);

        Assert.True(screens.Runner.Connections().Single(c => c.Name == "SQL01 test").PasswordRemembered);
        Assert.True(File.Exists(Screens.Png(window, "connections-remember-password")));
    }

    [AvaloniaFact]
    public async Task Validate_tab_before_and_after_a_validation_with_an_invalid_script()
    {
        var viewModel = await FakeJobs();
        viewModel.JobTab = MainViewModel.ValidateTab;
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw"); // The window set the Sign in dialog.
        var job = viewModel.SelectedJob!;
        var before = Screens.Png(window, "validate-not-validated");
        screens.Target.ParseError = sql => sql.Contains("procedure") ? "Incorrect syntax near 'select'." : null;
        File.AppendAllText(Path.Combine(job.Job.Folder, "02_Views", "v_orders.sql"), "\nGO\nselect $(Env)\n");

        await job.ValidateCommand.ExecuteAsync(null);

        Assert.Equal((2, 2), (job.Validation!.Valid, job.Validation.Invalid));
        Assert.True(File.Exists(before));
        Assert.True(File.Exists(Screens.Png(window, "validate-results")));
    }

    [AvaloniaFact]
    public async Task Setup_and_validate_with_new_marks_and_the_pattern_notice()
    {
        var viewModel = await FakeJobs();
        viewModel.JobTab = MainViewModel.SetupTab;
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw"); // The window set the Sign in dialog.
        var job = viewModel.SelectedJob!;
        Directory.CreateDirectory(Path.Combine(job.Job.Folder, "04_Data"));
        File.WriteAllText(Path.Combine(job.Job.Folder, "04_Data", "seed.sql"), "insert dbo.customers values (1)");
        File.WriteAllText(Path.Combine(job.Job.Folder, "04_Data", "seed_orders.prc"), "insert dbo.orders values (1)");
        job.SetupPattern = "*.sql;*.prc";
        job.SaveCommand.Execute(null);

        Assert.Equal("New 2", job.SetupBar.Chips[1].Text);
        Assert.True(File.Exists(Screens.Png(window, "setup-new-marks")));
        viewModel.JobTab = MainViewModel.ValidateTab;
        await job.ValidateCommand.ExecuteAsync(null);

        Assert.Equal("New 2", job.ValidationBar.Chips[3].Text);
        Assert.Single(job.ValidatePatternNotices);
        Assert.True(File.Exists(Screens.Png(window, "validate-new-marks")));
    }

    /// <summary>On Windows the form shows Windows sign-in without a login; elsewhere it shows the warning.</summary>
    [AvaloniaFact]
    public async Task Connections_tab_with_windows_sign_in()
    {
        var connection = screens.Runner.AddConnection("SQL02 integrated", "sql02.corp.local", "", "Sales", signIn: Core.SignIn.Windows);
        var viewModel = await FakeJobs();
        var window = screens.MainWindow(viewModel);
        await viewModel.GoCommand.ExecuteAsync(Section.Connections);
        viewModel.SelectedConnection = viewModel.ConnectionItems.Single(c => c.Connection.Id == connection.Id);

        Assert.Equal("Windows sign-in", viewModel.SelectedConnection.SignInText);
        Assert.True(File.Exists(Screens.Png(window, OperatingSystem.IsWindows() ? "connections-windows-sign-in" : "connections-windows-sign-in-warning")));
    }

    [AvaloniaFact]
    public async Task Settings_tab_light_and_dark()
    {
        screens.Runner.SaveGlobalDefaults(new Core.Settings(6, false, true));
        var viewModel = await FakeJobs();
        var window = screens.MainWindow(viewModel);
        await viewModel.GoCommand.ExecuteAsync(Section.Settings);
        var light = Screens.Png(window, "settings-tab");

        viewModel.SettingsTab.AppearanceIndex = 2; // applies at once through the window

        Assert.Equal(ThemeVariant.Dark, Application.Current!.RequestedThemeVariant);
        Assert.True(File.Exists(light));
        Assert.True(File.Exists(Screens.Png(window, "settings-tab-dark")));
    }

    [AvaloniaFact]
    public async Task Connections_tab_with_a_settings_override()
    {
        var viewModel = await FakeJobs();
        var window = screens.MainWindow(viewModel);
        window.Height = 1100; // the settings pane is below the sign-in
        await viewModel.GoCommand.ExecuteAsync(Section.Connections);
        viewModel.SelectedConnection = viewModel.ConnectionItems.Single(c => c.Name == "SQL01 test");
        Dispatcher.UIThread.RunJobs();
        var threads = window.GetVisualDescendants().OfType<SettingRows>().Single(r => r.IsEffectivelyVisible)
            .GetVisualDescendants().OfType<NumericUpDown>().Single();

        threads.Value = 8; // as the user types it

        Assert.Equal(("Overridden", "Use Global default (4)"),
            (viewModel.SelectedConnection.EditSettings.Threads.Source, viewModel.SelectedConnection.EditSettings.Threads.FallbackText));
        Assert.True(File.Exists(Screens.Png(window, "connections-settings")));
        viewModel.SelectedConnection.DiscardCommand.Execute(null); // so the window closes without the question
    }

    [AvaloniaFact]
    public async Task Setup_tab_with_the_settings_pane_collapsed_then_open()
    {
        var runner = screens.Runner;
        var viewModel = await FakeJobs();
        var test = runner.Connections().Single(c => c.Name == "SQL01 test");
        runner.UpdateConnection(test with { Overrides = new Core.Overrides(Threads: 8) });
        var release = runner.Jobs().Single(j => j.Name == "Release 44");
        runner.UpdateJob(release with { Overrides = new Core.Overrides(StopOnFailure: false) });
        viewModel = new MainViewModel(runner) { JobTab = MainViewModel.SetupTab };
        viewModel.SelectedJob = viewModel.Jobs.Single(j => j.Name == "Release 44");
        var window = screens.MainWindow(viewModel);
        window.Height = 1000;
        var expander = window.GetVisualDescendants().OfType<Expander>().Single(e => e.IsEffectivelyVisible);

        Assert.False(expander.IsExpanded);
        Assert.Equal("8 threads, stop on first failure off, validate before running on", viewModel.SelectedJob.SetupSettings.Summary);
        var collapsed = Screens.Png(window, "setup-settings-collapsed");
        expander.IsExpanded = true;

        Assert.True(File.Exists(collapsed));
        Assert.True(File.Exists(Screens.Png(window, "setup-settings-open")));
    }

    [AvaloniaFact]
    public async Task Import_and_export_dialogs_and_the_import_error_under_the_header()
    {
        var viewModel = await FakeJobs();
        TransferChoice? export = null, import = null;
        var path = Path.Combine(screens.Folder("exports"), "export.json");
        viewModel.AskSaveExport = () => Task.FromResult<string?>(path);
        viewModel.AskOpenExport = () => Task.FromResult<string?>(path);
        viewModel.AskTransfer = choice =>
        {
            if (choice.Title == "Export") export = choice;
            else import = choice;
            choice.Jobs.ToList().ForEach(p => p.IsChosen = true);
            return Task.FromResult(choice.Title == "Export");
        };
        await viewModel.ExportCommand.ExecuteAsync(null);
        await viewModel.ImportCommand.ExecuteAsync(null);

        var exportDialog = Screens.Png(screens.Show(new TransferDialog(export!)), "dialog-export");
        var importDialog = Screens.Png(screens.Show(new TransferDialog(import!)), "dialog-import");
        Assert.All(import!.Connections, p => Assert.NotNull(p.Match)); // the same Connections exist here
        File.WriteAllText(path, "not an export");
        await viewModel.ImportCommand.ExecuteAsync(null);
        var window = screens.MainWindow(viewModel);

        Assert.True(File.Exists(exportDialog));
        Assert.True(File.Exists(importDialog));
        Assert.True(window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "TransferBand").IsVisible);
        Assert.True(File.Exists(Screens.Png(window, "import-error")));
    }
}

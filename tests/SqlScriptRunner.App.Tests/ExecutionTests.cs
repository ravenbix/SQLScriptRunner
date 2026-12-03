using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App.Tests;

/// <summary>Runs alone: the other test classes share the one UI thread, so their work would count as blocked time.</summary>
[CollectionDefinition(nameof(UiTiming), DisableParallelization = true)]
public sealed class UiTiming;

/// <summary>The Execution tab: action bar, progress band and Scripts pane (US-3, US-4).</summary>
[Collection(nameof(UiTiming))]
public sealed class ExecutionTests : IDisposable
{
    private readonly Screens screens = new();

    public void Dispose() => screens.Dispose();

    private MainViewModel ViewModel(int scripts, int threads)
    {
        var folder = screens.Folder("release", Enumerable.Range(1, scripts).Select(i => ($"{i:000}.sql", $"select {i}")).ToArray());
        screens.Runner.SaveGlobalDefaults(screens.Runner.GlobalDefaults() with { Threads = threads });
        var connection = screens.Runner.AddConnection("SQL01 test", "sql01", "deploy_svc", "Sales");
        screens.Runner.AddJob("Release 44", connection.Id, "Sales", folder);
        return new MainViewModel(screens.Runner) { AskPassword = _ => Task.FromResult<string?>("pw") };
    }

    [AvaloniaFact]
    public async Task Five_hundred_scripts_on_8_threads_never_block_the_UI_thread_for_more_than_250_ms_and_the_screen_updates_every_second()
    {
        // The first layout and JIT of a running Execution tab took 130-290 ms of the measured pass, so pay them first.
        using (var warmUp = new Screens())
        {
            var folder = warmUp.Folder("warm-up", Enumerable.Range(1, 20).Select(i => ($"{i:000}.sql", $"select {i}")).ToArray());
            var connection = warmUp.Runner.AddConnection("Warm-up", "sql01", "deploy_svc", "Sales");
            warmUp.Runner.AddJob("Warm-up", connection.Id, "Sales", folder);
            var warmUpModel = new MainViewModel(warmUp.Runner);
            warmUp.MainWindow(warmUpModel);
            warmUpModel.AskPassword = _ => Task.FromResult<string?>("pw");
            var shown = new TaskCompletionSource();
            warmUp.Target.WhileRunning = _ => shown.Task;
            var warmUpJob = warmUpModel.SelectedJob!;
            var warmUpStart = warmUpJob.StartCommand.ExecuteAsync(null);
            while (!warmUpStart.IsCompleted)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                if (warmUpJob.Shown.Running > 0) shown.TrySetResult(); // Running and Queued rows are on the screen.
                await Task.Delay(10);
            }
            await warmUpStart;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        var viewModel = ViewModel(scripts: 500, threads: 8);
        screens.Target.WhileRunning = _ => Task.Delay(20);
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw"); // The window set the Sign in dialog.
        var job = viewModel.SelectedJob!;
        var clock = Stopwatch.StartNew();
        var updates = new List<TimeSpan>();
        job.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(JobItem.Shown)) updates.Add(clock.Elapsed); };

        var start = job.StartCommand.ExecuteAsync(null);
        var longest = TimeSpan.Zero;
        while (!start.IsCompleted)
        {
            // How long a posted job waits is how long the UI thread is busy with other work.
            var posted = clock.Elapsed;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Default);
            var rendered = clock.Elapsed;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            longest = new[] { longest, rendered - posted, clock.Elapsed - rendered }.Max();
            await Task.Delay(10);
        }
        await start;

        Assert.True(longest < TimeSpan.FromMilliseconds(250), $"The UI thread was blocked for {longest.TotalMilliseconds:0} ms.");
        Assert.True(updates.Count >= 2, $"The screen updated {updates.Count} times.");
        var gaps = updates.Zip(updates.Skip(1), (a, b) => b - a).DefaultIfEmpty();
        Assert.True(gaps.Max() <= TimeSpan.FromSeconds(1), $"The screen did not update for {gaps.Max().TotalMilliseconds:0} ms.");
        Assert.Equal((500, 0, 0, "100%"), (job.Shown.Succeeded, job.Shown.Running, job.Shown.Queued, job.Shown.ProgressPercentText));
        // The list is virtualized: only the visible rows exist.
        Assert.InRange(window.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 100);
    }

    [AvaloniaFact]
    public async Task While_scripts_run_the_reports_reach_the_band_and_the_script_rows()
    {
        var viewModel = ViewModel(scripts: 6, threads: 2);
        var release = new TaskCompletionSource();
        screens.Target.WhileRunning = sql => sql == "select 1" ? Task.CompletedTask : release.Task;
        screens.Target.ServerLogin = _ => "deploy_svc";
        var job = viewModel.SelectedJob!;

        var start = job.StartCommand.ExecuteAsync(null);
        await WaitUntil(() => job.Shown.Running == 2 && job.Shown.Succeeded == 1);

        Assert.Equal(("17%", "In progress"), (job.Shown.ProgressPercentText, job.Shown.ResultText));
        Assert.Equal(["Succeeded", "Running", "Running", "Queued", "Queued", "Queued"], job.Scripts.Select(s => s.StatusKey));
        Assert.Equal(["1", "1", "1", "0", "0", "0"], job.Scripts.Select(s => s.AttemptsText));
        Assert.All(job.Scripts.Skip(1).Take(2), s => Assert.Matches(@"^00:00:\d\d$", s.TimeText));
        Assert.Equal("", job.Scripts[3].TimeText);
        Assert.False(job.StartCommand.CanExecute(null));

        release.SetResult();
        await start;

        Assert.Equal(("100%", "Succeeded"), (job.Shown.ProgressPercentText, job.Shown.ResultText));
    }

    [AvaloniaFact]
    public async Task The_status_filters_show_their_counts_and_only_the_scripts_with_that_status()
    {
        var viewModel = ViewModel(scripts: 3, threads: 1);
        screens.Target.BatchError = sql => sql == "select 2" ? "Invalid object name 'missing'." : null;
        var job = viewModel.SelectedJob!;
        await job.StartCommand.ExecuteAsync(null);

        Assert.Equal(["All 3", "Running 0", "Queued 0", "Succeeded 1", "Failed 1", "Cancelled 1"],
            job.ScriptBar.Chips.Select(c => c.Text));
        Assert.Equal(3, job.ScriptBar.Visible.Count());

        job.ScriptBar.Value = ScriptFilter.Failed;

        Assert.Equal(["002.sql"], job.ScriptBar.Visible.Select(s => s.Path));

        job.ScriptBar.Value = ScriptFilter.Cancelled;

        Assert.Equal(["003.sql"], job.ScriptBar.Visible.Select(s => s.Path));

        job.ScriptBar.Value = ScriptFilter.All;

        Assert.Equal(3, job.ScriptBar.Visible.Count());
    }

    [AvaloniaFact]
    public async Task Cancel_asks_first_then_the_band_says_cancelling_until_the_running_scripts_finish()
    {
        var viewModel = ViewModel(scripts: 4, threads: 2);
        var release = new TaskCompletionSource();
        screens.Target.WhileRunning = _ => release.Task;
        var answers = new Queue<bool>([false, true]);
        var asked = new List<Confirmation>();
        viewModel.AskConfirm = question =>
        {
            asked.Add(question);
            return Task.FromResult(answers.Dequeue());
        };
        var job = viewModel.SelectedJob!;
        Assert.False(job.CancelCommand.CanExecute(null));

        var start = job.StartCommand.ExecuteAsync(null);
        await WaitUntil(() => job.Shown.Running == 2);
        Assert.True(job.CancelCommand.CanExecute(null));

        await job.CancelCommand.ExecuteAsync(null); // No
        Assert.False(job.Shown.IsStopping);
        await job.CancelCommand.ExecuteAsync(null); // Yes
        await WaitUntil(() => job.Shown.Cancelled == 2);

        Assert.Equal([JobItem.CancelQuestion, JobItem.CancelQuestion], asked);
        Assert.Equal(("Cancel the Pass", "Keep running"), (asked[0].Act, asked[0].Keep));
        Assert.Equal(("Cancelling…", "Cancelled"), (job.Shown.StoppingText, job.Shown.StoppingKey));
        Assert.Equal((2, 0), (job.Shown.Running, job.Shown.Queued));
        Assert.False(job.CancelCommand.CanExecute(null));
        Assert.True(job.ForceStopCommand.CanExecute(null));

        release.SetResult();
        await start;

        Assert.False(job.Shown.IsStopping);
        Assert.Equal(["Succeeded", "Succeeded", "Cancelled", "Cancelled"], job.Scripts.Select(s => s.StatusKey));
        Assert.Equal(("Cancelled", "Cancelled"), (job.Shown.ResultText, job.Shown.ResultKey));
        Assert.False(job.ForceStopCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task The_action_buttons_their_tooltips_and_the_filter_chips_follow_the_pass()
    {
        var viewModel = ViewModel(scripts: 2, threads: 1);
        viewModel.JobTab = MainViewModel.ExecutionTab;
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw"); // the window sets the Sign in dialog
        var buttons = window.GetVisualDescendants().OfType<Button>().ToList();
        var (start, cancel) = (buttons.Single(b => b.Content as string == "Start"), buttons.Single(b => b.Content as string == "Cancel…"));
        var release = new TaskCompletionSource();
        screens.Target.WhileRunning = _ => release.Task;
        (bool, string?, bool, string?) State()
        {
            Dispatcher.UIThread.RunJobs();
            return (start.IsEffectivelyEnabled, ToolTip.GetTip(start) as string, cancel.IsEffectivelyEnabled, ToolTip.GetTip(cancel) as string);
        }
        const string startTip = "Start a new Execution with the saved values. It runs the Scripts in run order as they are on disk now. (F5)";
        const string cancelTip = "Stop the Pass after you confirm: no new Script starts, running Scripts finish and queued Scripts are Cancelled.";

        Assert.Equal((true, startTip, false, "Unavailable: no Pass is in progress."), State());

        var run = viewModel.SelectedJob!.StartCommand.ExecuteAsync(null);
        await WaitUntil(() => viewModel.SelectedJob.Shown.Running == 1);

        Assert.Equal((false, "Unavailable while a Pass is in progress. (F5)", true, cancelTip), State());
        release.SetResult();
        await run;
        Assert.Equal((true, startTip, false, "Unavailable: no Pass is in progress."), State());
        var chips = window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("chip")).ToList();
        Assert.Equal(["All 2", "Running 0", "Queued 0", "Succeeded 2", "Failed 0", "Cancelled 0"], chips.Select(c => c.Content as string));
        chips[3].Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([false, false, false, true, false, false], chips.Select(c => c.Classes.Contains("on")));
    }

    [AvaloniaFact]
    public async Task Force_stop_warns_first_then_running_scripts_fail_as_force_stopped_and_the_result_is_cancelled()
    {
        var viewModel = ViewModel(scripts: 4, threads: 2);
        screens.Target.WhileRunning = _ => Task.Delay(TimeSpan.FromSeconds(30)); // hangs until cancelled on the server
        var asked = new List<Confirmation>();
        viewModel.AskConfirm = question =>
        {
            asked.Add(question);
            return Task.FromResult(true);
        };
        var job = viewModel.SelectedJob!;

        var start = job.StartCommand.ExecuteAsync(null);
        await WaitUntil(() => job.Shown.Running == 2);
        // The Pass can end before this test looks, so it records what the band showed.
        var notices = new List<(string, string)>();
        job.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(JobItem.Shown) && job.Shown.IsStopping) notices.Add((job.Shown.StoppingText, job.Shown.StoppingKey)); };
        await job.ForceStopCommand.ExecuteAsync(null);
        await start.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([JobItem.ForceStopQuestion], asked);
        Assert.Contains("may be partly applied", asked[0].Question);
        Assert.Equal(("Force stop", "Keep running"), (asked[0].Act, asked[0].Keep));
        Assert.Equal(("Force stopping…", "Failed"), notices[0]);
        Assert.False(job.Shown.IsStopping);

        Assert.Equal([(ScriptStatus.Failed, Script.ForceStopped), (ScriptStatus.Failed, Script.ForceStopped), (ScriptStatus.Cancelled, null),
            (ScriptStatus.Cancelled, null)], job.Scripts.Select(s => (s.Script.Status, s.Error)));
        Assert.Equal("Cancelled", job.Shown.ResultText);
        Assert.False(job.HasError);
    }

    [AvaloniaFact]
    public async Task Closing_the_window_during_a_pass_warns_then_force_stops_the_pass_and_closes_when_every_script_has_stopped()
    {
        var viewModel = ViewModel(scripts: 2, threads: 1);
        screens.Target.WhileRunning = _ => Task.Delay(TimeSpan.FromSeconds(30));
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw"); // The window set the Sign in dialog.
        var answers = new Queue<bool>([false, true]);
        var asked = new List<Confirmation>();
        viewModel.AskConfirm = question =>
        {
            asked.Add(question);
            return Task.FromResult(answers.Dequeue());
        };
        var job = viewModel.SelectedJob!;
        var start = job.StartCommand.ExecuteAsync(null);
        await WaitUntil(() => job.Shown.Running == 1);

        window.Close(); // No
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.IsVisible);
        Assert.False(start.IsCompleted);

        window.Close(); // Yes
        await WaitUntil(() => !window.IsVisible);

        Assert.Equal([MainViewModel.ClosePassQuestion, MainViewModel.ClosePassQuestion], asked);
        Assert.Equal(("Close and force stop", "Keep open"), (asked[0].Act, asked[0].Keep));
        Assert.True(start.IsCompleted);
        var execution = screens.Runner.LastExecution(job.Job.Id)!;
        Assert.Equal([(ScriptStatus.Failed, Script.ForceStopped), (ScriptStatus.Cancelled, null)], execution.Scripts.Select(s => (s.Status, s.Error)));
        Assert.Equal(ExecutionResult.Cancelled, execution.Result);
    }

    [AvaloniaFact]
    public async Task Closing_the_window_while_a_pass_signs_in_stops_it_before_it_records_anything()
    {
        var viewModel = ViewModel(scripts: 2, threads: 1);
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => new TaskCompletionSource<string?>().Task; // the Sign in dialog stays open
        viewModel.AskConfirm = _ => Task.FromResult(true);
        var job = viewModel.SelectedJob!;
        var start = job.StartCommand.ExecuteAsync(null);
        await WaitUntil(() => job.Starting);

        window.Close(); // Yes
        await WaitUntil(() => !window.IsVisible);

        await start.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(screens.Runner.LastExecution(job.Job.Id));
        Assert.Empty(screens.Target.Executed);
    }

    [AvaloniaFact]
    public async Task Cancel_and_force_stop_are_available_while_a_pass_signs_in_and_end_it()
    {
        var viewModel = ViewModel(scripts: 2, threads: 1);
        viewModel.AskConfirm = _ => Task.FromResult(true);
        var job = viewModel.SelectedJob!;
        foreach (var stop in new[] { job.CancelCommand, job.ForceStopCommand })
        {
            var signingIn = new TaskCompletionSource<string?>();
            viewModel.AskPassword = _ => signingIn.Task;
            var start = job.StartCommand.ExecuteAsync(null);
            await WaitUntil(() => job.Starting);
            Assert.True(stop.CanExecute(null));

            await stop.ExecuteAsync(null);
            await start.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.False(job.Starting);
        }
    }

    [AvaloniaFact]
    public async Task Closing_the_window_during_a_validate_stops_it()
    {
        var viewModel = ViewModel(scripts: 2, threads: 1);
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => new TaskCompletionSource<string?>().Task;
        var job = viewModel.SelectedJob!;
        var validate = job.ValidateCommand.ExecuteAsync(null);
        await WaitUntil(() => job.Validating);

        window.Close();
        await WaitUntil(() => !window.IsVisible);

        await validate.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(screens.Target.Parsed);
    }

    [AvaloniaFact]
    public void A_running_script_shows_its_elapsed_time_and_a_finished_one_its_duration()
    {
        var started = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
        var running = new ScriptItem(1, new Script("a.sql", ScriptStatus.Running, StartedAt: started), 1, TimeProvider.System);
        var finished = new ScriptItem(2, new Script("b.sql", ScriptStatus.Succeeded, StartedAt: started, Duration: TimeSpan.FromMinutes(61.5)), 1, TimeProvider.System);

        running.Tick(started.AddSeconds(75.25));
        finished.Tick(started.AddHours(5));

        Assert.Equal(("00:01:15", "01:01:30"), (running.TimeText, finished.TimeText));
    }

    [AvaloniaTheory]
    [InlineData(0.3, "00:00:00")]
    [InlineData(1.9, "00:00:01")]
    [InlineData(247, "00:04:07")]
    [InlineData(4530, "01:15:30")]
    [InlineData(93600, "26:00:00")]
    [InlineData(-5, "00:00:00")]
    public void Every_duration_shows_as_hours_minutes_and_seconds(double seconds, string expected)
    {
        var script = new ScriptItem(1, new Script("a.sql", ScriptStatus.Succeeded, Duration: TimeSpan.FromSeconds(seconds)), 1, TimeProvider.System);

        script.Tick(DateTimeOffset.UnixEpoch);

        Assert.Equal(expected, script.TimeText);
    }

    [AvaloniaFact]
    public void A_job_that_was_never_executed_says_so()
    {
        var viewModel = ViewModel(scripts: 1, threads: 1);
        viewModel.JobTab = MainViewModel.ExecutionTab;
        var window = screens.MainWindow(viewModel);

        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
            t => t.IsEffectivelyVisible && t.Text == "This Job has not been executed yet");
    }

    [AvaloniaFact]
    public async Task The_selected_script_shows_its_status_its_error_and_its_messages()
    {
        var viewModel = ViewModel(scripts: 2, threads: 1);
        screens.Target.Messages = sql => sql == "select 2" ? ["Step 1", "(3 rows affected)"] : [];
        screens.Target.BatchError = sql => sql == "select 2" ? "Invalid object name 'missing'." : null;
        var job = viewModel.SelectedJob!;
        await job.StartCommand.ExecuteAsync(null);

        job.SelectedScript = job.Scripts[1];

        var selected = job.SelectedScript;
        Assert.Equal(("002.sql", "Failed", "Line 1 (batch 1): Invalid object name 'missing'."), (selected.Path, selected.StatusLabel, selected.Error));
        Assert.Equal("Step 1\n(3 rows affected)\n", selected.Messages);
        Assert.Equal("Copy the messages of this Attempt to the clipboard", selected.CopyTip);
        Assert.Equal("Unavailable: this Attempt has no messages.", job.Scripts[0].CopyTip);
    }

    [AvaloniaFact]
    public async Task A_failed_script_row_is_one_line_high_like_a_succeeded_row()
    {
        var viewModel = ViewModel(scripts: 2, threads: 1);
        screens.Target.BatchError = sql => sql == "select 2" ? "Invalid object name 'missing'." : null;
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw"); // The window set the Sign in dialog.
        var job = viewModel.SelectedJob!;
        await job.StartCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ScriptsList");

        var succeeded = list.ContainerFromItem(job.Scripts[0])!;
        var failed = list.ContainerFromItem(job.Scripts[1])!;

        Assert.Equal("Failed", job.Scripts[1].StatusLabel);
        Assert.Equal(succeeded.Bounds.Height, failed.Bounds.Height);
    }

    [AvaloniaFact]
    public async Task Selecting_a_failed_script_shows_its_full_error_in_the_selected_script_pane()
    {
        var viewModel = ViewModel(scripts: 2, threads: 1);
        screens.Target.BatchError = sql => sql == "select 2" ? "Invalid object name 'missing'." : null;
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw"); // The window set the Sign in dialog.
        var job = viewModel.SelectedJob!;
        await job.StartCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ScriptsList");

        list.SelectedItem = job.Scripts[1];
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var shown = window.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.Text == "Line 1 (batch 1): Invalid object name 'missing'.").ToList();
        Assert.Single(shown); // in the pane only, not in the row
        Assert.Empty(shown[0].GetVisualAncestors().OfType<ListBox>());
    }

    [AvaloniaFact]
    public async Task The_status_tooltip_of_a_failed_script_shows_its_error()
    {
        var viewModel = ViewModel(scripts: 2, threads: 1);
        screens.Target.BatchError = sql => sql == "select 2" ? "Fails on purpose: THROW." : null;
        var job = viewModel.SelectedJob!;
        await job.StartCommand.ExecuteAsync(null);

        Assert.Equal(["The status of the latest Attempt", "Line 1 (batch 1): Fails on purpose: THROW."], job.Scripts.Select(s => s.StatusTip));
    }

    [AvaloniaFact]
    public async Task The_messages_of_a_selected_running_script_show_while_it_runs()
    {
        var viewModel = ViewModel(scripts: 1, threads: 1);
        var release = new TaskCompletionSource();
        screens.Target.Messages = _ => ["Step 1"];
        screens.Target.WhileRunning = _ => release.Task;
        var job = viewModel.SelectedJob!;
        var start = job.StartCommand.ExecuteAsync(null);
        await WaitUntil(() => job.Shown.Running == 1);

        job.SelectedScript = job.Scripts[0];

        Assert.Equal("Step 1\n", job.SelectedScript.Messages);
        release.SetResult();
        await start;
        Assert.Equal("Step 1\n", job.SelectedScript.Messages);
    }

    [AvaloniaFact]
    public async Task A_click_on_a_strip_cell_selects_its_script_and_a_filter_that_hides_it_goes_back_to_all()
    {
        var viewModel = ViewModel(scripts: 60, threads: 4);
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw"); // The window set the Sign in dialog.
        var job = viewModel.SelectedJob!;
        await job.StartCommand.ExecuteAsync(null);
        job.ScriptBar.Value = ScriptFilter.Failed;
        Dispatcher.UIThread.RunJobs();
        var strip = window.GetVisualDescendants().OfType<ScriptStrip>().Single();
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ScriptsList");

        var last = Enumerable.Range(0, (int)strip.Bounds.Width).Select(x => new Point(x, 1)).Last(p => strip.ItemAt(p) == job.Scripts[^1]);
        var cell = strip.TranslatePoint(last, window)!.Value;
        window.MouseDown(cell, MouseButton.Left);
        window.MouseUp(cell, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        Assert.Equal(ScriptFilter.All, job.ScriptBar.Value);
        Assert.Same(job.Scripts[^1], job.SelectedScript);
        Assert.Same(job.Scripts[^1], list.SelectedItem);
        Assert.NotNull(list.ContainerFromItem(job.Scripts[^1])); // scrolled into view
    }

    [AvaloniaFact]
    public async Task The_scripts_list_keeps_its_selection_while_the_pass_runs()
    {
        var viewModel = ViewModel(scripts: 6, threads: 1);
        var release = new TaskCompletionSource();
        screens.Target.WhileRunning = sql => sql is "select 5" or "select 6" ? release.Task : Task.Delay(300);
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw"); // The window set the Sign in dialog.
        var job = viewModel.SelectedJob!;
        var start = job.StartCommand.ExecuteAsync(null);
        await WaitUntil(() => job.Shown.Running == 1);
        job.ScriptBar.Value = ScriptFilter.Queued;
        Dispatcher.UIThread.RunJobs();
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ScriptsList");
        list.SelectedItem = job.Scripts[4];

        // Each report while the Queued filter is on rebuilds the visible list. Then the selected Script runs and leaves it.
        await WaitUntil(() => job.Scripts[4].StatusKey == "Running");
        Dispatcher.UIThread.RunJobs();

        Assert.Same(job.Scripts[4], job.SelectedScript);
        job.ScriptBar.Value = ScriptFilter.All;
        Dispatcher.UIThread.RunJobs();
        Assert.Same(job.Scripts[4], list.SelectedItem);
        release.SetResult();
        await start;
    }

    [AvaloniaFact]
    public async Task The_messages_box_follows_new_messages_and_copy_puts_them_on_the_clipboard()
    {
        var viewModel = ViewModel(scripts: 1, threads: 1);
        screens.Target.Messages = _ => Enumerable.Range(1, 200).Select(i => $"Step {i}");
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw"); // The window set the Sign in dialog.
        var job = viewModel.SelectedJob!;
        await job.StartCommand.ExecuteAsync(null);

        job.SelectedScript = job.Scripts[0];
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();

        var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "MessagesScroll");
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
        Assert.Equal(scroll.Extent.Height - scroll.Viewport.Height, scroll.Offset.Y, 1);

        window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CopyButton")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(job.SelectedScript.Messages, await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(window.Clipboard!));
    }

    [AvaloniaFact]
    public async Task Two_jobs_run_at_once_each_with_its_progress_and_the_second_on_the_same_target_asks_first()
    {
        var job = ViewModel(scripts: 2, threads: 1).SelectedJob!.Job;
        screens.Runner.AddJob("Hotfix 12", job.ConnectionId, "Sales", job.Folder);
        var viewModel = new MainViewModel(screens.Runner) { AskPassword = _ => Task.FromResult<string?>("pw") };
        var (release44, hotfix) = (viewModel.Jobs.Single(j => j.Name == "Release 44"), viewModel.Jobs.Single(j => j.Name == "Hotfix 12"));
        var release = new TaskCompletionSource();
        screens.Target.WhileRunning = _ => release.Task;
        var answers = new Queue<bool>([false, true]);
        var asked = new List<Confirmation>();
        viewModel.AskConfirm = question =>
        {
            asked.Add(question);
            return Task.FromResult(answers.Dequeue());
        };

        var running = release44.StartCommand.ExecuteAsync(null);
        await WaitUntil(() => release44.Shown.Running == 1);
        Assert.False(release44.StartCommand.CanExecute(null));
        Assert.True(hotfix.StartCommand.CanExecute(null));

        await hotfix.StartCommand.ExecuteAsync(null); // No
        Assert.Equal([new Confirmation("The Job Release 44 has a Pass in progress on the same Target, sql01, Sales. Scripts of both Jobs " +
            "can change the database at the same time. Continue this Pass?", "Continue this Pass", "Keep waiting")], asked);
        Assert.Equal("Not executed yet", hotfix.ListStatus);

        var second = hotfix.StartCommand.ExecuteAsync(null); // Yes
        await WaitUntil(() => hotfix.Shown.Running == 1);
        Assert.Equal(("Pass 1, 0%", "Pass 1, 0%"), (release44.ListStatus, hotfix.ListStatus));
        release.SetResult();
        await Task.WhenAll(running, second);
        Assert.Equal(("Succeeded", "Succeeded"), (release44.ListStatus, hotfix.ListStatus));
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var timeout = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(timeout.Elapsed < TimeSpan.FromSeconds(10), "The condition did not come true within 10 seconds.");
            await Task.Delay(20);
        }
    }
}

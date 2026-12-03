using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.App.Tests;

/// <summary>
/// The Execution on show: latest or past, the progress band and its times (US-3, US-4, US-8, US-9). Plain C# with a fixed clock in
/// UTC+2: no window and no waits.
/// </summary>
public sealed class ShownExecutionTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero); // 11:00 on the clock

    private readonly ManualClock clock = new(Start);

    private static readonly Settings TwoThreads = Settings.Original with { Threads = 2 };

    private static Execution Execution(long id, ExecutionResult? result, params Script[] scripts) =>
        new(id, 1, (int)id, new Connection(1, "SQL01", "sql01", "deploy_svc", ""), "Sales", "/release", scripts,
            [new Pass(1, PassKind.Start, Start, "hank", "deploy_svc", "SQL01", "Sales", result)], TwoThreads, result);

    private static Script Queued(int n) => new($"{n:000}.sql", ScriptStatus.Queued);
    private static Script Running(int n) => new($"{n:000}.sql", ScriptStatus.Running, StartedAt: Start);

    private static Script Done(int n, ScriptStatus status, double seconds) =>
        new($"{n:000}.sql", status, StartedAt: Start, Duration: TimeSpan.FromSeconds(seconds));

    /// <summary>Execution 1 while 6 Scripts run on 2 threads: 1 finished, 2 running, 3 queued.</summary>
    private static readonly Execution InProgress =
        Execution(1, null, Done(1, ScriptStatus.Succeeded, 2), Running(2), Running(3), Queued(4), Queued(5), Queued(6));

    private static Execution Finished(long id, ExecutionResult result = ExecutionResult.Succeeded) =>
        Execution(id, result, Done(1, ScriptStatus.Succeeded, 2), Done(2, ScriptStatus.Succeeded, 5));

    private ShownExecution Empty => new(clock);

    [Fact]
    public void A_job_never_executed_shows_no_execution_and_says_so_in_the_job_list()
    {
        var shown = Empty;

        Assert.Equal((false, false, false), (shown.HasExecution, shown.IsPast, shown.InProgress));
        Assert.Equal(("Not executed yet", "Never", ""), (shown.ListStatus, shown.ListKey, shown.ListWhen));
        Assert.Equal((0, "0%", "", ""), (shown.Progress, shown.ProgressPercentText, shown.PassTimeText, shown.SummaryText));
    }

    [Fact]
    public void A_report_while_scripts_run_shows_the_counters_the_latest_pass_the_settings_and_the_running_times()
    {
        clock.Advance(TimeSpan.FromSeconds(75.25));

        var (shown, newList) = Empty.Report(InProgress);

        Assert.True(newList);
        Assert.Same(InProgress, shown.Execution);
        Assert.Equal((2, 3, 1, 0, 0), (shown.Running, shown.Queued, shown.Succeeded, shown.Failed, shown.Cancelled));
        Assert.Equal(("17%", "1 of 6 Scripts finished", "In progress", "Running"),
            (shown.ProgressPercentText, shown.ProgressText, shown.ResultText, shown.ResultKey));
        Assert.Equal(("Execution 1", "SQL01, Sales"), (shown.ExecutionTitle, shown.TargetText));
        Assert.Equal("Pass 1: Start, started 11:00:00 by hank as deploy_svc", shown.PassText);
        Assert.Equal("Recorded at start: 2 threads, stop on first failure on, validate before running on", shown.SettingsText);
        Assert.Equal("Scripts start in run order. With 2 threads, a later Script can start before an earlier one finishes.", shown.ThreadsTip);
        Assert.Equal(("1:15.2", "1:15.2"), (shown.PassTimeText, shown.ExecutionTimeText));
        Assert.Equal(("Pass 1, 17%", "Running", "Now", true), (shown.ListStatus, shown.ListKey, shown.ListWhen, shown.InProgress));
        Assert.Equal(("", false, "", false), (shown.StoppingText, shown.IsStopping, shown.SummaryText, shown.HasSummary));
    }

    [Fact]
    public void A_clock_tick_moves_the_running_times_and_nothing_else()
    {
        var (shown, _) = Empty.Report(InProgress);
        Assert.Equal(shown, shown.Tick()); // the clock stood still

        clock.Advance(TimeSpan.FromMinutes(61.5));
        var ticked = shown.Tick();

        Assert.NotEqual(shown, ticked);
        Assert.Equal(("1:01:30", "1:01:30"), (ticked.PassTimeText, ticked.ExecutionTimeText));
        Assert.Equal((shown.Execution, shown.ProgressText), (ticked.Execution, ticked.ProgressText));
    }

    [Fact]
    public void A_finished_execution_shows_its_summary_and_the_time_to_the_end_of_its_last_script()
    {
        clock.Advance(TimeSpan.FromHours(3)); // later is not counted
        var failed = Execution(4, ExecutionResult.Failed, Done(1, ScriptStatus.Failed, 5), Queued(2) with { Status = ScriptStatus.Cancelled },
            Queued(3) with { Status = ScriptStatus.Cancelled });

        var (shown, _) = Empty.Report(failed);

        Assert.Equal("Execution 4 Failed: 0 Succeeded, 1 Failed, 2 Cancelled. Total duration 0:05.0.", shown.SummaryText);
        Assert.Equal((true, "Failed", "Failed", "100%"), (shown.HasSummary, shown.ResultText, shown.ResultKey, shown.ProgressPercentText));
        Assert.Equal(("0:05.0", "Failed", "Failed", "11:00", false), (shown.PassTimeText, shown.ListStatus, shown.ListKey, shown.ListWhen, shown.InProgress));
    }

    [Fact]
    public void The_job_list_shows_the_day_of_an_execution_that_started_before_today()
    {
        clock.Advance(TimeSpan.FromDays(5));

        var (shown, _) = Empty.Report(Finished(1));

        Assert.Equal("3 Dec", shown.ListWhen);
    }

    [Fact]
    public void After_a_failure_with_stop_on_first_failure_the_band_says_it_is_stopping_until_the_pass_ends()
    {
        var stopping = Execution(1, null, Done(1, ScriptStatus.Failed, 1), Running(2), Queued(3) with { Status = ScriptStatus.Cancelled });

        var (shown, _) = Empty.Report(stopping);

        Assert.Equal(("Stopping because 001.sql failed…", true, "Failed"), (shown.StoppingText, shown.IsStopping, shown.StoppingKey));
        Assert.Equal("Stop on first failure is on: no new Script starts, running Scripts finish and queued Scripts are Cancelled", shown.StoppingTip);
        Assert.Equal("", shown.Report(stopping with { Result = ExecutionResult.Failed }).Shown.StoppingText);
    }

    [Fact]
    public void A_stop_request_shows_as_the_stopping_notice_while_the_pass_runs()
    {
        var (running, _) = Empty.Report(InProgress);

        var cancelling = running with { StopRequest = JobItem.Cancelling };
        var forceStopping = running with { StopRequest = JobItem.ForceStopping };

        Assert.Equal(("Cancelling…", "Cancelled"), (cancelling.StoppingText, cancelling.StoppingKey));
        Assert.Equal("You cancelled the Pass: no new Script starts, running Scripts finish and queued Scripts are Cancelled", cancelling.StoppingTip);
        Assert.Equal(("Force stopping…", "Failed"), (forceStopping.StoppingText, forceStopping.StoppingKey));
        Assert.Equal("You force stopped the Pass: running Scripts are cancelled on the server and fail, and queued Scripts are Cancelled",
            forceStopping.StoppingTip);
    }

    [Fact]
    public void A_report_of_the_same_execution_keeps_the_script_list_and_a_new_execution_makes_a_new_one()
    {
        var (first, _) = Empty.Report(InProgress);

        var (same, sameList) = first.Report(InProgress with { Scripts = [.. InProgress.Scripts.Select(s => s with { Status = ScriptStatus.Succeeded })] });
        var (next, nextList) = same.Report(Execution(2, null, Queued(1)));

        Assert.False(sameList);
        Assert.Equal(6, same.Succeeded);
        Assert.True(nextList);
        Assert.Equal(2, next.Latest!.Id);
    }

    [Fact]
    public void A_snapshot_that_arrives_after_the_final_result_of_its_pass_is_ignored()
    {
        var final = Finished(1);
        var (shown, _) = Empty.Report(final);

        var (late, newList) = shown.Report(InProgress);

        Assert.Same(shown, late);
        Assert.False(newList);
        // The next Pass of the same Execution is not late.
        var resume = InProgress with { Passes = [.. final.Passes, new Pass(2, PassKind.Resume, Start, "hank", "deploy_svc", "SQL01", "Sales")] };
        Assert.Same(resume, shown.Report(resume).Shown.Execution);
    }

    [Fact]
    public void A_past_execution_opens_from_history_and_show_latest_goes_back()
    {
        var (latest, _) = Empty.Report(Finished(3));

        var (past, newList) = latest.OpenPast(Finished(2, ExecutionResult.Failed));

        Assert.False(newList);
        Assert.True(past.IsPast);
        Assert.Equal((2, "Failed", 3), (past.Execution!.Number, past.ResultText, past.Latest!.Number));
        Assert.Equal("You are looking at Execution 2, a past Execution. Only the most recent Execution can be resumed or rerun.", past.PastText);
        Assert.Equal("Show Execution 3", past.ShowLatestText);
        Assert.Equal(("Succeeded", "Succeeded"), (past.ListStatus, past.ListKey)); // the job list still shows the most recent

        var (back, backList) = past.ShowLatest();

        Assert.False(backList);
        Assert.False(back.IsPast);
        Assert.Same(latest.Latest, back.Execution);
    }

    [Fact]
    public void Opening_the_most_recent_execution_from_history_shows_it_as_usual()
    {
        var (latest, _) = Empty.Report(Finished(3));
        var (past, _) = latest.OpenPast(Finished(2));

        var (opened, _) = past.OpenPast(Finished(3) with { Result = ExecutionResult.Succeeded });

        Assert.False(opened.IsPast);
        Assert.Same(latest.Latest, opened.Execution);
    }

    [Fact]
    public void A_report_while_a_past_execution_is_on_show_shows_the_new_execution()
    {
        var (past, _) = Empty.Report(Finished(3)).Shown.OpenPast(Finished(2));

        var (shown, newList) = past.Report(Execution(4, null, Queued(1)));

        Assert.True(newList);
        Assert.False(shown.IsPast);
        Assert.Equal(4, shown.Execution!.Number);
    }

    [Fact]
    public void Deleting_the_most_recent_execution_shows_the_one_before()
    {
        var (shown, _) = Empty.Report(Finished(3));

        var (after, newList) = shown.Deleted(Finished(2), remaining: [2, 1]);

        Assert.True(newList);
        Assert.Equal((2, 2, false), (after.Execution!.Number, after.Latest!.Number, after.IsPast));
    }

    [Fact]
    public void Deleting_the_past_execution_on_show_goes_back_to_the_most_recent_and_another_delete_keeps_it_on_show()
    {
        var (past, _) = Empty.Report(Finished(3)).Shown.OpenPast(Finished(1));

        var (kept, _) = past.Deleted(Finished(3), remaining: [3, 1]);
        var (back, newList) = past.Deleted(Finished(3), remaining: [3, 2]);

        Assert.Equal((true, 1), (kept.IsPast, kept.Execution!.Number));
        Assert.True(newList);
        Assert.Equal((false, 3), (back.IsPast, back.Execution!.Number));
    }

    [Fact]
    public void Deleting_every_execution_shows_none()
    {
        var (past, _) = Empty.Report(Finished(3)).Shown.OpenPast(Finished(1));

        var (after, newList) = past.Deleted(null, remaining: []);

        Assert.True(newList);
        Assert.Equal((false, false, null), (after.HasExecution, after.IsPast, after.Latest));
        Assert.Equal("Not executed yet", after.ListStatus);
    }
}

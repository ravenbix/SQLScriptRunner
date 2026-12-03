using SqlScriptRunner.Core;

namespace SqlScriptRunner.App.Tests;

/// <summary>Which Job actions are available, and why not, for each state of the Job (US-5 to US-9). Plain C#: no window.</summary>
public sealed class ActionAvailabilityTests
{
    private const string Busy = "Unavailable while a Pass is in progress.";
    private const string NoPass = "Unavailable: no Pass is in progress.";
    private const string Past = "Unavailable: this is a past Execution. Only the most recent Execution can be resumed or rerun.";

    private static Execution Execution(long id, ExecutionResult? result, params ScriptStatus[] statuses) =>
        new(id, 1, (int)id, new Connection(1, "SQL01", "sql01", "sa", ""), "Sales", "/release",
            statuses.Select((s, i) => new Script($"{i:000}.sql", s)).ToList(),
            [new Pass(1, PassKind.Start, DateTimeOffset.UnixEpoch, "me", "sa", "SQL01", "Sales", result)], Settings.Original, result);

    private static readonly Execution Failed = Execution(1, ExecutionResult.Failed, ScriptStatus.Succeeded, ScriptStatus.Failed, ScriptStatus.Cancelled);
    private static readonly Execution Running = Execution(2, null, ScriptStatus.Running, ScriptStatus.Queued);

    [Fact]
    public void A_job_never_executed_can_start_but_has_nothing_to_stop_rerun_or_delete()
    {
        var actions = new ActionAvailability();

        Assert.Null(actions.Start);
        Assert.Null(actions.Delete);
        Assert.Equal((NoPass, NoPass), (actions.Cancel, actions.ForceStop));
        Assert.Equal("Unavailable: the Job has not been executed yet.", actions.Resume);
        Assert.Equal("Unavailable: the Job has not been executed yet.", actions.RerunSelected);
        Assert.Equal("Unavailable: this Job has no Execution history.", actions.DeleteAllExecutions);
        Assert.Equal("Unavailable: select an Execution.", actions.OpenExecution);
        Assert.Equal("Unavailable: select an Execution.", actions.DeleteExecution);
    }

    [Fact]
    public void The_setup_reason_makes_start_unavailable_with_that_reason()
    {
        var actions = new ActionAvailability { SetupReason = "Unavailable: the folder is not found. Change the folder on Setup and save." };

        Assert.Equal("Unavailable: the folder is not found. Change the folder on Setup and save.", actions.Start);
    }

    [Fact]
    public void While_a_pass_runs_only_cancel_force_stop_and_the_execution_on_show_are_available()
    {
        var actions = new ActionAvailability
        {
            Latest = Running, Starting = true, SelectedHistory = Failed, HistoryCount = 2,
            SetupReason = "Unavailable: no Script matches the file pattern. Change the pattern or the Exclusions on Setup.",
        };

        Assert.Equal((Busy, Busy, Busy, Busy), (actions.Start, actions.Delete, actions.Resume, actions.RerunSelected));
        Assert.Equal((null, null), (actions.Cancel, actions.ForceStop));
        Assert.Equal("Unavailable while a Pass is in progress. Nothing is deleted.", actions.DeleteAllExecutions);
        Assert.Equal(Busy, actions.OpenExecution); // a past Execution
        Assert.Null(actions.DeleteExecution); // a past Execution has ended
        Assert.Null((actions with { SelectedHistory = Running }).OpenExecution);
        Assert.Equal("Unavailable while the Execution is in progress.", (actions with { SelectedHistory = Running }).DeleteExecution);
    }

    [Fact]
    public void An_execution_in_progress_without_a_pass_of_this_app_counts_as_a_pass_in_progress()
    {
        var actions = new ActionAvailability { Latest = Running, SelectedHistory = Running, HistoryCount = 1 };

        Assert.Equal((Busy, Busy, null, null), (actions.Start, actions.Delete, actions.Cancel, actions.ForceStop));
        Assert.Equal("Unavailable while the Execution is in progress.", actions.DeleteExecution);
    }

    [Fact]
    public void A_pass_that_is_starting_keeps_the_most_recent_execution_it_can_resume()
    {
        var actions = new ActionAvailability { Latest = Failed, Starting = true, SelectedHistory = Failed, HistoryCount = 1 };

        Assert.Equal("Unavailable while the Execution is in progress.", actions.DeleteExecution);
        Assert.Null(actions.OpenExecution);
        Assert.Equal((null, null), (actions.Cancel, actions.ForceStop));
    }

    [Fact]
    public void After_cancel_only_force_stop_is_left_and_after_force_stop_nothing()
    {
        var running = new ActionAvailability { Latest = Running, Starting = true };

        var cancelling = running with { StopRequest = JobItem.Cancelling };
        var forceStopping = running with { StopRequest = JobItem.ForceStopping };

        Assert.Equal(("Unavailable: the Pass is already stopping.", null), (cancelling.Cancel, cancelling.ForceStop));
        Assert.Equal("Unavailable: the Pass is already stopping.", forceStopping.Cancel);
        Assert.Equal("Unavailable: the Pass is already force stopping.", forceStopping.ForceStop);
    }

    [Fact]
    public void Resume_needs_a_failed_or_cancelled_script_and_rerun_selected_needs_one_selected()
    {
        var failed = new ActionAvailability { Latest = Failed, SelectedHistory = Failed, HistoryCount = 1 };
        var succeeded = failed with { Latest = Execution(3, ExecutionResult.Succeeded, ScriptStatus.Succeeded) };

        Assert.Null(failed.Resume);
        Assert.Equal("Unavailable: select one or more Failed or Cancelled Scripts. Use Ctrl or Shift to select more than one.", failed.RerunSelected);
        Assert.Equal("Unavailable: select one or more Failed or Cancelled Scripts. Use Ctrl or Shift to select more than one.",
            (failed with { Selected = [Failed.Scripts[0]] }).RerunSelected); // Succeeded does not rerun
        var selected = failed with { Selected = [.. Failed.Scripts] };
        Assert.Null(selected.RerunSelected);
        Assert.Equal(["001.sql", "002.sql"], selected.RerunPaths);
        const string none = "Unavailable: no Script of the most recent Execution failed or was cancelled.";
        Assert.Equal((none, none), (succeeded.Resume, succeeded.RerunSelected));
        Assert.Equal((null, null, null, null), (failed.Start, failed.Delete, failed.DeleteExecution, failed.DeleteAllExecutions));
    }

    [Fact]
    public void A_past_execution_on_show_can_only_start_and_still_opens_and_deletes_from_history()
    {
        var actions = new ActionAvailability
        {
            Latest = Failed, IsPast = true, Selected = [.. Failed.Scripts], SelectedHistory = Failed, HistoryCount = 2,
        };

        Assert.Equal((Past, Past, Past, Past), (actions.Resume, actions.RerunSelected, actions.Cancel, actions.ForceStop));
        Assert.Equal((null, null, null, null, null), (actions.Start, actions.Delete, actions.OpenExecution, actions.DeleteExecution,
            actions.DeleteAllExecutions));
    }
}

using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace SQLScriptRunner.Engine.Tests;

// Stop and Force stop (sections 11.3 and 11.7 of the spec).
public sealed partial class RunEngineTests
{
    /// <summary>Starts a Run of Job 1. The task gives the state at the end of the Run.</summary>
    private async Task<(long RunId, Task<RunState> Ended)> StartAsync(long jobId = 1)
    {
        var ended = new TaskCompletionSource<RunState>(TaskCreationOptions.RunContinuationsAsynchronously);
        long runId = 0;
        _engine.RunStateChanged += change =>
        {
            if (change.RunId == runId && change.State is RunState.Unfinished or RunState.Completed)
            {
                ended.TrySetResult(change.State);
            }
        };
        runId = await _engine.StartRunAsync(jobId);
        return (runId, ended.Task.WaitAsync(Limit, Token));
    }

    private async Task UntilStartedAsync(int count)
    {
        while (_executor.Started.Count < count)
        {
            await Task.Delay(5, Token);
        }
    }

    [Fact]
    public async Task Stop_lets_the_Scripts_in_flight_finish_starts_nothing_new_and_the_Run_is_Stopping_until_then()
    {
        Job("parallelism = 2", "a.sql", "b.sql", "c.sql");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _executor.Run = async (_, _) =>
        {
            await release.Task.WaitAsync(Limit, Token);
            return Succeeded;
        };
        var (runId, ended) = await StartAsync();
        await UntilStartedAsync(2);

        _engine.Stop(runId);

        Assert.Equal(RunState.Stopping, await _engine.GetRunStateAsync(runId));
        release.SetResult();
        Assert.Equal(RunState.Unfinished, await ended);
        Assert.Equal(["a.sql|succeeded", "b.sql|succeeded", "c.sql|pending"], States(runId));
        Assert.Equal(0, _executor.Aborted);
        Assert.Equal(["stop|stop"], Rows("SELECT kind, note FROM run_note"));
        Assert.Equal(
            [RunState.Running, RunState.Stopping, RunState.Unfinished],
            _runChanges.Where(change => change.RunId == runId).Select(change => change.State));
    }

    [Fact]
    public async Task Force_stop_aborts_each_session_in_flight_and_the_Scripts_are_Interrupted_before_the_close_returns()
    {
        Job("parallelism = 2", "a.sql", "b.sql", "c.sql");
        var close = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _executor.Run = async (_, _) =>
        {
            await close.Task.WaitAsync(Limit, Token);
            return Succeeded; // the engine ignores this outcome
        };
        var (runId, ended) = await StartAsync();
        await UntilStartedAsync(2);

        _engine.ForceStop(runId);

        // The Run ends while the two Run tasks still wait: a slow close does not hold the app.
        Assert.Equal(RunState.Unfinished, await ended);
        Assert.Equal(["a.sql|interrupted", "b.sql|interrupted", "c.sql|pending"], States(runId));
        Assert.Equal(["stop|force stop"], Rows("SELECT kind, note FROM run_note"));
        while (_executor.Aborted < 2)
        {
            await Task.Delay(5, Token);
        }

        close.SetResult();
        while (_executor.OpenSessions > 0)
        {
            await Task.Delay(5, Token);
        }

        Assert.Equal(["a.sql|interrupted", "b.sql|interrupted", "c.sql|pending"], States(runId));
    }

    [Fact]
    public async Task Force_stop_after_Stop_interrupts_the_Scripts_in_flight_and_the_run_log_gets_force_stop()
    {
        Job("parallelism = 1", "a.sql", "b.sql");
        var close = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _executor.OnAbort = () => close.TrySetResult();
        _executor.Run = async (_, _) =>
        {
            await close.Task.WaitAsync(Limit, Token);
            return new ScriptOutcome.ConnectionLost();
        };
        var (runId, ended) = await StartAsync();
        await UntilStartedAsync(1);

        _engine.Stop(runId);
        _engine.ForceStop(runId);

        Assert.Equal(RunState.Unfinished, await ended);
        Assert.Equal(["a.sql|interrupted", "b.sql|pending"], States(runId));
        Assert.Equal(["stop|force stop"], Rows("SELECT kind, note FROM run_note"));
        Assert.Equal(1, _runChanges.Count(change => change.State == RunState.Stopping));
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("continue")]
    public async Task Force_stop_of_one_Script_interrupts_it_and_the_Run_continues_in_both_failure_modes(string failureMode)
    {
        Job($"parallelism = 2, failure_mode = '{failureMode}'", "a.sql", "b.sql", "c.sql");
        var close = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var b = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _executor.OnAbort = () => close.TrySetResult();
        _executor.Run = async (script, _) =>
        {
            await (script.RelativePath == "a.sql" ? close.Task : b.Task).WaitAsync(Limit, Token);
            return script.RelativePath == "a.sql" ? new ScriptOutcome.ConnectionLost() : Succeeded;
        };
        var (runId, ended) = await StartAsync();
        await UntilStartedAsync(2);

        _engine.ForceStop(runId, 1);
        while (!_scriptChanges.Contains(new ScriptStateChange(runId, 1, "a.sql", ScriptState.Interrupted)))
        {
            await Task.Delay(5, Token);
        }

        Assert.Equal(RunState.Running, await _engine.GetRunStateAsync(runId));
        b.SetResult();
        Assert.Equal(RunState.Unfinished, await ended);
        Assert.Equal(["a.sql|interrupted", "b.sql|succeeded", "c.sql|succeeded"], States(runId));
        Assert.Equal(1, _executor.Aborted);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM run_note"));
        Assert.DoesNotContain(_runChanges, change => change.State == RunState.Stopping);
    }

    [Theory]
    [InlineData("stop", "stop")]
    [InlineData("force stop", "force stop")]
    [InlineData("force stop of the Script", null)]
    public async Task A_stop_during_a_deadlock_retry_wait_fails_the_Script_with_1205_and_no_retry_starts(
        string request, string? note)
    {
        Job("deadlock_retry_count = 2, failure_mode = 'continue'", "a.sql");
        _executor.Run = (_, messages) => Deadlock(messages);
        _time.Waiting = () =>
        {
            var runId = _runChanges.First().RunId;
            if (request == "stop")
                _engine.Stop(runId);
            else if (request == "force stop")
                _engine.ForceStop(runId);
            else
                _engine.ForceStop(runId, 1);
        };

        await RunToEndAsync();

        Assert.Equal(["a.sql"], _executor.Started);
        Assert.Equal(0, _executor.Aborted); // no session is open in the wait
        Assert.Equal(["failed|1|1205"], Rows("SELECT state, attempt, error_number FROM run_script"));
        Assert.Equal(["1|1205|deadlock victim"], Rows("SELECT attempt, number, text FROM run_message"));
        string[] notes = note is null ? [] : [note];
        Assert.Equal(notes, Rows("SELECT note FROM run_note"));
    }

    [Fact]
    public async Task Stop_and_Force_stop_apply_to_one_Run_only()
    {
        Job("", "a.sql");
        Sql("INSERT INTO job (id, name, script_folder, connection_id) VALUES (2, 'Other', 'scripts', 1)");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _executor.Run = async (_, _) =>
        {
            await release.Task.WaitAsync(Limit, Token);
            return Succeeded;
        };
        var (first, firstEnded) = await StartAsync(1);
        var (second, secondEnded) = await StartAsync(2);
        await UntilStartedAsync(2);

        _engine.Stop(first);
        _engine.ForceStop(first);

        Assert.Equal(RunState.Unfinished, await firstEnded);
        Assert.Equal(RunState.Running, await _engine.GetRunStateAsync(second));
        release.SetResult();
        Assert.Equal(RunState.Completed, await secondEnded);
        Assert.Equal([$"{first}|force stop"], Rows("SELECT run_id, note FROM run_note"));
    }

    [Fact]
    public async Task A_Script_does_not_start_again_until_the_close_of_its_old_connection_returned()
    {
        Job("parallelism = 1", "a.sql");
        var close = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _executor.Run = async (_, _) =>
        {
            if (_executor.Started.Count == 1)
            {
                await close.Task.WaitAsync(Limit, Token); // a slow close: it returns at the end of the Batch
            }

            return Succeeded;
        };
        var (first, firstEnded) = await StartAsync();
        await UntilStartedAsync(1);
        _engine.ForceStop(first);
        await firstEnded;

        var (second, secondEnded) = await StartAsync();
        await Task.Delay(200, Token);

        Assert.Single(_executor.Started);
        Assert.Equal(["a.sql|pending"], States(second));
        close.SetResult();
        Assert.Equal(RunState.Completed, await secondEnded);
        Assert.Equal(2, _executor.Started.Count);
    }

    [Fact]
    public async Task Resume_is_available_at_once_after_a_Force_stop_and_the_Script_waits_for_its_old_close()
    {
        Job("parallelism = 2", "a.sql", "b.sql");
        var close = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _executor.Run = async (script, _) =>
        {
            if (script.RelativePath == "a.sql" && _executor.Started.Count(path => path == "a.sql") == 1)
            {
                await close.Task.WaitAsync(Limit, Token); // a slow close: it returns at the end of the Batch
            }

            return Succeeded;
        };
        var (runId, ended) = await StartAsync();
        while (!_executor.Started.Contains("a.sql"))
        {
            await Task.Delay(5, Token);
        }

        _engine.ForceStop(runId, 1);
        Assert.Equal(RunState.Unfinished, await ended);
        Assert.Equal(["a.sql|interrupted", "b.sql|succeeded"], States(runId));

        var resumed = ResumeToEndAsync(runId);
        await Task.Delay(200, Token);

        Assert.Equal(["a.sql|interrupted", "b.sql|succeeded"], States(runId)); // a.sql waits, not running
        Assert.Single(_executor.Started, path => path == "a.sql");
        close.SetResult();
        await resumed;
        Assert.Equal(["a.sql|succeeded", "b.sql|succeeded"], States(runId));
    }

    [Fact]
    public async Task Force_stop_ends_the_wait_for_an_old_close_and_the_Script_stays_pending()
    {
        Job("parallelism = 1", "a.sql");
        var close = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _executor.Run = async (_, _) =>
        {
            await close.Task.WaitAsync(Limit, Token);
            return Succeeded;
        };
        var (first, firstEnded) = await StartAsync();
        await UntilStartedAsync(1);
        _engine.ForceStop(first);
        await firstEnded;
        var (second, secondEnded) = await StartAsync();

        _engine.ForceStop(second);

        Assert.Equal(RunState.Unfinished, await secondEnded);
        Assert.Equal(["a.sql|pending"], States(second));
        close.SetResult();
    }
}

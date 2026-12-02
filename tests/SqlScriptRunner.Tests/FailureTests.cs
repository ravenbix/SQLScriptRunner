using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;
using static SqlScriptRunner.Tests.TempWorkspace;

namespace SqlScriptRunner.Tests;

/// <summary>Script failure, Stop on first failure, Cancel and Force stop (US-5, US-6, US-8).</summary>
public sealed class FailureTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public void Stop_on_first_failure_is_initially_on()
    {
        Assert.True(workspace.Runner(target).GlobalDefaults().StopOnFailure);
    }

    [Fact]
    public async Task With_stop_on_first_failure_no_new_script_starts_running_ones_finish_and_queued_ones_are_cancelled()
    {
        foreach (var name in new[] { "a", "b", "c", "d" })
            workspace.Script($"{name}.sql", $"select '{name}'");
        // a fails once b runs; b finishes after the failure.
        var bRunning = new TaskCompletionSource();
        var aFailed = new TaskCompletionSource();
        target.WhileRunning = async sql =>
        {
            if (sql == "select 'a'") await bRunning.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (sql != "select 'b'") return;
            bRunning.SetResult();
            await aFailed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        };
        target.BatchError = sql => sql == "select 'a'" ? "Deploy check failed" : null;
        var (runner, job) = DevJob(threads: 2);
        var progress = new Reports(e => { if (e.Scripts[0].Status == ScriptStatus.Failed) aFailed.TrySetResult(); });

        var execution = await runner.StartAsync(job.Id, Password("pw"), progress);

        Assert.Equal([ScriptStatus.Failed, ScriptStatus.Succeeded, ScriptStatus.Cancelled, ScriptStatus.Cancelled],
            execution!.Scripts.Select(s => s.Status));
        Assert.Equal(["select 'a'", "select 'b'"], target.Executed.Select(e => e.Sql).Order());
        Assert.Equal(ExecutionResult.Failed, execution.Result);
        Assert.Equal(execution.Scripts.Select(s => s.Status), workspace.Runner(target).GetExecution(execution.Id)!.Scripts.Select(s => s.Status));
        Assert.True(execution.Settings.StopOnFailure);
    }

    [Fact]
    public async Task With_stop_on_first_failure_off_the_remaining_scripts_continue()
    {
        workspace.Script("a.sql", "select 'a'");
        workspace.Script("b.sql", "select 'b'");
        target.BatchError = sql => sql == "select 'a'" ? "Deploy check failed" : null;
        var (runner, job) = DevJob(threads: 1, stopOnFailure: false);

        var execution = await runner.StartAsync(job.Id, Password("pw"));

        Assert.Equal([ScriptStatus.Failed, ScriptStatus.Succeeded], execution!.Scripts.Select(s => s.Status));
        Assert.Equal(ExecutionResult.Failed, execution.Result);
        Assert.False(execution.Settings.StopOnFailure);
    }

    [Fact]
    public async Task A_script_that_finishes_without_errors_but_leaves_a_transaction_open_is_rolled_back_and_fails()
    {
        workspace.Script("a.sql", "create table t (x int)\nGO\nbegin transaction; insert t values (1);\n");
        target.OpensTransaction = sql => sql.StartsWith("begin transaction");
        var (runner, job) = DevJob(threads: 1);

        var execution = await runner.StartAsync(job.Id, Password("pw"));

        Assert.Equal((ScriptStatus.Failed, "Script left a transaction open; rolled back"), (execution!.Scripts[0].Status, execution.Scripts[0].Error));
        Assert.Equal([target.Executed[^1].Session], target.RolledBack);
        Assert.Equal(ExecutionResult.Failed, execution.Result);
    }

    [Fact]
    public async Task A_failed_script_that_leaves_a_transaction_open_is_rolled_back_and_keeps_its_error()
    {
        workspace.Script("a.sql", "begin transaction; insert t values (1);\nGO\nraiserror('Deploy check failed', 16, 1)\n");
        target.OpensTransaction = sql => sql.StartsWith("begin transaction");
        target.BatchError = sql => sql.StartsWith("raiserror") ? "Deploy check failed" : null;
        var (runner, job) = DevJob(threads: 1);

        var execution = await runner.StartAsync(job.Id, Password("pw"));

        Assert.Equal((ScriptStatus.Failed, "Line 3 (batch 2): Deploy check failed"), (execution!.Scripts[0].Status, execution.Scripts[0].Error));
        Assert.Equal([target.Executed[^1].Session], target.RolledBack);
    }

    [Fact]
    public async Task After_cancel_no_new_script_starts_running_ones_finish_queued_ones_are_cancelled_and_the_result_is_cancelled()
    {
        foreach (var name in new[] { "a", "b", "c", "d" })
            workspace.Script($"{name}.sql", $"select '{name}'");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        target.WhileRunning = _ => release.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var (runner, job) = DevJob(threads: 2);
        var cancelled = false;
        var progress = new Reports(e =>
        {
            if (e.Scripts.Count(s => s.Status == ScriptStatus.Running) != 2 || cancelled) return;
            cancelled = true;
            runner.Cancel(e.Id); // before a and b finish
            release.SetResult();
        });

        var execution = await runner.StartAsync(job.Id, Password("pw"), progress);

        Assert.Equal([ScriptStatus.Succeeded, ScriptStatus.Succeeded, ScriptStatus.Cancelled, ScriptStatus.Cancelled],
            execution!.Scripts.Select(s => s.Status));
        Assert.Equal(["select 'a'", "select 'b'"], target.Executed.Select(e => e.Sql).Order());
        Assert.Equal(ExecutionResult.Cancelled, execution.Result);
        Assert.Equal(ExecutionResult.Cancelled, workspace.Runner(target).GetExecution(execution.Id)!.Result);
        Assert.Null(runner.LastError(job.Id));
    }

    [Fact]
    public async Task Force_stop_cancels_queued_and_running_scripts_rolls_back_their_transactions_and_the_result_is_cancelled()
    {
        foreach (var name in new[] { "a", "b", "c" })
            workspace.Script($"{name}.sql", $"begin transaction; update t set x = '{name}'\nGO\nselect '{name}'");
        // The first batches hang until the server cancels them.
        target.WhileRunning = sql => sql.StartsWith("begin") ? Task.Delay(TimeSpan.FromSeconds(10)) : Task.CompletedTask;
        target.OpensTransaction = sql => sql.StartsWith("begin");
        var (runner, job) = DevJob(threads: 2);
        var stopped = false;
        var progress = new Reports(e =>
        {
            if (e.Scripts.Count(s => s.Status == ScriptStatus.Running) != 2 || stopped) return;
            stopped = true;
            _ = Task.Run(() => runner.ForceStop(e.Id));
        });

        var execution = await runner.StartAsync(job.Id, Password("pw"), progress).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal([(ScriptStatus.Failed, Script.ForceStopped), (ScriptStatus.Failed, Script.ForceStopped), (ScriptStatus.Cancelled, null)],
            execution!.Scripts.Select(s => (s.Status, s.Error)));
        Assert.DoesNotContain(target.Executed, e => e.Sql.StartsWith("select"));
        Assert.Equal(2, target.Executed.Count);
        Assert.Equal(target.Executed.Select(e => e.Session).Order(), target.RolledBack.Order());
        Assert.Equal(ExecutionResult.Cancelled, execution.Result);
        Assert.Null(runner.LastError(job.Id));
    }

    [Fact]
    public async Task After_force_stop_a_script_that_failed_for_another_reason_makes_the_result_failed()
    {
        workspace.Script("a.sql", "raiserror('Deploy check failed', 16, 1)");
        workspace.Script("b.sql", "waitfor delay '00:01:00'");
        target.BatchError = sql => sql.StartsWith("raiserror") ? "Deploy check failed" : null;
        target.WhileRunning = sql => sql.StartsWith("waitfor") ? Task.Delay(TimeSpan.FromSeconds(10)) : Task.CompletedTask;
        var (runner, job) = DevJob(threads: 2, stopOnFailure: false);
        var stopped = false;
        var progress = new Reports(e =>
        {
            if (e.Scripts is not [{ Status: ScriptStatus.Failed }, { Status: ScriptStatus.Running }] || stopped) return;
            stopped = true;
            _ = Task.Run(() => runner.ForceStop(e.Id));
        });

        var execution = await runner.StartAsync(job.Id, Password("pw"), progress).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(Script.ForceStopped, execution!.Scripts[1].Error);
        Assert.Equal(ExecutionResult.Failed, execution.Result);
    }

    [Fact]
    public async Task An_unexpected_error_in_a_script_fails_it_with_the_error_and_the_pass_still_ends()
    {
        workspace.Script("a.sql", "select 'a'");
        workspace.Script("b.sql", "select 'b'");
        target.RollbackError = new TimeoutException("The rollback timed out.");
        var (runner, job) = DevJob(threads: 1, stopOnFailure: false);

        var execution = await runner.StartAsync(job.Id, Password("pw"));

        Assert.Equal([(ScriptStatus.Failed, "The rollback timed out."), (ScriptStatus.Failed, "The rollback timed out.")],
            execution!.Scripts.Select(s => (s.Status, s.Error)));
        var saved = workspace.Runner(target).GetExecution(execution.Id)!;
        Assert.Equal((ExecutionResult.Failed, ExecutionResult.Failed), (saved.Result, saved.Passes.Single().Result));
        Assert.Equal("Pass 1 of Execution 1 failed: 2 Scripts failed. First: a.sql", runner.LastError(job.Id));
    }

    [Fact]
    public async Task An_unexpected_error_outside_a_script_still_ends_the_pass_and_the_job_keeps_the_error()
    {
        workspace.Script("a.sql", "select 'a'");
        workspace.Script("b.sql", "select 'b'");
        var (runner, job) = DevJob(threads: 1);
        var progress = new Reports(e =>
        {
            if (e.Scripts[0].Status == ScriptStatus.Running) throw new TimeoutException("The screen did not answer.");
        });

        await Assert.ThrowsAsync<TimeoutException>(() => runner.StartAsync(job.Id, Password("pw"), progress));

        var saved = workspace.Runner(target).GetExecution(runner.LastExecution(job.Id)!.Id)!;
        Assert.Equal([(ScriptStatus.Failed, "The screen did not answer."), (ScriptStatus.Cancelled, null)], saved.Scripts.Select(s => (s.Status, s.Error)));
        Assert.Equal((ExecutionResult.Failed, ExecutionResult.Failed), (saved.Result, saved.Passes.Single().Result));
        Assert.Equal("The Pass stopped on an unexpected error. The screen did not answer.", runner.LastError(job.Id));
        await runner.StartAsync(job.Id, Password("pw")); // the Job is free again
    }

    [Fact]
    public async Task A_pass_stopped_while_it_signs_in_records_nothing_and_runs_nothing()
    {
        workspace.Script("a.sql", "select 'a'");
        var (runner, job) = DevJob(threads: 1);
        using var stop = new CancellationTokenSource();

        // The Sign in dialog stays open: the stop does not wait for it.
        var execution = await runner.StartAsync(job.Id, _ =>
        {
            stop.Cancel();
            return new TaskCompletionSource<string?>().Task;
        }, cancellationToken: stop.Token).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(execution);
        Assert.Null(runner.LastExecution(job.Id));
        Assert.Empty(target.Executed);
        Assert.Null(runner.LastError(job.Id));
    }

    [Fact]
    public async Task A_pass_stopped_while_it_validates_before_running_records_nothing_and_runs_nothing()
    {
        workspace.Script("a.sql", "select 'a'");
        workspace.Script("b.sql", "select 'b'");
        var (runner, job) = DevJob(threads: 1);
        using var stop = new CancellationTokenSource();
        target.ParseError = _ =>
        {
            stop.Cancel();
            return null;
        };

        var execution = await runner.StartAsync(job.Id, Password("pw"), cancellationToken: stop.Token);

        Assert.Null(execution);
        Assert.Single(target.Parsed); // b is not checked
        Assert.Null(runner.LastExecution(job.Id));
        Assert.Empty(target.Executed);
    }

    [Fact]
    public async Task A_resume_stopped_while_it_signs_in_adds_no_pass()
    {
        workspace.Script("a.sql", "select 'a'");
        target.BatchError = _ => "Deploy check failed";
        var (runner, job) = DevJob(threads: 1);
        var first = await runner.StartAsync(job.Id, Password("pw"));
        target.Executed.Clear();
        using var stop = new CancellationTokenSource();

        var resumed = await runner.ResumeAsync(first!.Id, _ =>
        {
            stop.Cancel();
            return Task.FromResult<string?>("pw");
        }, cancellationToken: stop.Token);

        Assert.Null(resumed);
        Assert.Single(runner.GetExecution(first.Id)!.Passes);
        Assert.Empty(target.Executed);
    }

    [Fact]
    public async Task A_stop_just_after_the_pass_is_recorded_cancels_its_scripts_before_any_starts()
    {
        workspace.Script("a.sql", "select 'a'");
        workspace.Script("b.sql", "select 'b'");
        var (runner, job) = DevJob(threads: 2);
        using var stop = new CancellationTokenSource();
        var progress = new Reports(_ => stop.Cancel()); // the first report comes when the Pass is recorded

        var execution = await runner.StartAsync(job.Id, Password("pw"), progress, cancellationToken: stop.Token);

        Assert.Equal([ScriptStatus.Cancelled, ScriptStatus.Cancelled], execution!.Scripts.Select(s => s.Status));
        Assert.Empty(target.Executed);
        Assert.Equal(ExecutionResult.Cancelled, execution.Result);
    }

    private (ScriptRunner Runner, Job Job) DevJob(int threads, bool stopOnFailure = true)
    {
        var runner = workspace.Runner(target);
        runner.SaveGlobalDefaults(runner.GlobalDefaults() with { Threads = threads, StopOnFailure = stopOnFailure });
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        return (runner, runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder));
    }

    /// <summary>Collects progress reports in order and lets a test react to each one.</summary>
    private sealed class Reports(Action<Execution>? onReport = null) : IProgress<Execution>
    {
        public List<Execution> Snapshots { get; } = [];

        public void Report(Execution value)
        {
            lock (Snapshots) Snapshots.Add(value);
            onReport?.Invoke(value);
        }
    }
}

using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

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
        var prompts = new FakePassPrompts { OnReport = e => { if (e.Scripts[0].Status == ScriptStatus.Failed) aFailed.TrySetResult(); } };

        var execution = await prompts.Started(runner.Start(job.Id, prompts)).Completion;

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

        var execution = await runner.Start(job.Id, new FakePassPrompts()).Completion;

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

        var execution = await runner.Start(job.Id, new FakePassPrompts()).Completion;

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

        var execution = await runner.Start(job.Id, new FakePassPrompts()).Completion;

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
        FakePassPrompts prompts = null!;
        prompts = new FakePassPrompts
        {
            OnReport = e =>
            {
                if (e.Scripts.Count(s => s.Status == ScriptStatus.Running) != 2 || cancelled) return;
                cancelled = true;
                prompts.Pass.Cancel(); // before a and b finish
                release.SetResult();
            },
        };

        var execution = await prompts.Started(runner.Start(job.Id, prompts)).Completion;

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
        FakePassPrompts prompts = null!;
        prompts = new FakePassPrompts
        {
            OnReport = e =>
            {
                if (e.Scripts.Count(s => s.Status == ScriptStatus.Running) != 2 || stopped) return;
                stopped = true;
                _ = Task.Run(() => prompts.Pass.ForceStop());
            },
        };

        var execution = await prompts.Started(runner.Start(job.Id, prompts)).Completion.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal([(ScriptStatus.Failed, Script.ForceStopped), (ScriptStatus.Failed, Script.ForceStopped), (ScriptStatus.Cancelled, null)],
            execution!.Scripts.Select(s => (s.Status, s.Error)));
        Assert.DoesNotContain(target.Executed, e => e.Sql.StartsWith("select"));
        Assert.Equal(2, target.Executed.Count);
        Assert.Equal(target.Executed.Select(e => e.Session).Order(), target.RolledBack.Order());
        Assert.Equal(ExecutionResult.Cancelled, execution.Result);
        Assert.Null(runner.LastError(job.Id));
    }

    [Fact]
    public async Task An_unexpected_error_in_a_script_fails_it_with_the_error_and_the_pass_still_ends()
    {
        workspace.Script("a.sql", "select 'a'");
        workspace.Script("b.sql", "select 'b'");
        target.RollbackError = new TimeoutException("The rollback timed out.");
        var (runner, job) = DevJob(threads: 1, stopOnFailure: false);

        var execution = await runner.Start(job.Id, new FakePassPrompts()).Completion;

        Assert.Equal([(ScriptStatus.Failed, "The rollback timed out."), (ScriptStatus.Failed, "The rollback timed out.")],
            execution!.Scripts.Select(s => (s.Status, s.Error)));
        var saved = workspace.Runner(target).GetExecution(execution.Id)!;
        Assert.Equal((ExecutionResult.Failed, ExecutionResult.Failed), (saved.Result, saved.Passes.Single().Result));
        Assert.Equal("Pass 1 of Execution 1 failed: 2 Scripts failed. First: a.sql", runner.LastError(job.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // after the Pass is recorded, also an error that means "Nothing ran" before it
    public async Task An_unexpected_error_outside_a_script_still_ends_the_pass_and_the_job_keeps_the_error(bool invalidOperation)
    {
        workspace.Script("a.sql", "select 'a'");
        workspace.Script("b.sql", "select 'b'");
        var (runner, job) = DevJob(threads: 1);
        var prompts = new FakePassPrompts
        {
            OnReport = e =>
            {
                if (e.Scripts[0].Status != ScriptStatus.Running) return;
                if (invalidOperation) throw new InvalidOperationException("The screen did not answer.");
                throw new TimeoutException("The screen did not answer.");
            },
        };

        await Assert.ThrowsAnyAsync<Exception>(() => prompts.Started(runner.Start(job.Id, prompts)).Completion);

        var saved = workspace.Runner(target).GetExecution(runner.LastExecution(job.Id)!.Id)!;
        Assert.Equal([(ScriptStatus.Failed, "The screen did not answer."), (ScriptStatus.Cancelled, null)], saved.Scripts.Select(s => (s.Status, s.Error)));
        Assert.Equal((ExecutionResult.Failed, ExecutionResult.Failed), (saved.Result, saved.Passes.Single().Result));
        Assert.Equal("The Pass stopped on an unexpected error. The screen did not answer.", runner.LastError(job.Id));
        await runner.Start(job.Id, new FakePassPrompts()).Completion; // the Job is free again
    }

    [Fact]
    public async Task A_pass_stopped_while_it_signs_in_records_nothing_and_runs_nothing()
    {
        workspace.Script("a.sql", "select 'a'");
        var (runner, job) = DevJob(threads: 1);
        FakePassPrompts prompts = null!;
        prompts = new FakePassPrompts
        {
            OnAskPassword = _ =>
            {
                prompts.Pass.Cancel();
                return new TaskCompletionSource<string?>().Task; // the Sign in dialog stays open: the stop does not wait for it
            },
        };

        var execution = await prompts.Started(runner.Start(job.Id, prompts)).Completion.WaitAsync(TimeSpan.FromSeconds(10));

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
        var prompts = new FakePassPrompts();
        target.ParseError = _ =>
        {
            prompts.Pass.Cancel();
            return null;
        };

        var execution = await prompts.Started(runner.Start(job.Id, prompts)).Completion;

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
        var first = await runner.Start(job.Id, new FakePassPrompts()).Completion;
        target.Executed.Clear();
        FakePassPrompts prompts = null!;
        prompts = new FakePassPrompts
        {
            OnAskPassword = _ =>
            {
                prompts.Pass.Cancel();
                return Task.FromResult<string?>("pw");
            },
        };

        var resumed = await prompts.Started(runner.Resume(first!.Id, prompts)).Completion;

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
        FakePassPrompts prompts = null!;
        prompts = new FakePassPrompts { OnReport = _ => prompts.Pass.Cancel() }; // the first report comes when the Pass is recorded

        var execution = await prompts.Started(runner.Start(job.Id, prompts)).Completion;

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
}

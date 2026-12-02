using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;
using static SqlScriptRunner.Tests.TempWorkspace;

namespace SqlScriptRunner.Tests;

/// <summary>Crash recovery (US-7): a Pass that a crash left in progress ends at the next start.</summary>
public sealed class RecoveryTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public async Task Recovery_marks_running_scripts_interrupted_and_queued_scripts_cancelled_and_ends_the_pass()
    {
        var (job, executionId) = await CrashDuringA();

        var warning = workspace.Runner(target).RecoverInterrupted();

        var runner = workspace.Runner(target);
        var execution = runner.GetExecution(executionId)!;
        Assert.Equal([(ScriptStatus.Failed, "Interrupted"), (ScriptStatus.Cancelled, null), (ScriptStatus.Cancelled, null)],
            execution.Scripts.Select(s => (s.Status, s.Error)));
        Assert.Equal(ExecutionResult.Failed, execution.Result);
        Assert.Equal(ExecutionResult.Failed, execution.Passes.Single().Result);
        Assert.Equal("SQL Script Runner closed unexpectedly last time. In Release 43 on sql01, 1 Script was marked Failed (Interrupted) " +
            "and 2 Scripts were marked Cancelled. The interrupted Scripts may be partly applied.", warning);
        Assert.Equal("Pass 1 of Execution 1 failed: 1 Script failed. First: a.sql", runner.LastError(job.Id));
        Assert.Null(runner.RecoverInterrupted()); // nothing left in progress
        runner.DeleteJob(job.Id); // a record left by a crash never blocks a delete
        Assert.Empty(runner.Jobs());
    }

    [Fact]
    public async Task Resume_after_recovery_reruns_the_interrupted_and_cancelled_scripts()
    {
        var (_, executionId) = await CrashDuringA();
        var runner = workspace.Runner(target);
        runner.RecoverInterrupted();
        target.WhileRunning = _ => Task.CompletedTask;
        target.Executed.Clear();

        var execution = await runner.ResumeAsync(executionId, Password("pw"));

        Assert.Equal(["select 'a'", "select 'b'", "select 'c'"], target.Executed.Select(e => e.Sql));
        Assert.Equal(ExecutionResult.Succeeded, execution!.Result);
        Assert.Equal([PassKind.Start, PassKind.Resume], execution.Passes.Select(p => p.Kind));
    }

    [Fact]
    public async Task Recovery_that_only_cancels_queued_scripts_leaves_an_error_on_the_job()
    {
        workspace.Script("a.sql", "select 'a'");
        workspace.Script("b.sql", "select 'b'");
        var runner = workspace.Runner(target);
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        var job = runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder);
        using var crash = new CrashAtFirstReport();
        // The first report comes when the Pass is recorded, before any Script starts.
        var pass = Task.Run(() => runner.StartAsync(job.Id, Password("pw"), crash));
        await crash.Recorded.Task.WaitAsync(TimeSpan.FromSeconds(10));

        workspace.Runner(target).RecoverInterrupted();

        Assert.Equal("Pass 1 of Execution 1 was interrupted: 2 Scripts were marked Cancelled.", workspace.Runner(target).LastError(job.Id));
        crash.Release.Set();
        await Assert.ThrowsAnyAsync<Exception>(() => pass);
    }

    /// <summary>Holds the Pass at its first report, as if the app had stopped there, and throws when released.</summary>
    private sealed class CrashAtFirstReport : IProgress<Execution>, IDisposable
    {
        public TaskCompletionSource Recorded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();

        public void Report(Execution value)
        {
            Recorded.TrySetResult();
            Release.Wait(TimeSpan.FromSeconds(10));
            throw new InvalidOperationException("The app crashed.");
        }

        public void Dispose() => Release.Dispose();
    }

    [Fact]
    public void Recovery_does_nothing_when_no_pass_was_in_progress()
    {
        Assert.Null(workspace.Runner(target).RecoverInterrupted());
    }

    /// <summary>Starts a Job of a, b and c on one thread and returns while a runs. That Pass never ends, as after a crash.</summary>
    private async Task<(Job Job, long ExecutionId)> CrashDuringA()
    {
        foreach (var name in new[] { "a", "b", "c" })
            workspace.Script($"{name}.sql", $"select '{name}'");
        var crashed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        target.WhileRunning = _ =>
        {
            crashed.TrySetResult();
            return new TaskCompletionSource().Task; // the batch never returns
        };
        var runner = workspace.Runner(target);
        runner.SaveGlobalDefaults(runner.GlobalDefaults() with { Threads = 1 });
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        var job = runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder);
        _ = runner.StartAsync(job.Id, Password("pw"));
        await crashed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        return (job, runner.LastExecution(job.Id)!.Id);
    }
}

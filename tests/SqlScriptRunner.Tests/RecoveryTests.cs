using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;
using static SqlScriptRunner.Tests.TempWorkspace;

namespace SqlScriptRunner.Tests;

/// <summary>
/// Crash recovery (US-7): a Pass that a crash left in progress ends at the next start. <see cref="ExecutionLedgerTests"/> covers how it
/// ends; these tests cover it through <see cref="ScriptRunner.RecoverInterrupted"/>.
/// </summary>
public sealed class RecoveryTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public void Recovery_ends_the_pass_left_in_progress_warns_and_the_job_can_then_be_deleted()
    {
        var (job, executionId) = CrashDuringA();
        var runner = workspace.Runner(target);

        var warning = runner.RecoverInterrupted();

        Assert.Equal("SQL Script Runner closed unexpectedly last time. In Release 43 on sql01, 1 Script was marked Failed (Interrupted) " +
            "and 2 Scripts were marked Cancelled. The interrupted Scripts may be partly applied.", warning);
        var execution = runner.GetExecution(executionId)!;
        Assert.Equal([(ScriptStatus.Failed, "Interrupted"), (ScriptStatus.Cancelled, null), (ScriptStatus.Cancelled, null)],
            execution.Scripts.Select(s => (s.Status, s.Error)));
        Assert.Equal("Pass 1 of Execution 1 failed: 1 Script failed. First: a.sql", runner.LastError(job.Id));
        Assert.Null(runner.RecoverInterrupted()); // nothing left in progress
        runner.DeleteJob(job.Id); // a record left by a crash never blocks a delete
        Assert.Empty(runner.Jobs());
    }

    [Fact]
    public async Task Resume_after_recovery_reruns_the_interrupted_and_cancelled_scripts()
    {
        var (_, executionId) = CrashDuringA();
        var runner = workspace.Runner(target);
        runner.RecoverInterrupted();

        var execution = await runner.ResumeAsync(executionId, Password("pw"));

        Assert.Equal(["select 'a'", "select 'b'", "select 'c'"], target.Executed.Select(e => e.Sql));
        Assert.Equal(ExecutionResult.Succeeded, execution!.Result);
        Assert.Equal([PassKind.Start, PassKind.Resume], execution.Passes.Select(p => p.Kind));
    }

    /// <summary>Records a Pass of a Job of a, b and c, with a running, as a crash leaves it: it never ends.</summary>
    private (Job Job, long ExecutionId) CrashDuringA()
    {
        foreach (var name in new[] { "a", "b", "c" })
            workspace.Script($"{name}.sql", $"select '{name}'");
        var runner = workspace.Runner(target);
        runner.SaveGlobalDefaults(runner.GlobalDefaults() with { Threads = 1 });
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        var job = runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder);
        var pass = new Pass(1, PassKind.Start, DateTimeOffset.UtcNow, Environment.UserName, "deployer", "sql01", "AppDb");
        var record = new ExecutionLedger(new Store(workspace.DatabasePath), TimeProvider.System)
            .Begin(job, connection, ["a.sql", "b.sql", "c.sql"], runner.GlobalDefaults(), pass, null);
        record.Start(0);
        return (job, record.Execution.Id);
    }
}

using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;
using static SqlScriptRunner.Tests.TempWorkspace;

namespace SqlScriptRunner.Tests;

/// <summary>Script failure and Stop on first failure (US-5, US-8).</summary>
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
        // a fails while b runs; b finishes after the failure.
        var aFailed = new TaskCompletionSource();
        target.WhileRunning = async sql =>
        {
            if (sql == "select 'b'") await aFailed.Task.WaitAsync(TimeSpan.FromSeconds(10));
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

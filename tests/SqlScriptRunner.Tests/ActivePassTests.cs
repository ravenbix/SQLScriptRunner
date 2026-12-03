using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests;

/// <summary>The handle of an Active pass: its progress, its stops before and after the Pass is recorded, its messages and its end.</summary>
public sealed class ActivePassTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public async Task Execution_is_null_until_the_pass_is_recorded_then_its_newest_state_and_its_result_once_it_ends()
    {
        workspace.Script("a.sql", "select 'a'");
        var (runner, job) = DevJob();
        var password = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        FakePassPrompts prompts = null!;
        prompts = new FakePassPrompts { OnAskPassword = _ => { asked.SetResult(); return password.Task; } };
        Execution? whileRunning = null;
        target.WhileRunning = _ =>
        {
            whileRunning = prompts.Pass.Execution;
            return Task.CompletedTask;
        };

        var pass = prompts.Started(runner.Start(job.Id, prompts));
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var whileAsked = pass.Execution;
        password.SetResult("pw");
        var execution = await pass.Completion;

        Assert.Null(whileAsked);
        Assert.Equal((ScriptStatus.Running, (ExecutionResult?)null), (whileRunning!.Scripts[0].Status, whileRunning.Result));
        Assert.Equal((execution!.Id, ScriptStatus.Succeeded, ExecutionResult.Succeeded),
            (pass.Execution!.Id, pass.Execution.Scripts[0].Status, pass.Execution.Result));
    }

    [Fact]
    public async Task Force_stop_before_the_pass_is_recorded_records_nothing_and_runs_nothing()
    {
        workspace.Script("a.sql", "select 'a'");
        var (runner, job) = DevJob();
        FakePassPrompts prompts = null!;
        prompts = new FakePassPrompts
        {
            OnAskPassword = _ =>
            {
                prompts.Pass.ForceStop();
                return new TaskCompletionSource<string?>().Task; // the Sign in dialog stays open
            },
        };

        var execution = await prompts.Started(runner.Start(job.Id, prompts)).Completion.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(execution);
        Assert.Null(runner.LastExecution(job.Id));
        Assert.Empty(target.Executed);
        Assert.Null(prompts.Pass.Error);
    }

    [Fact]
    public async Task A_stop_after_the_pass_ended_changes_nothing()
    {
        workspace.Script("a.sql", "select 'a'");
        var (runner, job) = DevJob();
        var prompts = new FakePassPrompts { CollectReports = true };
        var pass = prompts.Started(runner.Start(job.Id, prompts));
        var execution = await pass.Completion;
        var reports = prompts.Reports.Count;

        pass.Cancel();
        pass.ForceStop();

        Assert.Equal(reports, prompts.Reports.Count);
        Assert.Equal(ScriptStatus.Succeeded, runner.GetExecution(execution!.Id)!.Scripts[0].Status);
    }

    [Fact]
    public async Task Messages_are_those_of_the_running_attempt_so_far_and_null_once_it_finished()
    {
        workspace.Script("a.sql", "print 'Step 1'");
        target.Messages = _ => ["Step 1"];
        var (runner, job) = DevJob();
        var prompts = new FakePassPrompts();
        string? whileRunning = null;
        target.WhileRunning = _ =>
        {
            whileRunning = prompts.Pass.Messages("a.sql");
            return Task.CompletedTask;
        };

        var pass = prompts.Started(runner.Start(job.Id, prompts));
        await pass.Completion;

        Assert.Equal("Step 1\n", whileRunning);
        Assert.Null(pass.Messages("a.sql"));
    }

    [Fact]
    public async Task Error_is_the_jobs_error_once_the_pass_ended()
    {
        workspace.Script("a.sql", "select 'a'");
        target.BatchError = _ => "Deploy check failed";
        var (runner, job) = DevJob();

        var failed = runner.Start(job.Id, new FakePassPrompts());
        await failed.Completion;
        target.ConnectError = _ => "Login failed for user 'deployer'.";
        var notConnected = runner.Start(job.Id, new FakePassPrompts());
        await Assert.ThrowsAsync<TargetConnectionException>(() => notConnected.Completion);

        Assert.Equal("Pass 1 of Execution 1 failed: 1 Script failed. First: a.sql", failed.Error);
        Assert.Equal("Nothing ran: the connection failed. Login failed for user 'deployer'.", notConnected.Error);
    }

    private (ScriptRunner Runner, Job Job) DevJob()
    {
        var runner = workspace.Runner(target);
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        return (runner, runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder));
    }
}

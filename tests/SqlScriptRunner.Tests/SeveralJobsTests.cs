using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests;

/// <summary>US-9: several Jobs at once, one Active pass for each Job, and the same-Target warning.</summary>
public sealed class SeveralJobsTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();
    private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource holding = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ScriptRunner runner;
    private readonly Job first;
    private Job second;
    private int batches;

    public SeveralJobsTests()
    {
        workspace.Script("a.sql", "select 1");
        // The first batch, of the first Job, waits until the test releases it.
        target.WhileRunning = _ => Interlocked.Increment(ref batches) == 1 ? Hold() : Task.CompletedTask;
        runner = workspace.Runner(target);
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        first = runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder);
        second = runner.AddJob("Reports", connection.Id, "ReportDb", workspace.ScriptFolder);
    }

    private Task Hold()
    {
        holding.TrySetResult();
        return release.Task;
    }

    public void Dispose()
    {
        release.TrySetResult();
        workspace.Dispose();
    }

    /// <summary>Starts the first Job and waits until its Script runs.</summary>
    private async Task<Task<Execution?>> StartFirstAsync()
    {
        var pass = runner.Start(first.Id, new FakePassPrompts()).Completion;
        await holding.Task.WaitAsync(TimeSpan.FromSeconds(10));
        return pass;
    }

    [Fact]
    public async Task Passes_of_different_jobs_run_at_the_same_time()
    {
        var running = await StartFirstAsync();

        var other = await runner.Start(second.Id, new FakePassPrompts()).Completion;

        Assert.Equal(ExecutionResult.Succeeded, other!.Result);
        Assert.False(running.IsCompleted);
        release.SetResult();
        Assert.Equal(ExecutionResult.Succeeded, (await running)!.Result);
    }

    [Fact]
    public async Task A_pass_on_the_target_of_another_active_pass_warns_and_the_user_can_cancel()
    {
        second = runner.UpdateJob(second with { Database = "AppDb" });
        var running = await StartFirstAsync();
        string? warning = null;

        var other = await runner.Start(second.Id, new FakePassPrompts
        {
            OnConfirmSameTarget = w =>
            {
                warning = w;
                return Task.FromResult(false);
            },
        }).Completion;

        Assert.Null(other);
        Assert.Equal("The Job Release 43 has a Pass in progress on the same Target, sql01, AppDb.", warning);
        Assert.Null(runner.LastExecution(second.Id));
        Assert.Null(runner.LastError(second.Id));
        release.SetResult();
        await running;
    }

    [Fact]
    public async Task A_pass_stopped_while_the_same_target_warning_is_open_records_nothing()
    {
        second = runner.UpdateJob(second with { Database = "AppDb" });
        var running = await StartFirstAsync();
        FakePassPrompts prompts = null!;
        prompts = new FakePassPrompts
        {
            OnConfirmSameTarget = _ =>
            {
                prompts.Pass.Cancel();
                return new TaskCompletionSource<bool>().Task; // the warning stays open
            },
        };

        var other = await prompts.Started(runner.Start(second.Id, prompts)).Completion.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(other);
        Assert.Null(runner.LastExecution(second.Id));
        release.SetResult();
        await running;
    }

    [Fact]
    public async Task After_the_warning_the_user_can_continue()
    {
        // The same Target in another case: the server compares names without case.
        second = runner.UpdateJob(second with { Database = "appdb" });
        target.ServerName = t => t.Database == "appdb" ? "sql01" : "SQL01";
        var running = await StartFirstAsync();
        var warned = false;

        var other = await runner.Start(second.Id, new FakePassPrompts { OnConfirmSameTarget = _ => Task.FromResult(warned = true) }).Completion;

        Assert.True(warned);
        Assert.Equal(ExecutionResult.Succeeded, other!.Result);
        release.SetResult();
        await running;
    }

    [Fact]
    public async Task A_pass_on_another_target_does_not_warn()
    {
        var running = await StartFirstAsync();

        var other = await runner.Start(second.Id, new FakePassPrompts { OnConfirmSameTarget = _ => throw new InvalidOperationException("warned") }).Completion;

        Assert.Equal(ExecutionResult.Succeeded, other!.Result);
        release.SetResult();
        await running;
    }

    [Fact]
    public async Task A_job_has_at_most_one_active_pass_also_while_the_password_is_asked()
    {
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var password = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var signingIn = runner.Start(first.Id, new FakePassPrompts
        {
            OnAskPassword = _ =>
            {
                asked.SetResult();
                return password.Task;
            },
        }).Completion;
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.Start(first.Id, new FakePassPrompts()).Completion);
        Assert.Throws<InvalidOperationException>(() => runner.DeleteJob(first.Id));

        password.SetResult(null); // the user cancels the Sign in dialog
        Assert.Null(await signingIn);
        Assert.Null(runner.LastError(first.Id));
        runner.DeleteJob(first.Id);
        Assert.Equal(["Reports"], runner.Jobs().Select(j => j.Name));
    }
}

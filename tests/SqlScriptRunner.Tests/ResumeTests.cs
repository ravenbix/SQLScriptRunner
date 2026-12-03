using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests;

/// <summary>Resume and Rerun selected (US-7). Each Start, Resume and Rerun selected is a Pass; each try at a Script is an Attempt.</summary>
public sealed class ResumeTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public async Task After_a_restart_resume_runs_only_the_failed_and_cancelled_scripts_and_records_the_pass()
    {
        foreach (var name in new[] { "a", "b", "c" })
            workspace.Script($"{name}.sql", $"select '{name}'");
        var broken = true;
        target.BatchError = sql => broken && sql == "select 'b'" ? "Deploy check failed" : null;
        target.ServerLogin = _ => "deploy_svc";
        var (runner, job) = DevJob();
        var first = await runner.Start(job.Id, new FakePassPrompts()).Completion;
        Assert.Equal([ScriptStatus.Succeeded, ScriptStatus.Failed, ScriptStatus.Cancelled], first!.Scripts.Select(s => s.Status));
        broken = false;
        target.Executed.Clear();

        var restarted = workspace.Runner(target);
        var loaded = restarted.LastExecution(job.Id)!;
        var execution = await restarted.Resume(loaded.Id, new FakePassPrompts()).Completion;

        Assert.Equal(["select 'b'", "select 'c'"], target.Executed.Select(e => e.Sql));
        Assert.Equal([(ScriptStatus.Succeeded, 1), (ScriptStatus.Succeeded, 2), (ScriptStatus.Succeeded, 2)],
            execution!.Scripts.Select(s => (s.Status, s.Pass)));
        Assert.Empty(execution.Scripts[0].EarlierAttempts);
        Assert.Equal([(1, ScriptStatus.Failed, "Line 1 (batch 1): Deploy check failed")],
            execution.Scripts[1].EarlierAttempts.Select(a => (a.Pass, a.Status, a.Error)));
        Assert.Equal([(1, ScriptStatus.Cancelled)], execution.Scripts[2].EarlierAttempts.Select(a => (a.Pass, a.Status)));
        Assert.Equal((first.Id, first.Number, ExecutionResult.Succeeded), (execution.Id, execution.Number, execution.Result));
        var pass = execution.Passes[^1];
        Assert.Equal((2, PassKind.Resume, Environment.UserName, "deploy_svc", ExecutionResult.Succeeded),
            (pass.Number, pass.Kind, pass.OsUser, pass.ServerLogin, pass.Result));
        Assert.Equal(ExecutionResult.Failed, execution.Passes[0].Result);

        var saved = workspace.Runner(target).GetExecution(execution.Id)!;
        Assert.Equal(execution.Scripts.Select(s => (s.Status, s.Pass, s.EarlierAttempts.Count)), saved.Scripts.Select(s => (s.Status, s.Pass, s.EarlierAttempts.Count)));
        Assert.Equal(execution.Passes, saved.Passes);
        Assert.Equal(ExecutionResult.Succeeded, saved.Result);
    }

    [Fact]
    public async Task Rerun_selected_runs_only_the_chosen_failed_or_cancelled_scripts_and_each_rerun_adds_an_attempt()
    {
        foreach (var name in new[] { "a", "b", "c", "d" })
            workspace.Script($"{name}.sql", $"select '{name}'");
        target.BatchError = sql => sql is "select 'b'" or "select 'c'" ? "Deploy check failed" : null;
        var (runner, job) = DevJob(stopOnFailure: false);
        var first = await runner.Start(job.Id, new FakePassPrompts()).Completion;
        target.Executed.Clear();

        // a succeeded, so it is not rerun; d is not chosen.
        var second = await runner.RerunSelected(first!.Id, ["a.sql", "c.sql"], new FakePassPrompts()).Completion;
        var third = await runner.RerunSelected(first.Id, ["c.sql"], new FakePassPrompts()).Completion;

        Assert.Equal(["select 'c'", "select 'c'"], target.Executed.Select(e => e.Sql));
        Assert.Equal([PassKind.Start, PassKind.RerunSelected, PassKind.RerunSelected], third!.Passes.Select(p => p.Kind));
        Assert.Equal([1, 1, 3, 1], third.Scripts.Select(s => s.Pass));
        Assert.Equal([1, 2], third.Scripts[2].EarlierAttempts.Select(a => a.Pass));
        Assert.Equal([ExecutionResult.Failed, ExecutionResult.Failed, ExecutionResult.Failed], third.Passes.Select(p => p.Result));
        Assert.Equal(ScriptStatus.Failed, third.Scripts[2].Status);
        Assert.Equal("Pass 3 of Execution 1 failed: 1 Script failed. First: c.sql", runner.LastError(job.Id));
    }

    [Fact]
    public async Task A_pass_uses_the_recorded_script_list_connection_database_and_settings_even_if_the_job_changed()
    {
        workspace.Script("a.sql", "select 'a'");
        workspace.Script("b.sql", "select 'b'");
        target.BatchError = _ => "Deploy check failed";
        var (runner, job) = DevJob(threads: 1, stopOnFailure: false);
        var first = await runner.Start(job.Id, new FakePassPrompts()).Completion;
        target.BatchError = _ => null;
        target.Executed.Clear();
        workspace.Script("c.sql", "select 'c'");
        var other = runner.AddConnection("Prod", "sql99", "admin", "Other");
        runner.UpdateJob(job with { ConnectionId = other.Id, Database = "Other", FilePattern = "c.sql" });
        runner.SaveGlobalDefaults(runner.GlobalDefaults() with { Threads = 8, StopOnFailure = true });

        var execution = await runner.Resume(first!.Id, new FakePassPrompts()).Completion;

        Assert.Equal(["select 'a'", "select 'b'"], target.Executed.Select(e => e.Sql));
        Assert.All(target.Executed, e => Assert.Equal(new Target("sql01", "AppDb", "deployer", "pw"), e.Target));
        Assert.Equal(["a.sql", "b.sql"], execution!.Scripts.Select(s => s.Path));
        Assert.Equal(new Settings(1, false, true), execution.Settings);
    }

    [Fact]
    public async Task With_validate_before_running_off_a_script_deleted_from_disk_fails_with_a_file_not_found_error()
    {
        workspace.Script("a.sql", "select 'a'");
        target.BatchError = _ => "Deploy check failed";
        var (runner, job) = DevJob();
        runner.SaveGlobalDefaults(runner.GlobalDefaults() with { ValidateBeforeRunning = false });
        var first = await runner.Start(job.Id, new FakePassPrompts()).Completion;
        File.Delete(Path.Combine(workspace.ScriptFolder, "a.sql"));

        var execution = await runner.Resume(first!.Id, new FakePassPrompts()).Completion;

        Assert.Equal((ScriptStatus.Failed, $"File not found: {Path.Combine(workspace.ScriptFolder, "a.sql")}"),
            (execution!.Scripts[0].Status, execution.Scripts[0].Error));
    }

    [Fact]
    public async Task Without_a_remembered_password_each_pass_asks_and_cancelling_runs_nothing()
    {
        workspace.Script("a.sql", "select 'a'");
        target.BatchError = _ => "Deploy check failed";
        var (runner, job) = DevJob();
        var asked = 0;
        var first = await runner.Start(job.Id, new FakePassPrompts { OnAskPassword = _ => { asked++; return Task.FromResult<string?>("pw"); } }).Completion;
        target.Executed.Clear();

        var execution = await runner.Resume(first!.Id, new FakePassPrompts { OnAskPassword = _ => { asked++; return Task.FromResult<string?>(null); } }).Completion;

        Assert.Null(execution);
        Assert.Equal(2, asked);
        Assert.Empty(target.Executed);
        Assert.Single(runner.GetExecution(first.Id)!.Passes);
    }

    [Fact]
    public async Task When_the_connection_changed_after_the_execution_resume_asks_for_the_password_of_the_recorded_login()
    {
        var (runner, first, connection) = await FailedWithSecretStore();
        runner.UpdateConnection(connection with { Server = "SQL02", Login = "sa", PasswordRemembered = true }, "b-pw");
        target.Executed.Clear();
        Connection? asked = null;

        await runner.Resume(first.Id, new FakePassPrompts { OnAskPassword = c => { asked = c; return Task.FromResult<string?>("a-pw"); } }).Completion;

        Assert.Equal(("sql01", "deployer"), (asked?.Server, asked?.Login));
        Assert.Equal(new Target("sql01", "AppDb", "deployer", "a-pw"), Assert.Single(target.Executed).Target);
    }

    [Fact]
    public async Task Resume_uses_the_remembered_password_when_the_connection_differs_only_in_case()
    {
        var (runner, first, connection) = await FailedWithSecretStore();
        runner.UpdateConnection(connection with { Server = "SQL01", Login = "Deployer", PasswordRemembered = true }, "remembered");
        target.Executed.Clear();

        await runner.Resume(first.Id, new FakePassPrompts { OnAskPassword = _ => throw new InvalidOperationException("The password was asked for.") }).Completion;

        Assert.Equal(new Target("sql01", "AppDb", "deployer", "remembered"), Assert.Single(target.Executed).Target);
    }

    [Fact]
    public async Task A_script_whose_finish_fails_to_save_ends_failed_with_the_error_and_resume_runs_it_again()
    {
        workspace.Script("a.sql", "select 'a'");
        workspace.Script("b.sql", "select 'b'");
        var (runner, job) = DevJob(threads: 2);
        var prompts = new FakePassPrompts();
        var (bRunning, locked) = (new TaskCompletionSource(), new TaskCompletionSource());
        // The SQLite file is read-only from the end of a's batch until a's finish failed to save, while b runs.
        target.WhileRunning = async sql =>
        {
            if (sql == "select 'a'")
            {
                await bRunning.Task;
                File.SetAttributes(workspace.DatabasePath, FileAttributes.ReadOnly);
                locked.SetResult();
                return;
            }
            bRunning.SetResult();
            await locked.Task;
            while (prompts.Pass.Messages("a.sql") is not null) await Task.Delay(10);
            File.SetAttributes(workspace.DatabasePath, FileAttributes.Normal);
        };

        await Assert.ThrowsAnyAsync<Exception>(() => prompts.Started(runner.Start(job.Id, prompts)).Completion);

        var ended = runner.LastExecution(job.Id)!;
        Assert.Equal([ScriptStatus.Failed, ScriptStatus.Succeeded], ended.Scripts.Select(s => s.Status));
        Assert.Contains("readonly", ended.Scripts[0].Error);
        Assert.Equal(ExecutionResult.Failed, ended.Result);

        target.WhileRunning = _ => Task.CompletedTask;
        target.Executed.Clear();
        var resumed = await runner.Resume(ended.Id, new FakePassPrompts()).Completion;

        Assert.Equal(["select 'a'"], target.Executed.Select(e => e.Sql));
        Assert.Equal(ExecutionResult.Succeeded, resumed!.Result);
    }

    [Fact]
    public async Task Resume_is_refused_on_an_execution_that_is_not_the_most_recent_or_has_nothing_to_rerun()
    {
        workspace.Script("a.sql", "select 'a'");
        var (runner, job) = DevJob();
        var succeeded = await runner.Start(job.Id, new FakePassPrompts()).Completion;
        target.BatchError = _ => "Deploy check failed";
        var failed = await runner.Start(job.Id, new FakePassPrompts()).Completion;
        var older = await runner.Start(job.Id, new FakePassPrompts()).Completion;
        var latest = await runner.Start(job.Id, new FakePassPrompts()).Completion;

        Assert.Equal([1, 2, 3, 4], new[] { succeeded, failed, older, latest }.Select(e => e!.Number));
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.Resume(older!.Id, new FakePassPrompts()).Completion);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RerunSelected(latest!.Id, ["missing.sql"], new FakePassPrompts()).Completion);
        Assert.Single(runner.GetExecution(older!.Id)!.Passes);
        Assert.NotNull(await runner.Resume(latest!.Id, new FakePassPrompts()).Completion);
    }

    /// <summary>A failed Execution of a.sql, signed in with "a-pw", by a runner with a secret store; and its Connection.</summary>
    private async Task<(ScriptRunner Runner, Execution Failed, Connection Connection)> FailedWithSecretStore()
    {
        workspace.Script("a.sql", "select 'a'");
        target.BatchError = _ => "Deploy check failed";
        var (_, job) = DevJob();
        var runner = workspace.Runner(target, secrets: new FakeSecretStore());
        var failed = await runner.Start(job.Id, new FakePassPrompts("a-pw")).Completion;
        return (runner, failed!, runner.Connections().Single());
    }

    private (ScriptRunner Runner, Job Job) DevJob(int threads = 1, bool stopOnFailure = true)
    {
        var runner = workspace.Runner(target);
        runner.SaveGlobalDefaults(runner.GlobalDefaults() with { Threads = threads, StopOnFailure = stopOnFailure });
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        return (runner, runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder));
    }
}

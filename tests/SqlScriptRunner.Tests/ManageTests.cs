using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests;

/// <summary>US-9: finding and managing Jobs.</summary>
public sealed class ManageTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public async Task Jobs_are_listed_most_recent_activity_first()
    {
        workspace.Script("a.sql", "select 1");
        var runner = workspace.Runner(target);
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        var older = runner.AddJob("Older", connection.Id, "AppDb", workspace.ScriptFolder);
        runner.AddJob("Newer", connection.Id, "AppDb", workspace.ScriptFolder);
        Assert.Equal(["Newer", "Older"], runner.Jobs().Select(j => j.Name));

        await runner.Start(older.Id, new FakePassPrompts()).Completion;

        Assert.Equal(["Older", "Newer"], workspace.Runner(target).Jobs().Select(j => j.Name));
    }

    [Fact]
    public void A_copied_job_has_the_same_definition_under_a_new_name_and_comes_first()
    {
        var (runner, job) = DevJob();
        job = runner.UpdateJob(job with { FilePattern = "*.sql;*.txt", IncludeSubfolders = false, Exclusions = ["a.sql"] });
        runner.AddJob("Other", job.ConnectionId, "AppDb", workspace.ScriptFolder);

        var copy = runner.CopyJob(job.Id, "Release 43 (copy)");

        Assert.NotEqual(job.Id, copy.Id);
        Assert.Equivalent(job with { Id = copy.Id, Name = "Release 43 (copy)" }, copy, strict: true);
        Assert.Equal(["Release 43 (copy)", "Other", "Release 43"], workspace.Runner(target).Jobs().Select(j => j.Name));
    }

    [Fact]
    public async Task Deleting_a_job_deletes_its_history()
    {
        workspace.Script("a.sql", "select 1");
        var (runner, job) = DevJob();
        runner.UpdateJob(job with { Exclusions = ["b.sql"] });
        var other = runner.AddJob("Other", job.ConnectionId, "AppDb", workspace.ScriptFolder);
        var execution = await runner.Start(job.Id, new FakePassPrompts()).Completion;
        var kept = await runner.Start(other.Id, new FakePassPrompts()).Completion;

        runner.DeleteJob(job.Id);

        var reopened = workspace.Runner(target);
        Assert.Equal(["Other"], reopened.Jobs().Select(j => j.Name));
        Assert.Null(reopened.GetExecution(execution!.Id));
        Assert.NotNull(reopened.GetExecution(kept!.Id));
    }

    [Fact]
    public async Task A_job_with_an_active_pass_cannot_be_deleted()
    {
        workspace.Script("a.sql", "select 1");
        var (runner, job) = DevJob();
        Exception? error = null;
        target.BatchError = _ =>
        {
            error = Record.Exception(() => workspace.Runner(target).DeleteJob(job.Id));
            return null;
        };

        var execution = await runner.Start(job.Id, new FakePassPrompts()).Completion;

        Assert.IsType<InvalidOperationException>(error);
        Assert.Equal([job], runner.Jobs());
        Assert.NotNull(runner.GetExecution(execution!.Id));
        runner.DeleteJob(job.Id); // the Pass has ended
        Assert.Empty(runner.Jobs());
    }

    [Fact]
    public async Task When_a_pass_fails_to_start_the_job_keeps_the_error_until_it_is_dismissed()
    {
        workspace.Script("a.sql", "select 1");
        var (runner, job) = DevJob();
        target.ConnectError = _ => "Login failed for user 'deployer'.";

        await Assert.ThrowsAsync<TargetConnectionException>(() => runner.Start(job.Id, new FakePassPrompts()).Completion);
        target.ConnectError = _ => null;
        await runner.Start(job.Id, new FakePassPrompts()).Completion; // a later Pass that succeeds does not clear it

        var reopened = workspace.Runner(target);
        Assert.Equal("Nothing ran: the connection failed. Login failed for user 'deployer'.", reopened.LastError(job.Id));
        reopened.DismissError(job.Id);
        Assert.Null(workspace.Runner(target).LastError(job.Id));
    }

    [Fact]
    public async Task When_a_pass_ends_with_an_error_the_job_keeps_it()
    {
        workspace.Script("a.sql", "select 1");
        workspace.Script("b.sql", "select * from missing");
        workspace.Script("c.sql", "select * from missing");
        var (runner, job) = DevJob();
        // Stop on first failure off, so both failures count whichever Script fails first on the 4 threads.
        job = runner.UpdateJob(job with { Overrides = new(StopOnFailure: false) });
        target.BatchError = sql => sql.Contains("missing") ? "Invalid object name 'missing'." : null;

        await runner.Start(job.Id, new FakePassPrompts()).Completion;

        Assert.Equal("Pass 1 of Execution 1 failed: 2 Scripts failed. First: b.sql", runner.LastError(job.Id));
    }

    [Fact]
    public async Task A_pass_that_succeeds_or_a_cancelled_sign_in_keeps_no_error()
    {
        workspace.Script("a.sql", "select 1");
        var (runner, job) = DevJob();

        await runner.Start(job.Id, new FakePassPrompts(null)).Completion;
        await runner.Start(job.Id, new FakePassPrompts()).Completion;

        Assert.Null(runner.LastError(job.Id));
    }

    private (ScriptRunner Runner, Job Job) DevJob()
    {
        var runner = workspace.Runner(target);
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        return (runner, runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder));
    }
}

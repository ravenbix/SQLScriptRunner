using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests;

/// <summary>US-12: edit and delete a Connection.</summary>
public sealed class ConnectionTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public async Task Editing_a_connection_changes_it_for_every_job_but_not_for_recorded_executions()
    {
        workspace.Script("a.sql", "select 1");
        var (runner, job) = DevJob();
        var before = await runner.StartAsync(job.Id, TempWorkspace.Password("pw"));
        var connection = runner.Connections().Single();

        runner.UpdateConnection(connection with { Name = "Dev 2", Server = "sql09", Login = "admin", DefaultDatabase = "OtherDb", TrustServerCertificate = true });
        var after = await runner.StartAsync(job.Id, TempWorkspace.Password("pw"));

        var reopened = workspace.Runner(target);
        Assert.Equal([new Connection(connection.Id, "Dev 2", "sql09", "admin", "OtherDb", true)], reopened.Connections());
        Assert.Equal([job], reopened.Jobs()); // the default database does not change the Job's database
        Assert.Equal(new Target("sql09", "AppDb", "admin", "pw", true), target.Executed.Last().Target);
        var recorded = reopened.GetExecution(before!.Id)!;
        Assert.Equal(("Dev", "sql01", "AppDb"), (recorded.Connection.Name, recorded.Connection.Server, recorded.Database));
        Assert.Equal(("Dev 2", "sql09", "AppDb"), (after!.Connection.Name, after.Connection.Server, after.Database));
    }

    [Fact]
    public void A_connection_used_by_a_job_cannot_be_deleted()
    {
        var (runner, job) = DevJob();
        var unused = runner.AddConnection("Unused", "sql02", "deployer", "AppDb");

        Assert.Throws<InvalidOperationException>(() => runner.DeleteConnection(job.ConnectionId));
        runner.DeleteConnection(unused.Id);

        Assert.Equal(["Dev"], workspace.Runner(target).Connections().Select(c => c.Name));
    }

    private (ScriptRunner Runner, Job Job) DevJob()
    {
        var runner = workspace.Runner(target);
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        return (runner, runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder));
    }
}

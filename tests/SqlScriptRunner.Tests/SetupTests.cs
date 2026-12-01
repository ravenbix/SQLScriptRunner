using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests;

public sealed class SetupTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public void Connections_and_jobs_are_kept_in_the_local_database()
    {
        var runner = workspace.Runner(target);
        var connection = runner.AddConnection("Dev", "sql01,1433", "deployer", "AppDb");
        var docker = runner.AddConnection("Docker", "localhost", "sa", "master", trustServerCertificate: true);
        var job = runner.AddJob("Release 43", connection.Id, "AppDb_Test", "/deploy/release-43");

        var reopened = workspace.Runner(target);

        Assert.Equal([new Connection(connection.Id, "Dev", "sql01,1433", "deployer", "AppDb"),
            new Connection(docker.Id, "Docker", "localhost", "sa", "master", true)], reopened.Connections().OrderBy(c => c.Id));
        Assert.Equal([new Job(job.Id, "Release 43", connection.Id, "AppDb_Test", "/deploy/release-43")], reopened.Jobs());
        Assert.Null(reopened.LastExecution(job.Id));
    }

    [Fact]
    public void The_most_recently_added_job_is_listed_first()
    {
        var runner = workspace.Runner(target);
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        runner.AddJob("First", connection.Id, "AppDb", "/a");
        runner.AddJob("Second", connection.Id, "AppDb", "/b");

        Assert.Equal(["Second", "First"], runner.Jobs().Select(j => j.Name));
    }
}

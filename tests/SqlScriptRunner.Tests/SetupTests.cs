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
    public void A_saved_job_keeps_every_field_it_shows_on_setup()
    {
        var runner = workspace.Runner(target);
        var dev = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        var docker = runner.AddConnection("Docker", "localhost", "sa", "master");
        var job = runner.AddJob("Release 43", dev.Id, "AppDb", "/a");
        Assert.Equal(("*.sql", true), (job.FilePattern, job.IncludeSubfolders));

        var edited = job with { Name = "Release 44", ConnectionId = docker.Id, Database = "Other", Folder = "/b", FilePattern = "0*.sql", IncludeSubfolders = false };
        runner.UpdateJob(edited);

        Assert.Equal([edited], workspace.Runner(target).Jobs());
    }

    [Fact]
    public async Task A_job_whose_folder_is_not_found_can_be_saved_and_starts_once_the_folder_is_found()
    {
        workspace.Script("a.sql", "select 1");
        var runner = workspace.Runner(target);
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        var job = runner.AddJob("Release 43", connection.Id, "AppDb", Path.Combine(workspace.ScriptFolder, "missing"));
        var asked = false;

        runner.UpdateJob(job with { Name = "Release 43b" });
        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => runner.Start(job.Id, new FakePassPrompts { OnAskPassword = _ => { asked = true; return Task.FromResult<string?>("pw"); } }).Completion);
        Assert.False(asked);

        runner.UpdateJob(job with { Folder = workspace.ScriptFolder });
        var execution = await runner.Start(job.Id, new FakePassPrompts()).Completion;
        Assert.Equal(ExecutionResult.Succeeded, execution!.Result);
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

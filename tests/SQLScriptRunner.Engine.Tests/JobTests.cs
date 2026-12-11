using System;
using System.IO;
using System.Linq;
using Xunit;

namespace SQLScriptRunner.Engine.Tests;

public sealed class JobTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ssrw-tests-");

    private string WorkspacePath => Path.Combine(_folder.FullName, "releases.ssrw");

    public void Dispose() => _folder.Delete(recursive: true);

    private static long AddConnection(Workspace workspace, string name = "Sales UAT") =>
        workspace.SaveConnection(new(0, name, "sql-uat-02.corp.example", "SalesDb_UAT", AuthMode.Sql, "deploy_uat", false, null, false));

    private static object? Scalar(Workspace workspace, string sql)
    {
        using var command = workspace.Connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    [Fact]
    public void A_new_Job_has_the_defaults_of_the_spec()
    {
        var job = new Job(0, "Release", "scripts", 1);

        Assert.Null(job.Parallelism);
        Assert.False(job.FolderByFolder); // "All in parallel"
        Assert.Equal(FailureMode.Stop, job.FailureMode);
        Assert.Equal(2, job.DeadlockRetryCount);
        Assert.Null(job.TimeLimitMinutes);
        Assert.Equal(50, job.FileSizeLimitMb);
        Assert.Equal("windows-1252", job.FallbackEncoding);
    }

    [Fact]
    public void A_saved_Job_is_in_the_Workspace_after_a_reopen()
    {
        var scripts = Path.Combine(_folder.FullName, "scripts");
        Job release, nightly;
        using (var workspace = Workspace.Create(WorkspacePath))
        {
            var connection = AddConnection(workspace);
            release = new Job(0, "Release", scripts, connection, 4, true, FailureMode.Continue, 0, 30, 10, "utf-16");
            release = release with { Id = workspace.SaveJob(release) };
            nightly = new Job(0, "Nightly", scripts, connection);
            nightly = nightly with { Id = workspace.SaveJob(nightly) };
        }

        using var reopened = Workspace.Open(WorkspacePath);

        Assert.Equal([nightly, release], reopened.Jobs()); // in name order
    }

    [Fact]
    public void A_save_of_a_Job_with_an_ID_changes_that_Job()
    {
        using var workspace = Workspace.Create(WorkspacePath);
        var connection = AddConnection(workspace);
        var id = workspace.SaveJob(new(0, "Release", _folder.FullName, connection));
        var changed = new Job(id, "Release 2", Path.Combine(_folder.FullName, "b"), AddConnection(workspace, "Other"), 8);

        Assert.Equal(id, workspace.SaveJob(changed));

        Assert.Equal([changed], workspace.Jobs());
    }

    [Fact]
    public void The_script_folder_is_stored_relative_to_the_Workspace_file()
    {
        using var workspace = Workspace.Create(WorkspacePath);
        var folder = Path.Combine(_folder.FullName, "release", "2026.12");

        workspace.SaveJob(new(0, "Release", folder, AddConnection(workspace)));

        Assert.Equal("release/2026.12", Scalar(workspace, "SELECT script_folder FROM job"));
        Assert.Equal(folder, workspace.Jobs().Single().ScriptFolder);
    }

    [Fact]
    public void A_relative_script_folder_is_relative_to_the_Workspace_file()
    {
        using var workspace = Workspace.Create(WorkspacePath);

        workspace.SaveJob(new(0, "Release", "scripts", AddConnection(workspace)));

        Assert.Equal(Path.Combine(_folder.FullName, "scripts"), workspace.Jobs().Single().ScriptFolder);
    }

    [Fact]
    public void A_Job_delete_removes_its_Runs()
    {
        using var workspace = Workspace.Create(WorkspacePath);
        var connection = AddConnection(workspace);
        var id = workspace.SaveJob(new(0, "Release", "scripts", connection));
        var other = workspace.SaveJob(new(0, "Other", "scripts", connection));
        Assert.False(workspace.HasRuns(id));
        using (var run = workspace.Connection.CreateCommand())
        {
            run.CommandText = $"""
                INSERT INTO run (job_id, connection_id, server, database, script_folder, folder_by_folder, machine_name,
                  display_warning, parallelism, failure_mode, deadlock_retry_count, fallback_encoding, created_at)
                VALUES ({id}, {connection}, 's', 'd', 'scripts', 0, 'm', 0, 1, 'stop', 2, 'windows-1252', 0)
                """;
            run.ExecuteNonQuery();
        }

        Assert.True(workspace.HasRuns(id));
        Assert.False(workspace.HasRuns(other));

        workspace.DeleteJob(id);

        Assert.Equal(["Other"], workspace.Jobs().Select(j => j.Name));
        Assert.Equal(0L, Scalar(workspace, "SELECT count(*) FROM run"));
        Assert.Equal(1, workspace.JobCount(connection));
    }

    [Fact]
    public void The_fallback_encodings_are_all_code_pages_that_dotnet_supplies()
    {
        var names = ScriptFileReader.FallbackEncodings;

        Assert.Contains("windows-1252", names);
        Assert.Contains("ibm850", names);
        Assert.Contains("utf-8", names);
        Assert.True(names.Count > 100);
        Assert.Equal(names.Order(StringComparer.OrdinalIgnoreCase), names);
    }
}

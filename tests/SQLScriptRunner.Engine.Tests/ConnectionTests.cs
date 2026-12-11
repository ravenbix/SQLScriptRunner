using System;
using System.IO;
using System.Linq;
using Xunit;

namespace SQLScriptRunner.Engine.Tests;

public sealed class ConnectionTests : IDisposable
{
    private static readonly Connection SalesUat = new(
        0, "Sales UAT", "sql-uat-02.corp.example", "SalesDb_UAT", AuthMode.Sql, "deploy_uat",
        DisplayWarning: true, DefaultParallelism: 4, TrustServerCertificate: true);

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ssrw-tests-");

    private string WorkspacePath => Path.Combine(_folder.FullName, "releases.ssrw");

    public void Dispose() => _folder.Delete(recursive: true);

    private static void Execute(Workspace workspace, string sql)
    {
        using var command = workspace.Connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void A_saved_Connection_is_in_the_Workspace_after_a_reopen()
    {
        long id;
        using (var workspace = Workspace.Create(WorkspacePath))
        {
            id = workspace.SaveConnection(SalesUat);
            workspace.SaveConnection(new(0, "Reference data", "refdata.database.example", "RefData", AuthMode.Entra, null, false, null, false));
        }

        using var reopened = Workspace.Open(WorkspacePath);

        Assert.Equal(
            [
                new(id + 1, "Reference data", "refdata.database.example", "RefData", AuthMode.Entra, null, false, null, false),
                SalesUat with { Id = id },
            ],
            reopened.Connections()); // in name order
    }

    [Fact]
    public void The_keystore_setting_of_a_Connection_starts_off_and_stays_through_a_save_and_a_reopen()
    {
        long id;
        using (var workspace = Workspace.Create(WorkspacePath))
        {
            id = workspace.SaveConnection(SalesUat);
            Assert.False(workspace.UsesKeystore(id));

            workspace.SetUseKeystore(id, true);
            workspace.SaveConnection(SalesUat with { Id = id, Name = "Sales UAT 2" });
        }

        using var reopened = Workspace.Open(WorkspacePath);
        Assert.True(reopened.UsesKeystore(id));

        reopened.SetUseKeystore(id, false);
        Assert.False(reopened.UsesKeystore(id));
    }

    [Fact]
    public void A_save_of_a_Connection_with_an_ID_changes_that_Connection()
    {
        using var workspace = Workspace.Create(WorkspacePath);
        var id = workspace.SaveConnection(SalesUat);
        var changed = new Connection(id, "Sales test", "sql-test", "SalesDb_Test", AuthMode.Windows, null, false, null, false);

        Assert.Equal(id, workspace.SaveConnection(changed));

        Assert.Equal([changed], workspace.Connections());
    }

    [Fact]
    public void A_deleted_Connection_goes_from_the_list_and_its_old_Runs_stay()
    {
        using var workspace = Workspace.Create(WorkspacePath);
        var id = workspace.SaveConnection(SalesUat);
        var other = workspace.SaveConnection(SalesUat with { Name = "Other" });
        // An old Run of a Job that changed its Connection.
        Execute(workspace, $"""
            INSERT INTO job (id, name, script_folder, connection_id) VALUES (1, 'Release', 'scripts', {other});
            INSERT INTO run (job_id, connection_id, server, database, script_folder, folder_by_folder, machine_name,
              display_warning, parallelism, failure_mode, deadlock_retry_count, fallback_encoding, created_at)
            VALUES (1, {id}, 's', 'd', 'scripts', 0, 'm', 0, 1, 'stop', 2, 'windows-1252', 0)
            """);

        workspace.DeleteConnection(id);

        Assert.Equal(["Other"], workspace.Connections().Select(c => c.Name));
        using var command = workspace.Connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM run JOIN connection ON connection.id = run.connection_id";
        Assert.Equal(1L, command.ExecuteScalar());
    }

    [Fact]
    public void The_Job_count_of_a_Connection_is_the_number_of_Jobs_that_use_it()
    {
        using var workspace = Workspace.Create(WorkspacePath);
        var used = workspace.SaveConnection(SalesUat);
        var free = workspace.SaveConnection(SalesUat with { Name = "Free" });
        Execute(workspace, $"""
            INSERT INTO job (name, script_folder, connection_id) VALUES ('A', 'a', {used});
            INSERT INTO job (name, script_folder, connection_id) VALUES ('B', 'b', {used})
            """);

        Assert.Equal(2, workspace.JobCount(used));
        Assert.Equal(0, workspace.JobCount(free));
    }

    [Fact]
    public void A_delete_of_a_Connection_that_a_Job_uses_is_refused()
    {
        using var workspace = Workspace.Create(WorkspacePath);
        var id = workspace.SaveConnection(SalesUat);
        Execute(workspace, $"INSERT INTO job (name, script_folder, connection_id) VALUES ('A', 'a', {id})");

        Assert.Throws<InvalidOperationException>(() => workspace.DeleteConnection(id));

        Assert.Single(workspace.Connections());
    }
}

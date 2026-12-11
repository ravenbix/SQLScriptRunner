using System;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Xunit;

namespace SQLScriptRunner.Engine.Tests;

public sealed class WorkspaceTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ssrw-tests-");

    private string WorkspacePath => Path.Combine(_folder.FullName, "releases.ssrw");

    public void Dispose() => _folder.Delete(recursive: true);

    private static long Scalar(Workspace workspace, string sql)
    {
        using var command = workspace.Connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static void Execute(Workspace workspace, string sql)
    {
        using var command = workspace.Connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void A_new_Workspace_has_the_seven_tables_and_the_default_settings()
    {
        using var workspace = Workspace.Create(WorkspacePath);

        Assert.NotEqual(Guid.Empty, workspace.Id);
        Assert.Equal(2, workspace.DefaultParallelism);
        Assert.Equal(20, workspace.HistoryRunCount);

        using var command = workspace.Connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_schema WHERE type = 'table' ORDER BY name";
        using var reader = command.ExecuteReader();
        var tables = reader.Cast<System.Data.IDataRecord>().Select(row => row.GetString(0)).ToArray();
        Assert.Equal(
            ["connection", "job", "run", "run_message", "run_note", "run_script", "workspace_setting"],
            tables);
    }

    [Fact]
    public void A_Workspace_is_a_WAL_SQLite_file_with_a_schema_version_and_an_application_id()
    {
        using var workspace = Workspace.Create(WorkspacePath);

        using var command = workspace.Connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode";
        Assert.Equal("wal", command.ExecuteScalar());
        Assert.Equal(1, Scalar(workspace, "PRAGMA synchronous")); // 1 = NORMAL
        Assert.Equal(1, Scalar(workspace, "PRAGMA user_version"));
        Assert.Equal(0x53535257, Scalar(workspace, "PRAGMA application_id")); // "SSRW"
    }

    [Fact]
    public void Create_refuses_a_file_name_without_the_ssrw_extension()
    {
        Assert.Throws<ArgumentException>(() => Workspace.Create(Path.Combine(_folder.FullName, "releases.db")));
    }

    [Fact]
    public void Create_refuses_a_file_that_exists()
    {
        Workspace.Create(WorkspacePath).Dispose();

        Assert.Throws<IOException>(() => Workspace.Create(WorkspacePath));
    }

    [Fact]
    public void An_opened_Workspace_has_the_ID_and_the_settings_that_Create_gave_it()
    {
        Guid id;
        using (var created = Workspace.Create(WorkspacePath))
        {
            id = created.Id;
        }

        using var workspace = Workspace.Open(WorkspacePath);

        Assert.Equal(id, workspace.Id);
        Assert.Equal(2, workspace.DefaultParallelism);
        Assert.Equal(20, workspace.HistoryRunCount);
        Assert.Equal(1, Scalar(workspace, "PRAGMA synchronous"));
        Assert.Null(workspace.UpgradeBackupPath);
    }

    [Fact]
    public void Open_refuses_a_SQLite_file_that_is_not_a_Workspace()
    {
        using (var other = new SqliteConnection($"Data Source={WorkspacePath};Pooling=False"))
        {
            other.Open();
            using var command = other.CreateCommand();
            command.CommandText = "CREATE TABLE t (id INTEGER)";
            command.ExecuteNonQuery();
        }

        Assert.Throws<InvalidDataException>(() => Workspace.Open(WorkspacePath));
    }
}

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

    [Fact]
    public void An_open_Workspace_holds_the_lock_file_and_a_clean_close_leaves_one_file()
    {
        using (Workspace.Create(WorkspacePath))
        {
            Assert.True(File.Exists(WorkspacePath + ".lock"));
        }

        Assert.Equal(["releases.ssrw"], _folder.GetFiles().Select(file => file.Name));
    }

    [Fact]
    public void Open_reports_lock_held_after_about_one_second_when_the_Workspace_is_open()
    {
        using var first = Workspace.Create(WorkspacePath);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Throws<WorkspaceLockedException>(() => Workspace.Open(WorkspacePath));

        Assert.InRange(watch.ElapsedMilliseconds, 800, 5000);
    }

    [Fact]
    public void Open_gets_the_lock_when_it_becomes_free_in_the_retry_time()
    {
        var first = Workspace.Create(WorkspacePath);
        var close = System.Threading.Tasks.Task.Delay(300, TestContext.Current.CancellationToken)
            .ContinueWith(_ => first.Dispose(), TestContext.Current.CancellationToken);

        using var second = Workspace.Open(WorkspacePath);

        Assert.Equal(first.Id, second.Id);
        Assert.True(close.IsCompletedSuccessfully);
    }

    [Fact]
    public void Open_gives_the_OS_error_when_the_lock_file_cannot_be_created()
    {
        Workspace.Create(WorkspacePath).Dispose();
        Directory.CreateDirectory(WorkspacePath + ".lock");

        Assert.Throws<UnauthorizedAccessException>(() => Workspace.Open(WorkspacePath));
    }

    [Fact]
    public void A_lock_file_left_by_a_crash_does_no_harm()
    {
        Workspace.Create(WorkspacePath).Dispose();
        File.WriteAllBytes(WorkspacePath + ".lock", []);

        using var workspace = Workspace.Open(WorkspacePath);

        Assert.Equal(2, workspace.DefaultParallelism);
    }

    private static readonly string[] NextVersion =
        [.. WorkspaceSchema.Migrations, "ALTER TABLE job ADD COLUMN added_in_the_next_version TEXT"];

    private const string JobHasTheNewColumn =
        "SELECT count(*) FROM pragma_table_info('job') WHERE name = 'added_in_the_next_version'";

    // 2026-12-11 14:30:15 local time.
    private sealed class FixedTime : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => new(2026, 12, 11, 14, 30, 15, TimeSpan.Zero);
    }

    [Fact]
    public void Open_refuses_a_Workspace_with_a_newer_schema_version()
    {
        Workspace.Create(WorkspacePath).Dispose();
        Workspace.Open(WorkspacePath, NextVersion, TimeProvider.System).Dispose();

        Assert.Throws<WorkspaceVersionException>(() => Workspace.Open(WorkspacePath));

        using var workspace = Workspace.Open(WorkspacePath, NextVersion, TimeProvider.System);
        Assert.Equal(2, Scalar(workspace, "PRAGMA user_version"));
    }

    [Fact]
    public void Open_makes_the_Upgrade_backup_and_then_upgrades_an_older_Workspace()
    {
        Guid id;
        using (var created = Workspace.Create(WorkspacePath))
        {
            id = created.Id;
            Assert.Null(created.UpgradeBackupPath);
        }

        var backupPath = Path.Combine(_folder.FullName, "releases.backup-v1-20261211-143015.ssrw");
        using (var upgraded = Workspace.Open(WorkspacePath, NextVersion, new FixedTime()))
        {
            Assert.Equal(backupPath, upgraded.UpgradeBackupPath);
            Assert.Equal(2, Scalar(upgraded, "PRAGMA user_version"));
            Assert.Equal(1, Scalar(upgraded, JobHasTheNewColumn));
        }

        using var backup = Workspace.Open(backupPath);
        Assert.Equal(id, backup.Id);
        Assert.Equal(1, Scalar(backup, "PRAGMA user_version"));
        Assert.Equal(0, Scalar(backup, JobHasTheNewColumn));
    }

    [Fact]
    public void A_backup_failure_stops_the_upgrade_and_leaves_the_Workspace_unchanged()
    {
        Workspace.Create(WorkspacePath).Dispose();
        // VACUUM INTO fails when its target file has content.
        File.WriteAllText(Path.Combine(_folder.FullName, "releases.backup-v1-20261211-143015.ssrw"), "in the way");

        Assert.Throws<SqliteException>(() => Workspace.Open(WorkspacePath, NextVersion, new FixedTime()));

        using var workspace = Workspace.Open(WorkspacePath);
        Assert.Equal(1, Scalar(workspace, "PRAGMA user_version"));
        Assert.Equal(0, Scalar(workspace, JobHasTheNewColumn));
    }
}

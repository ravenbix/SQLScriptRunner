using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace SQLScriptRunner.Engine;

/// <summary>One open Workspace file. Dispose it to close the Workspace.</summary>
public sealed class Workspace : IDisposable
{
    public const string FileExtension = ".ssrw";

    private const int ApplicationId = 0x53535257; // "SSRW"

    private readonly FileStream _lock;

    private Workspace(string path, bool create, IReadOnlyList<string> migrations, TimeProvider time)
    {
        FilePath = Path.GetFullPath(path);
        _lock = TakeLock(path);
        if (create && File.Exists(path))
        {
            _lock.Dispose();
            throw new IOException($"The file '{path}' exists already.");
        }

        try
        {
            Connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
                ForeignKeys = true,
                Pooling = false, // a pooled connection keeps the file open after the close
            }.ToString());
            Connection.Open();

            if (create)
            {
                Execute($"PRAGMA application_id = {ApplicationId}");
            }
            else if (Scalar("PRAGMA application_id") != ApplicationId)
            {
                throw new InvalidDataException($"'{path}' is not a SQL Script Runner Workspace.");
            }

            var version = (int)Scalar("PRAGMA user_version");
            if (version > migrations.Count)
            {
                throw new WorkspaceVersionException(path);
            }

            Execute("PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL");

            if (!create && version < migrations.Count)
            {
                // The Upgrade backup. A failure here stops the open before the first migration.
                var backupPath = Path.Combine(
                    Path.GetDirectoryName(Path.GetFullPath(path))!,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{Path.GetFileNameWithoutExtension(path)}.backup-v{version}-{time.GetLocalNow():yyyyMMdd-HHmmss}{FileExtension}"));
                using var backup = Connection.CreateCommand();
                backup.CommandText = "VACUUM INTO $path";
                backup.Parameters.AddWithValue("$path", backupPath);
                try
                {
                    backup.ExecuteNonQuery();
                }
                catch (SqliteException e)
                {
                    throw new IOException($"The Upgrade backup '{backupPath}' failed. The Workspace is unchanged. {e.Message}", e);
                }

                UpgradeBackupPath = backupPath;
            }

            for (; version < migrations.Count; version++)
            {
                using var transaction = Connection.BeginTransaction();
                Execute($"{migrations[version]}; PRAGMA user_version = {version + 1}");
                transaction.Commit();
            }

            if (create)
            {
                Execute($"INSERT INTO workspace_setting (id, workspace_id) VALUES (1, '{Guid.NewGuid()}')");
            }

            // Crash repair. This instance has the lock, so each running Script belongs to a dead process.
            Execute("UPDATE run_script SET state = 'interrupted' WHERE state = 'running'");

            using var command = Connection.CreateCommand();
            command.CommandText = "SELECT workspace_id, default_parallelism, history_run_count FROM workspace_setting";
            using var reader = command.ExecuteReader();
            reader.Read();
            Id = Guid.Parse(reader.GetString(0));
            DefaultParallelism = reader.GetInt32(1);
            HistoryRunCount = reader.GetInt32(2);
        }
        catch
        {
            Connection?.Dispose();
            if (create)
            {
                File.Delete(path);
            }

            _lock.Dispose();
            throw;
        }
    }

    /// <summary>The one connection to the Workspace file. Use the sync API on an engine thread.</summary>
    public SqliteConnection Connection { get; } = null!; // null only when the constructor fails

    /// <summary>The full path of the Workspace file, as the caller gave it (links are not resolved).</summary>
    public string FilePath { get; }

    public Guid Id { get; }

    public int DefaultParallelism { get; private set; }

    public int HistoryRunCount { get; private set; }

    /// <summary>The Upgrade backup that this open made, or null when the open did no upgrade.</summary>
    public string? UpgradeBackupPath { get; }

    /// <summary>Makes a new Workspace file and opens it.</summary>
    public static Workspace Create(string path)
    {
        if (!string.Equals(Path.GetExtension(path), FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"A Workspace file must have the extension {FileExtension}.", nameof(path));
        }

        return new Workspace(path, create: true, WorkspaceSchema.Migrations, TimeProvider.System);
    }

    public static Workspace Open(string path) => Open(path, WorkspaceSchema.Migrations, TimeProvider.System);

    internal static Workspace Open(string path, IReadOnlyList<string> migrations, TimeProvider time) =>
        new(path, create: false, migrations, time);

    /// <summary>Stores the Workspace settings. Deletes no Run: the prune occurs at the start of the next Run of each Job.</summary>
    public void SaveSettings(int defaultParallelism, int historyRunCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(defaultParallelism, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(historyRunCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(historyRunCount, 1000);
        Execute(string.Create(
            CultureInfo.InvariantCulture,
            $"UPDATE workspace_setting SET default_parallelism = {defaultParallelism}, history_run_count = {historyRunCount}"));
        DefaultParallelism = defaultParallelism;
        HistoryRunCount = historyRunCount;
    }

    /// <summary>A clean close: SQLite merges the -wal file into the Workspace, and the lock file goes.</summary>
    public void Dispose()
    {
        Connection.Dispose();
        _lock.Dispose();
    }

    // The open handle is the lock, not the file. The OS releases it when the process dies.
    private static FileStream TakeLock(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // shortcut: on Linux and macOS, DeleteOnClose unlinks the file by name, so an instance that opens
                // the lock file during a close of a different instance can hold a lock on a file with no name.
                // Upgrade to a compare of the file identity after the lock if two instances ever get the lock.
                return new FileStream(
                    path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException held) when (held.GetType() == typeof(IOException))
            {
                // A sharing violation is a plain IOException. Windows can be slow to release the lock of a dead process.
                if (attempt == 10)
                {
                    throw new WorkspaceLockedException(path, held);
                }

                Thread.Sleep(100);
            }
        }
    }

    private void Execute(string sql)
    {
        using var command = Connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private long Scalar(string sql)
    {
        using var command = Connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }
}

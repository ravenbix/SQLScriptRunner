using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

namespace SQLScriptRunner.Engine;

/// <summary>One open Workspace file. Dispose it to close the Workspace.</summary>
public sealed class Workspace : IDisposable
{
    public const string FileExtension = ".ssrw";

    private const int ApplicationId = 0x53535257; // "SSRW"

    private Workspace(string path, bool create, IReadOnlyList<string> migrations)
    {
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

            Execute("PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL");

            for (var version = (int)Scalar("PRAGMA user_version"); version < migrations.Count; version++)
            {
                using var transaction = Connection.BeginTransaction();
                Execute($"{migrations[version]}; PRAGMA user_version = {version + 1}");
                transaction.Commit();
            }

            if (create)
            {
                Execute($"INSERT INTO workspace_setting (id, workspace_id) VALUES (1, '{Guid.NewGuid()}')");
            }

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
            Dispose();
            throw;
        }
    }

    /// <summary>The one connection to the Workspace file. Use the sync API on an engine thread.</summary>
    public SqliteConnection Connection { get; } = null!;

    public Guid Id { get; }

    public int DefaultParallelism { get; }

    public int HistoryRunCount { get; }

    /// <summary>The Upgrade backup that this open made, or null when the open did no upgrade.</summary>
    public string? UpgradeBackupPath { get; }

    /// <summary>Makes a new Workspace file and opens it.</summary>
    public static Workspace Create(string path)
    {
        if (!string.Equals(Path.GetExtension(path), FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"A Workspace file must have the extension {FileExtension}.", nameof(path));
        }

        if (File.Exists(path))
        {
            throw new IOException($"The file '{path}' exists already.");
        }

        try
        {
            return new Workspace(path, create: true, WorkspaceSchema.Migrations);
        }
        catch
        {
            File.Delete(path);
            throw;
        }
    }

    public static Workspace Open(string path) => Open(path, WorkspaceSchema.Migrations);

    internal static Workspace Open(string path, IReadOnlyList<string> migrations) =>
        new(path, create: false, migrations);

    /// <summary>A clean close: SQLite merges the -wal file into the Workspace and removes it.</summary>
    public void Dispose() => Connection?.Dispose();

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

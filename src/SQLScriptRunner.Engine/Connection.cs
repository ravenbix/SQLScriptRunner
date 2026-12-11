using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace SQLScriptRunner.Engine;

public enum AuthMode { Sql, Entra, Windows }

/// <summary>
/// A saved target. Never contains a password. <paramref name="Id"/> is 0 until the first save.
/// <paramref name="Login"/> is the SQL Server login or the Entra account hint.
/// A null <paramref name="DefaultParallelism"/> uses the Workspace setting.
/// </summary>
public sealed record Connection(
    long Id, string Name, string Server, string Database, AuthMode AuthMode, string? Login,
    bool DisplayWarning, int? DefaultParallelism, bool TrustServerCertificate);

/// <summary>
/// The Connections of a Workspace. These calls use <see cref="Workspace.Connection"/> directly:
/// do not call them while a Run is active (the writer of the Run engine owns the Workspace then).
/// </summary>
public static class WorkspaceConnections
{
    /// <summary>The Connections that are not deleted, in name order.</summary>
    public static IReadOnlyList<Connection> Connections(this Workspace workspace)
    {
        using var command = workspace.Connection.CreateCommand();
        command.CommandText =
            "SELECT id, name, server, database, auth_mode, login, display_warning, default_parallelism, trust_server_certificate "
            + "FROM connection WHERE deleted_at IS NULL ORDER BY name COLLATE NOCASE, id";
        using var reader = command.ExecuteReader();
        var connections = new List<Connection>();
        while (reader.Read())
        {
            connections.Add(new(
                reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                Enum.Parse<AuthMode>(reader.GetString(4), ignoreCase: true),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetBoolean(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7),
                reader.GetBoolean(8)));
        }

        return connections;
    }

    /// <summary>Adds the Connection when its ID is 0. If not, changes the Connection with that ID. Gives the ID.</summary>
    public static long SaveConnection(this Workspace workspace, Connection connection)
    {
        using var command = workspace.Connection.CreateCommand();
        command.CommandText = connection.Id == 0
            ? "INSERT INTO connection (name, server, database, auth_mode, login, display_warning, default_parallelism, trust_server_certificate) "
              + "VALUES ($name, $server, $database, $auth, $login, $warning, $parallelism, $trust) RETURNING id"
            : "UPDATE connection SET name = $name, server = $server, database = $database, auth_mode = $auth, login = $login, "
              + "display_warning = $warning, default_parallelism = $parallelism, trust_server_certificate = $trust "
              + "WHERE id = $id AND deleted_at IS NULL RETURNING id";
        command.Parameters.AddWithValue("$id", connection.Id);
        command.Parameters.AddWithValue("$name", connection.Name);
        command.Parameters.AddWithValue("$server", connection.Server);
        command.Parameters.AddWithValue("$database", connection.Database);
        command.Parameters.AddWithValue("$auth", connection.AuthMode.ToString().ToLowerInvariant());
        command.Parameters.AddWithValue("$login", (object?)connection.Login ?? DBNull.Value);
        command.Parameters.AddWithValue("$warning", connection.DisplayWarning);
        command.Parameters.AddWithValue("$parallelism", (object?)connection.DefaultParallelism ?? DBNull.Value);
        command.Parameters.AddWithValue("$trust", connection.TrustServerCertificate);
        return command.ExecuteScalar() as long?
            ?? throw new InvalidOperationException($"The Workspace has no Connection with the ID {connection.Id}.");
    }

    /// <summary>The number of Jobs that use the Connection.</summary>
    public static int JobCount(this Workspace workspace, long connectionId)
    {
        using var command = workspace.Connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM job WHERE connection_id = $id";
        command.Parameters.AddWithValue("$id", connectionId);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    /// <summary>A soft delete: the Connection goes from the list, and its old Runs stay readable.</summary>
    public static void DeleteConnection(this Workspace workspace, long connectionId)
    {
        using var command = workspace.Connection.CreateCommand();
        // One statement, so that a Job cannot get the Connection between the check and the delete.
        command.CommandText = "UPDATE connection SET deleted_at = $now WHERE id = $id AND deleted_at IS NULL "
            + "AND NOT EXISTS (SELECT 1 FROM job WHERE connection_id = $id)";
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$id", connectionId);
        if (command.ExecuteNonQuery() == 0 && workspace.JobCount(connectionId) > 0)
        {
            throw new InvalidOperationException("A Job uses this Connection.");
        }
    }
}

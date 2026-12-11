using System;
using System.Collections.Generic;
using System.IO;

namespace SQLScriptRunner.Engine;

public enum FailureMode { Stop, Continue }

/// <summary>
/// A saved definition: a script folder, a Connection and settings. <paramref name="Id"/> is 0 until the first save.
/// <paramref name="ScriptFolder"/> is a full path when it comes from the Workspace.
/// A null <paramref name="Parallelism"/> uses the Connection default. <paramref name="FallbackEncoding"/> is the name of a code page.
/// </summary>
public sealed record Job(
    long Id, string Name, string ScriptFolder, long ConnectionId, int? Parallelism = null, bool FolderByFolder = false,
    FailureMode FailureMode = FailureMode.Stop, int DeadlockRetryCount = 2, int? TimeLimitMinutes = null,
    int FileSizeLimitMb = 50, string FallbackEncoding = "windows-1252");

/// <summary>
/// The Jobs of a Workspace. These calls use <see cref="Workspace.Connection"/> directly:
/// do not call them while a Run is active (the writer of the Run engine owns the Workspace then).
/// </summary>
public static class WorkspaceJobs
{
    /// <summary>The Jobs, in name order.</summary>
    public static IReadOnlyList<Job> Jobs(this Workspace workspace)
    {
        using var command = workspace.Connection.CreateCommand();
        command.CommandText =
            "SELECT id, name, script_folder, connection_id, parallelism, folder_by_folder, failure_mode, deadlock_retry_count, "
            + "time_limit_minutes, file_size_limit_mb, fallback_encoding FROM job ORDER BY name COLLATE NOCASE, id";
        using var reader = command.ExecuteReader();
        var jobs = new List<Job>();
        while (reader.Read())
        {
            jobs.Add(new(
                reader.GetInt64(0), reader.GetString(1), workspace.ScriptFolderPath(reader.GetString(2)), reader.GetInt64(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4),
                reader.GetBoolean(5),
                Enum.Parse<FailureMode>(reader.GetString(6), ignoreCase: true),
                reader.GetInt32(7),
                reader.IsDBNull(8) ? null : reader.GetInt32(8),
                reader.GetInt32(9), reader.GetString(10)));
        }

        return jobs;
    }

    /// <summary>The full path of a script folder. A relative path is relative to the folder of the Workspace file.</summary>
    public static string ScriptFolderPath(this Workspace workspace, string scriptFolder) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(scriptFolder, WorkspaceFolder(workspace)));

    /// <summary>Adds the Job when its ID is 0. If not, changes the Job with that ID. Gives the ID.</summary>
    public static long SaveJob(this Workspace workspace, Job job)
    {
        // Relative where possible (not possible across Windows drives), with "/", so that the Workspace and its
        // script folders can move together, also to a different OS.
        var folder = Path.GetRelativePath(WorkspaceFolder(workspace), workspace.ScriptFolderPath(job.ScriptFolder));
        if (!Path.IsPathRooted(folder))
        {
            folder = folder.Replace(Path.DirectorySeparatorChar, '/');
        }

        using var command = workspace.Connection.CreateCommand();
        command.CommandText = job.Id == 0
            ? "INSERT INTO job (name, script_folder, connection_id, parallelism, folder_by_folder, failure_mode, "
              + "deadlock_retry_count, time_limit_minutes, file_size_limit_mb, fallback_encoding) "
              + "VALUES ($name, $folder, $connection, $parallelism, $byFolder, $failure, $retry, $limit, $size, $encoding) RETURNING id"
            : "UPDATE job SET name = $name, script_folder = $folder, connection_id = $connection, parallelism = $parallelism, "
              + "folder_by_folder = $byFolder, failure_mode = $failure, deadlock_retry_count = $retry, "
              + "time_limit_minutes = $limit, file_size_limit_mb = $size, fallback_encoding = $encoding "
              + "WHERE id = $id RETURNING id";
        command.Parameters.AddWithValue("$id", job.Id);
        command.Parameters.AddWithValue("$name", job.Name);
        command.Parameters.AddWithValue("$folder", folder);
        command.Parameters.AddWithValue("$connection", job.ConnectionId);
        command.Parameters.AddWithValue("$parallelism", (object?)job.Parallelism ?? DBNull.Value);
        command.Parameters.AddWithValue("$byFolder", job.FolderByFolder);
        command.Parameters.AddWithValue("$failure", job.FailureMode.ToString().ToLowerInvariant());
        command.Parameters.AddWithValue("$retry", job.DeadlockRetryCount);
        command.Parameters.AddWithValue("$limit", (object?)job.TimeLimitMinutes ?? DBNull.Value);
        command.Parameters.AddWithValue("$size", job.FileSizeLimitMb);
        command.Parameters.AddWithValue("$encoding", job.FallbackEncoding);
        return command.ExecuteScalar() as long?
            ?? throw new InvalidOperationException($"The Workspace has no Job with the ID {job.Id}.");
    }

    public static bool HasRuns(this Workspace workspace, long jobId)
    {
        using var command = workspace.Connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM run WHERE job_id = $id)";
        command.Parameters.AddWithValue("$id", jobId);
        return (long)command.ExecuteScalar()! != 0;
    }

    /// <summary>Deletes the Job and, by cascade, its Runs.</summary>
    public static void DeleteJob(this Workspace workspace, long jobId)
    {
        using var command = workspace.Connection.CreateCommand();
        command.CommandText = "DELETE FROM job WHERE id = $id";
        command.Parameters.AddWithValue("$id", jobId);
        command.ExecuteNonQuery();
    }

    private static string WorkspaceFolder(Workspace workspace) => Path.GetDirectoryName(workspace.FilePath)!;
}

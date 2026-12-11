using System;
using System.Collections.Generic;

namespace SQLScriptRunner.Engine;

/// <summary>
/// A Run of a Job. <paramref name="Counts"/> has the number of Scripts in each state, with <see cref="ScriptState"/>
/// as the index. The times are Unix milliseconds, UTC. <paramref name="EndedAt"/> is the end of the last Script that ended.
/// <paramref name="MachineName"/> is the machine of the last start of the Run.
/// </summary>
public sealed record RunSummary(long JobId, long RunId, long CreatedAt, long? EndedAt, int[] Counts, string MachineName);

/// <summary>One Script of a Run, as it is stored. The times are Unix milliseconds, UTC.</summary>
public sealed record RunScript(string Path, ScriptState State, long? StartedAt, long? EndedAt);

/// <summary>
/// A part of the Run snapshot. <paramref name="ScriptFolder"/> is a full path. <paramref name="MachineName"/> is the machine
/// of the last start or Resume.
/// </summary>
public sealed record RunSnapshot(RunTarget Target, string ScriptFolder, bool FolderByFolder, string MachineName);

/// <summary>
/// The Runs of a Workspace, for the UI. These calls use <see cref="Workspace.Connection"/> directly:
/// call them through <see cref="RunEngine.WorkspaceAsync{T}"/> while an engine has the Workspace.
/// </summary>
public static class WorkspaceRuns
{
    /// <summary>The Latest Run of each Job that has a Run, or of one Job.</summary>
    public static IReadOnlyList<RunSummary> LatestRuns(this Workspace workspace, long? jobId = null) => Summaries(
        workspace, "r.id = (SELECT id FROM run WHERE job_id = r.job_id ORDER BY created_at DESC, id DESC LIMIT 1) AND ($job IS NULL OR r.job_id = $job)",
        jobId);

    /// <summary>Each Run of the Job, newest first.</summary>
    public static IReadOnlyList<RunSummary> Runs(this Workspace workspace, long jobId) => Summaries(workspace, "r.job_id = $job", jobId);

    private static List<RunSummary> Summaries(Workspace workspace, string where, long? jobId)
    {
        using var command = workspace.Connection.CreateCommand();
        command.CommandText =
            $"""
            SELECT r.job_id, r.id, r.created_at, s.state, COUNT(s.id), MAX(s.ended_at), r.machine_name
            FROM run r LEFT JOIN run_script s ON s.run_id = r.id
            WHERE {where}
            GROUP BY r.id, s.state
            ORDER BY r.created_at DESC, r.id DESC
            """;
        command.Parameters.AddWithValue("$job", (object?)jobId ?? DBNull.Value);
        using var reader = command.ExecuteReader();
        var runs = new List<RunSummary>();
        while (reader.Read())
        {
            if (runs.Count == 0 || runs[^1].RunId != reader.GetInt64(1))
            {
                runs.Add(new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), null, new int[Enum.GetValues<ScriptState>().Length], reader.GetString(6)));
            }

            if (!reader.IsDBNull(3)) // a Run with no Scripts has one row with no state
            {
                var run = runs[^1];
                run.Counts[(int)State(reader.GetString(3))] = reader.GetInt32(4);
                if (!reader.IsDBNull(5) && reader.GetInt64(5) > (run.EndedAt ?? 0))
                {
                    runs[^1] = run with { EndedAt = reader.GetInt64(5) };
                }
            }
        }

        return runs;
    }

    /// <summary>The values of a Run that a Resume keeps (the target, the script folder and Folder-by-folder mode), and its machine.</summary>
    public static RunSnapshot Snapshot(this Workspace workspace, long runId)
    {
        using var command = workspace.Connection.CreateCommand();
        command.CommandText = "SELECT connection_id, server, database, login, script_folder, folder_by_folder, machine_name FROM run WHERE id = $run";
        command.Parameters.AddWithValue("$run", runId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            throw new ArgumentException($"There is no Run with the ID {runId}.", nameof(runId));
        return new(
            new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3)),
            workspace.ScriptFolderPath(reader.GetString(4)), reader.GetBoolean(5), reader.GetString(6));
    }

    /// <summary>The Scripts of a Run, in Script order.</summary>
    public static IReadOnlyList<RunScript> RunScripts(this Workspace workspace, long runId)
    {
        using var command = workspace.Connection.CreateCommand();
        command.CommandText = "SELECT path, state, started_at, ended_at FROM run_script WHERE run_id = $run ORDER BY ordinal";
        command.Parameters.AddWithValue("$run", runId);
        using var reader = command.ExecuteReader();
        var scripts = new List<RunScript>();
        while (reader.Read())
        {
            scripts.Add(new(
                reader.GetString(0), State(reader.GetString(1)),
                reader.IsDBNull(2) ? null : reader.GetInt64(2), reader.IsDBNull(3) ? null : reader.GetInt64(3)));
        }

        return scripts;
    }

    internal static ScriptState State(string stored) => Enum.Parse<ScriptState>(stored.Replace("_", "", StringComparison.Ordinal), ignoreCase: true);
}

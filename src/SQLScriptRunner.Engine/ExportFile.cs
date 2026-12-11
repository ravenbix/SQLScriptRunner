using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SQLScriptRunner.Engine;

/// <summary>
/// The Export file: Connections and Jobs as JSON, for transfer to a different Workspace.
/// It never contains a password, a Workspace setting or Run history.
/// Do not call this while a Run is active (the writer of the Run engine owns the Workspace then).
/// </summary>
public static class WorkspaceExport
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>The text of an Export file with the Jobs, their Connections and the Connections of the two ID lists.</summary>
    public static string ExportFile(this Workspace workspace, IEnumerable<long> jobIds, IEnumerable<long> connectionIds)
    {
        var jobIdSet = jobIds.ToHashSet();
        var jobs = workspace.Jobs().Where(j => jobIdSet.Contains(j.Id)).ToList();
        // A Job export always includes its Connection.
        var connectionIdSet = connectionIds.Concat(jobs.Select(j => j.ConnectionId)).ToHashSet();
        // The key is local to the file. Connections() gives no soft-deleted Connection.
        var keys = workspace.Connections().Where(c => connectionIdSet.Contains(c.Id))
            .Select((connection, index) => (connection, key: $"c{index + 1}")).ToList();

        // Jobs() gives the full path. The file holds the path as stored.
        var storedFolders = new Dictionary<long, string>();
        using (var command = workspace.Connection.CreateCommand())
        {
            command.CommandText = "SELECT id, script_folder FROM job";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                storedFolders[reader.GetInt64(0)] = reader.GetString(1);
        }

        var file = new JsonObject
        {
            ["format"] = "sqlscriptrunner-export",
            ["version"] = 1,
            ["connections"] = new JsonArray([.. keys.Select(k => new JsonObject
            {
                ["key"] = k.key,
                ["name"] = k.connection.Name,
                ["server"] = k.connection.Server,
                ["database"] = k.connection.Database,
                ["authMode"] = k.connection.AuthMode.ToString().ToLowerInvariant(),
                ["login"] = k.connection.Login,
                ["displayWarning"] = k.connection.DisplayWarning,
                ["defaultParallelism"] = k.connection.DefaultParallelism,
                ["trustServerCertificate"] = k.connection.TrustServerCertificate,
            })]),
            ["jobs"] = new JsonArray([.. jobs.Select(j => new JsonObject
            {
                ["name"] = j.Name,
                ["connectionKey"] = keys.First(k => k.connection.Id == j.ConnectionId).key,
                ["scriptFolder"] = storedFolders[j.Id],
                ["parallelism"] = j.Parallelism,
                ["folderByFolder"] = j.FolderByFolder,
                ["failureMode"] = j.FailureMode.ToString().ToLowerInvariant(),
                ["deadlockRetryCount"] = j.DeadlockRetryCount,
                ["timeLimitMinutes"] = j.TimeLimitMinutes,
                ["fileSizeLimitMb"] = j.FileSizeLimitMb,
                ["fallbackEncoding"] = j.FallbackEncoding,
            })]),
        };
        return file.ToJsonString(Indented);
    }
}

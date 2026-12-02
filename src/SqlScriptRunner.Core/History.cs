using System.Globalization;
using System.Text;

namespace SqlScriptRunner.Core;

// The history of a Job's Executions: list, delete and CSV export (US-8, US-9).
public sealed partial class ScriptRunner
{
    /// <summary>The Job's Executions, newest first, with every Pass and Attempt but without messages: see <see cref="GetExecution"/>.</summary>
    public IReadOnlyList<Execution> Executions(long jobId) =>
        // shortcut: one query per Execution; read them in one query if a Job with hundreds of Executions opens slowly.
        store.ExecutionIds(jobId).Select(id => store.GetExecution(id, messages: false)).OfType<Execution>().ToList();

    /// <summary>Deletes the Execution and its history. The caller asks the user to confirm first.</summary>
    /// <exception cref="InvalidOperationException">The Execution has an Active pass; nothing is deleted.</exception>
    public void DeleteExecution(long executionId)
    {
        if (store.GetExecution(executionId, messages: false) is { } execution && !store.DeleteExecutions(execution.JobId, executionId))
            throw new InvalidOperationException("The Execution has a Pass in progress. Delete it after the Pass ends.");
    }

    /// <summary>Deletes every Execution of the Job. The caller asks the user to confirm first.</summary>
    /// <exception cref="InvalidOperationException">An Execution of the Job has an Active pass; nothing is deleted.</exception>
    public void DeleteExecutions(long jobId)
    {
        if (!store.DeleteExecutions(jobId, null))
            throw new InvalidOperationException("An Execution of the Job has a Pass in progress. Nothing is deleted. Delete them after the Pass ends.");
    }

    /// <summary>
    /// The Execution as CSV, one row for each Attempt, with a header row and CRLF line breaks. Scripts whose latest Attempt failed come
    /// first, then by path; each Script's Attempts oldest first. Start times are local with their UTC offset; durations are in seconds.
    /// </summary>
    /// <exception cref="InvalidOperationException">The Execution is not found.</exception>
    public string ExportCsv(long executionId)
    {
        var execution = store.GetExecution(executionId, messages: false) ?? throw new InvalidOperationException("The Execution is not found.");
        var (connection, _, filePattern) = store.Recorded(executionId);
        var job = store.Jobs(execution.JobId).Single().Name;
        var csv = new StringBuilder();
        Row("Job", "Server", "Server name (@@SERVERNAME)", "Database (DB_NAME())", "File pattern", "Pass", "OS user", "Server login",
            "Script", "Attempt", "Status", "Start time", "Duration (s)", "Error");
        var scripts = execution.Scripts.OrderBy(s => s.Status != ScriptStatus.Failed).ThenBy(s => s.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var script in scripts)
            foreach (var (attempt, number) in script.EarlierAttempts.Append(script).Select((a, i) => (a, i + 1)))
            {
                var pass = execution.Passes.Single(p => p.Number == attempt.Pass);
                Row(job, connection.Server, pass.ServerName, pass.DatabaseName, filePattern, $"{pass.Number}", pass.OsUser, pass.ServerLogin,
                    script.Path, $"{number}", $"{attempt.Status}",
                    attempt.StartedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture) ?? "",
                    attempt.Duration?.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) ?? "", attempt.Error ?? "");
            }
        return csv.ToString();

        void Row(params string[] fields) => csv.AppendJoin(',', fields.Select(CsvField)).Append("\r\n");
    }

    /// <summary>
    /// One CSV field. A value that starts with =, +, -, @, tab or CR gets a leading ' so a spreadsheet shows it as text and never runs
    /// it as a formula. A value with a comma, quote or line break is quoted, with quotes doubled.
    /// </summary>
    public static string CsvField(string value)
    {
        if (value is [ '=' or '+' or '-' or '@' or '\t' or '\r', ..]) value = "'" + value;
        return value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }
}

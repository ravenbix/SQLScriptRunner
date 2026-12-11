using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SQLScriptRunner.Engine;

/// <summary>
/// One result of Validate: a Validate error or a Validate warning.
/// <paramref name="Path"/> is the relative path of the Script, null for a result of the script folder.
/// <paramref name="Line"/> is the file line, null for a result of the whole file.
/// A result of the server phase adds the number of the Batch in its Script and the SQL Server error number.
/// </summary>
public sealed record ValidateResult(
    bool IsError, string? Path, int? Line, string Message, int? Batch = null, int? ErrorNumber = null)
{
    /// <summary>
    /// The path with the line, for example "a/b.sql:12". A server result adds ", Batch 2, error 102".
    /// Empty for a result of the script folder.
    /// </summary>
    public string Location =>
        (Line is null ? Path ?? "" : string.Create(CultureInfo.InvariantCulture, $"{Path}:{Line}"))
        + (Batch is null ? "" : string.Create(CultureInfo.InvariantCulture, $", Batch {Batch}, error {ErrorNumber}"));
}

/// <summary>The results of one Validate, in Script order, with the errors before the warnings in each Script.</summary>
public sealed record ValidateReport(int ScriptsChecked, IReadOnlyList<ValidateResult> Results)
{
    /// <summary>The server phase came to its end. False is "Syntax not checked": not a pass.</summary>
    public bool SyntaxChecked { get; init; }

    public int ErrorCount { get; } = Results.Count(r => r.IsError);

    public int WarningCount => Results.Count - ErrorCount;

    public int ScriptsWithErrors { get; } = Results.Where(r => r.IsError && r.Path is not null).Select(r => r.Path).Distinct().Count();
}

public static class Validate
{
    /// <summary>
    /// The local phase: discovery, the size check, the decode and the Splitter scans. It uses no connection and executes nothing.
    /// <paramref name="progress"/> gets the number of the Script in work and the Script count, on the thread of the caller.
    /// <paramref name="only"/>: for a Resume and a rerun-failed-only, the relative paths of the Scripts that will run. Null checks
    /// the full script folder.
    /// </summary>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public static ValidateReport Local(
        Job job, Action<int, int>? progress = null, CancellationToken cancel = default, IReadOnlyList<string>? only = null)
    {
        ScriptDiscoveryResult discovery;
        try
        {
            discovery = Find(job, only);
        }
        catch (DirectoryNotFoundException)
        {
            return new(0, [new(true, null, null, $"Script folder not found: {job.ScriptFolder}")]);
        }

        var results = discovery.Unreadable.Select(path => new ValidateResult(true, null, null, $"Not readable: {path}")).ToList();
        if (discovery.Scripts.Count == 0)
            results.Add(new(true, null, null, "The script folder has no Scripts"));

        var conflicts = discovery.Conflicts.SelectMany(group => group).ToHashSet(StringComparer.Ordinal);
        var codePage = ScriptFileReader.CodePage(job.FallbackEncoding);
        for (var i = 0; i < discovery.Scripts.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(i + 1, discovery.Scripts.Count);
            var script = discovery.Scripts[i];
            var errors = new List<ValidateResult>();
            var warnings = new List<ValidateResult>();
            void Add(bool isError, int? line, string message) =>
                (isError ? errors : warnings).Add(new(isError, script.RelativePath, line, message));

            if (conflicts.Contains(script.RelativePath))
                Add(true, null, "A different Script has this path with a different case or normalisation form");

            try
            {
                if (new FileInfo(script.FullPath).Length > job.FileSizeLimitMb * 1024L * 1024L)
                {
                    Add(true, null, $"The file is larger than the file size limit of the Job ({job.FileSizeLimitMb} MB)");
                }
                else
                {
                    var text = ScriptFileReader.Read(script.FullPath, codePage);
                    if (text.UsedFallbackEncoding)
                        Add(false, null, $"File decoded with the fallback encoding ({job.FallbackEncoding})");
                    var split = Splitter.Split(text.Text);
                    foreach (var finding in split.Findings)
                        Add(!finding.IsWarning, finding.Line, finding.Message);
                    if (split.Batches.Count == 0 && errors.Count == 0)
                        Add(false, null, "Script has no Batches");
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The file was readable at discovery and is not now.
                Add(true, null, $"Not readable: {e.Message}");
            }

            results.AddRange(errors);
            results.AddRange(warnings);
        }

        return new(discovery.Scripts.Count, results);
    }

    /// <summary>
    /// The server phase: the server checks the syntax of each Batch, one time also for <c>GO n</c>, on the connection of
    /// <paramref name="session"/>. Nothing executes. It skips each Script with an error in <paramref name="local"/>.
    /// The result is <paramref name="local"/> with no change when the connection fails or drops. <paramref name="only"/> is the
    /// scope of <see cref="Local"/>.
    /// </summary>
    /// <exception cref="OperationCanceledException">The token was cancelled. The cancel closes the connection.</exception>
    public static async Task<ValidateReport> ServerAsync(
        Job job, ValidateReport local, IExecutorSession session, Action<int, int>? progress = null, CancellationToken cancel = default,
        IReadOnlyList<string>? only = null)
    {
        ScriptDiscoveryResult discovery;
        try
        {
            discovery = Find(job, only);
        }
        catch (DirectoryNotFoundException)
        {
            return local;
        }

        // The close can wait for the network: not on the thread that cancels.
        using var abort = cancel.Register(() => Task.Run(session.Abort));

        // True: the server took the Batch and gave no error.
        async Task<bool> Set(string batch)
        {
            cancel.ThrowIfCancellationRequested();
            var errors = await session.CheckSyntaxAsync(batch).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            return errors is { Count: 0 };
        }

        // NOEXEC is the second guard (ADR 0002): a Batch that sets PARSEONLY off must still execute nothing.
        if (!await Set("SET NOEXEC ON").ConfigureAwait(false) || !await Set("SET PARSEONLY ON").ConfigureAwait(false))
            return local;

        var withLocalError = local.Results.Where(r => r.IsError && r.Path is not null).Select(r => r.Path).ToHashSet(StringComparer.Ordinal);
        var codePage = ScriptFileReader.CodePage(job.FallbackEncoding);
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        var results = new List<ValidateResult>();
        for (var i = 0; i < discovery.Scripts.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(i + 1, discovery.Scripts.Count);
            var script = discovery.Scripts[i];
            order.TryAdd(script.RelativePath, i);
            if (withLocalError.Contains(script.RelativePath))
                continue;

            // The file can be different from the file of the local phase. With an error now, its Batches are not reliable.
            IReadOnlyList<Batch>? batches = null;
            try
            {
                var split = Splitter.Split(ScriptFileReader.Read(script.FullPath, codePage).Text);
                if (split.Findings.All(finding => finding.IsWarning))
                    batches = split.Batches;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }

            if (batches is null)
            {
                results.Add(new(true, script.RelativePath, null, "The file changed during Validate. Do Validate again."));
                continue;
            }

            // The option stays on the connection, and a Script can set it off.
            if (batches.Count > 0 && !await Set("SET QUOTED_IDENTIFIER ON").ConfigureAwait(false))
                return local;

            for (var b = 0; b < batches.Count; b++)
            {
                cancel.ThrowIfCancellationRequested();
                var errors = await session.CheckSyntaxAsync(batches[b].Text).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                if (errors is null)
                    return local;

                foreach (var error in errors)
                {
                    var (isError, message) = error switch
                    {
                        { Number: 911 or 916 } => (false,
                            $"Database '{DatabaseName(error)}' does not exist or the login has no access. The rest of this Batch was not checked."),
                        { Class: 15 } => (true, error.Message),
                        _ => (false, string.Create(CultureInfo.InvariantCulture, $"The server could not check this Batch (error {error.Number})")),
                    };
                    results.Add(new(
                        isError, script.RelativePath, error.Line > 0 ? batches[b].Line + error.Line - 1 : null, message, b + 1, error.Number));
                }
            }
        }

        // Script order, with the errors before the warnings in each Script. The sort is stable.
        return new(
            local.ScriptsChecked,
            [
                .. local.Results.Concat(results)
                    .OrderBy(r => r.Path is null ? -1 : order.GetValueOrDefault(r.Path, int.MaxValue)).ThenBy(r => !r.IsError),
            ])
        {
            SyntaxChecked = true,
        };
    }

    // A Resume does no discovery: it reads the stored paths in the script folder, as the Run engine does.
    private static ScriptDiscoveryResult Find(Job job, IReadOnlyList<string>? only) =>
        only is null ? ScriptDiscovery.Discover(job.ScriptFolder)
        : Directory.Exists(job.ScriptFolder) ? new([.. only.Select(path => new DiscoveredScript(path, Path.Combine(job.ScriptFolder, path)))], [], [])
        : throw new DirectoryNotFoundException();

    // Error 911 has the name in single quotation marks. Error 916 has the login, then the name, in double quotation marks.
    // shortcut: a name that contains the quotation mark, or a server message in a different form, gives a wrong name or "?".
    private static string DatabaseName(ServerError error)
    {
        var quote = error.Number == 911 ? '\'' : '"';
        var end = error.Message.LastIndexOf(quote);
        var start = end > 0 ? error.Message.LastIndexOf(quote, end - 1) : -1;
        return start < 0 ? "?" : error.Message[(start + 1)..end];
    }
}

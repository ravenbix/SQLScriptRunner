using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace SQLScriptRunner.Engine;

/// <summary>
/// One result of Validate: a Validate error or a Validate warning.
/// <paramref name="Path"/> is the relative path of the Script, null for a result of the script folder.
/// <paramref name="Line"/> is the file line, null for a result of the whole file.
/// </summary>
public sealed record ValidateResult(bool IsError, string? Path, int? Line, string Message)
{
    /// <summary>The path with the line, for example "a/b.sql:12". Empty for a result of the script folder.</summary>
    public string Location => Line is null ? Path ?? "" : string.Create(CultureInfo.InvariantCulture, $"{Path}:{Line}");
}

/// <summary>The results of one Validate, in Script order, with the errors before the warnings in each Script.</summary>
public sealed record ValidateReport(int ScriptsChecked, IReadOnlyList<ValidateResult> Results)
{
    public int ErrorCount { get; } = Results.Count(r => r.IsError);

    public int WarningCount => Results.Count - ErrorCount;

    public int ScriptsWithErrors { get; } = Results.Where(r => r.IsError && r.Path is not null).Select(r => r.Path).Distinct().Count();
}

public static class Validate
{
    /// <summary>
    /// The local phase: discovery, the size check, the decode and the Splitter scans. It uses no connection and executes nothing.
    /// <paramref name="progress"/> gets the number of the Script in work and the Script count, on the thread of the caller.
    /// </summary>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public static ValidateReport Local(Job job, Action<int, int>? progress = null, CancellationToken cancel = default)
    {
        ScriptDiscoveryResult discovery;
        try
        {
            discovery = ScriptDiscovery.Discover(job.ScriptFolder);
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
}

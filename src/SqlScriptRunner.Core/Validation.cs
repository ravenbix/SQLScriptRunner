namespace SqlScriptRunner.Core;

/// <summary>A Validation of a Job: each Script in run order, Valid or Invalid. It is not an Execution and is not recorded.</summary>
public sealed record Validation(DateTimeOffset ValidatedAt, IReadOnlyList<ScriptValidation> Scripts)
{
    public int Valid => Scripts.Count(s => s.IsValid);
    public int Invalid => Scripts.Count - Valid;
}

/// <summary>One Script of a Validation. Error is null when it is Valid; else the reason, with where it happened.</summary>
public sealed record ScriptValidation(string Path, string? Error)
{
    public bool IsValid => Error is null;
}

/// <summary>Validate before running is on and a Script that the Pass would run is Invalid. No Execution and no Pass is recorded.</summary>
public sealed class ValidationFailedException(Validation validation) : InvalidOperationException(
    $"{validation.Invalid} Script{(validation.Invalid == 1 ? " is" : "s are")} invalid. First: {validation.Scripts.First(s => !s.IsValid).Path}")
{
    public Validation Validation { get; } = validation;
}

// Validate (US-10, ADR-0003): the Connection, the files and the syntax, with saved values. It changes nothing.
public sealed partial class ScriptRunner
{
    /// <summary>
    /// Validates the Job with its saved values: signs in like <see cref="StartAsync"/>, then reads each Script of its
    /// <see cref="ScriptList"/> and checks the syntax of each batch on the server, which executes nothing. Available at any time, also
    /// during an Active pass. Returns null when the user cancels the password prompt, or <paramref name="cancellationToken"/> stops it,
    /// also while the prompt is open.
    /// </summary>
    /// <exception cref="InvalidOperationException">No Script matches.</exception>
    /// <exception cref="DirectoryNotFoundException">The Job's folder is not found.</exception>
    /// <exception cref="TargetConnectionException">The connection failed, or the Connection has a <see cref="Connection.Warning"/>.</exception>
    public async Task<Validation?> ValidateAsync(long jobId, Func<Connection, Task<string?>> askPassword, CancellationToken cancellationToken = default)
    {
        var job = store.Jobs(jobId).Single();
        var paths = ScriptList(job);
        if (paths.Count == 0) throw new InvalidOperationException($"No script matches the file pattern {job.FilePattern}.");
        try
        {
            if (await SignInAsync(store.Connections(job.ConnectionId).Single(), job.Database, askPassword, cancellationToken) is not { } target)
                return null;
            await using var session = await targetDatabase.ConnectAsync(target, cancellationToken);
            return await ValidateAsync(session, job.Folder, paths, cancellationToken);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            return null; // stopped, whatever the stop interrupted
        }
    }

    /// <summary>Validates the Scripts in the session, one after another. Each Script stops at its first Invalid batch.</summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> stopped it.</exception>
    private async Task<Validation> ValidateAsync(ITargetSession session, string folder, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var scripts = new List<ScriptValidation>();
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            scripts.Add(new ScriptValidation(path, await ValidateScriptAsync(session, Path.Combine(folder, path), cancellationToken)));
        }
        return new Validation(time.GetUtcNow(), scripts);
    }

    private static async Task<string?> ValidateScriptAsync(ITargetSession session, string path, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var batch in ScriptFile.Split(await ScriptFile.ReadAsync(path, cancellationToken)))
            {
                // A batch that turns PARSEONLY off would execute during a Validation, so it is never sent (ADR-0003).
                if (ScriptFile.ParseOnlyLine(batch.Sql) is { } line)
                    return $"Line {batch.StartLine + line - 1} (batch {batch.Number}): PARSEONLY is not allowed in a Script. Validate never sends this batch.";
                if (await session.ParseBatchAsync(batch.Sql, cancellationToken) is { } failure) return batch.ErrorText(failure);
            }
            return null;
        }
        catch (NotSupportedException ex)
        {
            return ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex is FileNotFoundException or DirectoryNotFoundException ? $"File not found: {path}" : ex.Message;
        }
    }
}

using System;
using System.Threading.Tasks;

namespace SQLScriptRunner.Engine;

/// <summary>The Executor seam. The engine opens one session for each Script.</summary>
public interface IExecutor
{
    /// <summary>Opens a new connection to the target. An exception here is an error before the first Batch.</summary>
    Task<IExecutorSession> OpenAsync(RunTarget target);
}

public interface IExecutorSession : IAsyncDisposable
{
    Task<ScriptOutcome> RunAsync(ScriptSource script, IMessageSink messages);

    /// <summary>Closes the connection. Never a cancel.</summary>
    void Abort();
}

/// <summary>The target of a Run, from the Run snapshot.</summary>
public sealed record RunTarget(long ConnectionId, string Server, string Database, string? Login);

/// <summary>The fallback code page is for a file with no BOM that is not valid UTF-8.</summary>
public sealed record ScriptSource(string RelativePath, string FullPath, int FallbackCodePage = 1252);

public abstract record ScriptOutcome
{
    private ScriptOutcome()
    {
    }

    /// <summary>The SHA-256 hash of the file that the session read. Null when the session read no file.</summary>
    public byte[]? Hash { get; init; }

    public sealed record Succeeded : ScriptOutcome;

    /// <summary>Batch 0 means an error before the first Batch.</summary>
    public sealed record Failed(int ErrorNumber, int Severity, int Batch, int Line, int GoRepetition) : ScriptOutcome;

    /// <summary>The connection broke and the server sent no error.</summary>
    public sealed record ConnectionLost : ScriptOutcome;
}

public sealed record ScriptMessage(int Batch, int Line, int Number, int Severity, string Text);

/// <summary>Takes the messages and the rows-affected counts of one attempt of one Script.</summary>
public interface IMessageSink
{
    void Message(ScriptMessage message);

    void RowsAffected(int batch, long count);
}

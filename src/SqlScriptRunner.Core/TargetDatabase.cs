namespace SqlScriptRunner.Core;

/// <summary>
/// Where and how to sign in to the target database. Windows sign-in uses no login and no password.
/// TrustServerCertificate accepts a server certificate that no trusted authority signed.
/// </summary>
public sealed record Target(string Server, string Database, string Login, string Password, bool TrustServerCertificate = false,
    SignIn SignIn = SignIn.SqlLogin)
{
    // Keep the password out of logs and debugger output.
    public override string ToString() => $"{(SignIn == SignIn.Windows ? "Windows sign-in" : Login)}@{Server}/{Database}";
}

/// <summary>The database that scripts run against. Each session is its own database session.</summary>
public interface ITargetDatabase
{
    /// <exception cref="TargetConnectionException">The connection or sign-in failed.</exception>
    Task<ITargetSession> ConnectAsync(Target target, CancellationToken cancellationToken = default);
}

public interface ITargetSession : IAsyncDisposable
{
    /// <summary>
    /// Runs one batch with no time limit and discards its result sets. Returns its error, or null when the batch
    /// succeeds. PRINT, informational messages and "(n rows affected)" go to onMessage, in order, as they arrive.
    /// Cancelling stops the batch on the server and throws OperationCanceledException; the session stays usable for rollback.
    /// </summary>
    Task<BatchFailure?> ExecuteBatchAsync(string sql, Action<string>? onMessage = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks the syntax of one batch on the server with <c>SET PARSEONLY ON</c>, so it executes nothing. Returns its error, or null when
    /// the syntax is valid. The caller never sends a batch that uses PARSEONLY itself (ADR-0003). Later batches execute as usual.
    /// </summary>
    Task<BatchFailure?> ParseBatchAsync(string sql, CancellationToken cancellationToken = default);

    /// <summary>
    /// Rolls back the transaction that this session's batches left open, if any, so it holds no locks. Returns true when one was
    /// open. A session whose connection is broken has none.
    /// </summary>
    Task<bool> RollbackAsync(CancellationToken cancellationToken = default);

    /// <summary>Who and where the server says this session is.</summary>
    Task<SessionIdentity> IdentityAsync(CancellationToken cancellationToken = default);
}

/// <summary>What the server reports for a session.</summary>
/// <param name="Login">The login the session uses (<c>SUSER_SNAME()</c>).</param>
/// <param name="ServerName">The server's own name (<c>@@SERVERNAME</c>).</param>
/// <param name="Database">The session's database (<c>DB_NAME()</c>).</param>
public sealed record SessionIdentity(string Login, string ServerName, string Database);

/// <summary>The error of a failed batch.</summary>
/// <param name="Line">The 1-based line where the error was raised: in the batch, or in <paramref name="Procedure"/>.</param>
/// <param name="Procedure">The procedure, function or trigger that the error names, as the server gives it, or null.</param>
public sealed record BatchFailure(string Message, int Line, string? Procedure = null);

public sealed class TargetConnectionException(string reason, Exception? inner = null) : Exception(reason, inner);

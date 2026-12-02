using SqlScriptRunner.Core;

namespace SqlScriptRunner.Tests.Fakes;

/// <summary>A scriptable target database. Every batch succeeds unless a test says otherwise.</summary>
public sealed class FakeTargetDatabase : ITargetDatabase
{
    /// <summary>Returns the reason the connection fails, or null to connect.</summary>
    public Func<Target, string?> ConnectError { get; set; } = _ => null;

    /// <summary>Returns the error message of a batch, or null when the batch succeeds.</summary>
    public Func<string, string?> BatchError { get; set; } = _ => null;

    /// <summary>Returns the line in the batch where its error was raised.</summary>
    public Func<string, int> ErrorLine { get; set; } = _ => 1;

    /// <summary>Returns the procedure, function or trigger that a batch's error names, or null when it names none.</summary>
    public Func<string, string?> Procedure { get; set; } = _ => null;

    /// <summary>Returns the messages a batch prints, in order.</summary>
    public Func<string, IEnumerable<string>> Messages { get; set; } = _ => [];

    /// <summary>Returns the login the server reports for a session. A SQL login reports itself.</summary>
    public Func<Target, string> ServerLogin { get; set; } = t => t.Login;

    /// <summary>Returns the name the server reports for itself (<c>@@SERVERNAME</c>). Defaults to the server the target names.</summary>
    public Func<Target, string> ServerName { get; set; } = t => t.Server;

    public List<(Target Target, string Sql)> Executed { get; } = [];

    public Task<ITargetSession> ConnectAsync(Target target, CancellationToken cancellationToken = default)
    {
        if (ConnectError(target) is { } reason)
            throw new TargetConnectionException(reason);
        return Task.FromResult<ITargetSession>(new Session(this, target));
    }

    private sealed class Session(FakeTargetDatabase database, Target target) : ITargetSession
    {
        public Task<BatchFailure?> ExecuteBatchAsync(string sql, Action<string>? onMessage = null, CancellationToken cancellationToken = default)
        {
            lock (database.Executed) database.Executed.Add((target, sql));
            foreach (var line in database.Messages(sql)) onMessage?.Invoke(line);
            return Task.FromResult(database.BatchError(sql) is { } message ? new BatchFailure(message, database.ErrorLine(sql), database.Procedure(sql)) : null);
        }

        public Task<SessionIdentity> IdentityAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SessionIdentity(database.ServerLogin(target), database.ServerName(target), target.Database));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

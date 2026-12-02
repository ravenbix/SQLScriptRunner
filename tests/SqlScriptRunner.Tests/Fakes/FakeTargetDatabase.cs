using SqlScriptRunner.Core;

namespace SqlScriptRunner.Tests.Fakes;

/// <summary>A scriptable target database. Every batch succeeds unless a test says otherwise.</summary>
public sealed class FakeTargetDatabase : ITargetDatabase
{
    /// <summary>Returns the reason the connection fails, or null to connect.</summary>
    public Func<Target, string?> ConnectError { get; set; } = _ => null;

    /// <summary>Returns the error message of a batch, or null when the batch succeeds.</summary>
    public Func<string, string?> BatchError { get; set; } = _ => null;

    /// <summary>Returns the syntax error of a parsed batch, or null when its syntax is valid.</summary>
    public Func<string, string?> ParseError { get; set; } = _ => null;

    /// <summary>Every batch whose syntax was checked, in order, with the number of the session. A parsed batch executes nothing.</summary>
    public List<(string Sql, int Session)> Parsed { get; } = [];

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

    /// <summary>
    /// Runs while a batch executes, after it is recorded and before its result. Lets a test hold batches open. Cancelling the batch stops
    /// the wait.
    /// </summary>
    public Func<string, Task> WhileRunning { get; set; } = _ => Task.CompletedTask;

    /// <summary>Returns true when a batch leaves a transaction open.</summary>
    public Func<string, bool> OpensTransaction { get; set; } = _ => false;

    /// <summary>Thrown by every rollback when set, like a connection that breaks while it rolls back.</summary>
    public Exception? RollbackError { get; set; }

    /// <summary>The number of each session that rolled back an open transaction.</summary>
    public List<int> RolledBack { get; } = [];

    /// <summary>Every batch in the order it started, with the number of the session that ran it. Sessions count from 1.</summary>
    public List<(Target Target, string Sql, int Session)> Executed { get; } = [];

    private int sessions;

    public Task<ITargetSession> ConnectAsync(Target target, CancellationToken cancellationToken = default)
    {
        if (ConnectError(target) is { } reason)
            throw new TargetConnectionException(reason);
        return Task.FromResult<ITargetSession>(new Session(this, target, Interlocked.Increment(ref sessions)));
    }

    private sealed class Session(FakeTargetDatabase database, Target target, int number) : ITargetSession
    {
        private bool transactionOpen;

        public async Task<BatchFailure?> ExecuteBatchAsync(string sql, Action<string>? onMessage = null, CancellationToken cancellationToken = default)
        {
            lock (database.Executed) database.Executed.Add((target, sql, number));
            foreach (var line in database.Messages(sql)) onMessage?.Invoke(line);
            transactionOpen |= database.OpensTransaction(sql);
            // Cancelling stops the batch where it waits, like a server-side cancel.
            await database.WhileRunning(sql).WaitAsync(cancellationToken);
            return database.BatchError(sql) is { } message ? new BatchFailure(message, database.ErrorLine(sql), database.Procedure(sql)) : null;
        }

        public Task<BatchFailure?> ParseBatchAsync(string sql, CancellationToken cancellationToken = default)
        {
            lock (database.Parsed) database.Parsed.Add((sql, number));
            return Task.FromResult(database.ParseError(sql) is { } message ? new BatchFailure(message, database.ErrorLine(sql)) : null);
        }

        public Task<SessionIdentity> IdentityAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SessionIdentity(database.ServerLogin(target), database.ServerName(target), target.Database));

        public Task<bool> RollbackAsync(CancellationToken cancellationToken = default)
        {
            if (database.RollbackError is { } error) throw error;
            if (!transactionOpen) return Task.FromResult(false);
            transactionOpen = false;
            lock (database.RolledBack) database.RolledBack.Add(number);
            return Task.FromResult(true);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

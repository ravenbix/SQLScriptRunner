using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SQLScriptRunner.Engine.Tests;

/// <summary>
/// An Executor that needs no SQL Server. Set <see cref="Open"/> and <see cref="Run"/> to script the outcomes.
/// The default is: each Script succeeds.
/// </summary>
public sealed class FakeExecutor : IExecutor
{
    private int _openSessions;
    private int _aborted;

    /// <summary>Runs when a session opens. Throw here for a connect failure.</summary>
    public Func<RunTarget, Task> Open { get; set; } = _ => Task.CompletedTask;

    public Func<ScriptSource, IMessageSink, Task<ScriptOutcome>> Run { get; set; } =
        (_, _) => Task.FromResult<ScriptOutcome>(new ScriptOutcome.Succeeded());

    /// <summary>The syntax-check call of Validate. The default is: the server gives no error. Null is a lost connection.</summary>
    public Func<string, Task<IReadOnlyList<ServerError>?>> CheckSyntax { get; set; } =
        _ => Task.FromResult<IReadOnlyList<ServerError>?>([]);

    /// <summary>The text of each Batch that a session got for a syntax check, in order.</summary>
    public ConcurrentQueue<string> Checked { get; } = new();

    /// <summary>The number of Abort calls.</summary>
    public int Aborted => _aborted;

    /// <summary>Runs in each Abort call, after the count. A test can end a Run task here, as a close does.</summary>
    public Action OnAbort { get; set; } = () => { };

    /// <summary>The relative path of each Script that a session got, in start order.</summary>
    public ConcurrentQueue<string> Started { get; } = new();

    public ConcurrentQueue<RunTarget> Targets { get; } = new();

    public int OpenSessions => _openSessions;

    public async Task<IExecutorSession> OpenAsync(RunTarget target)
    {
        Targets.Enqueue(target);
        await Open(target);
        Interlocked.Increment(ref _openSessions);
        return new Session(this);
    }

    private sealed class Session(FakeExecutor executor) : IExecutorSession
    {
        public Task<ScriptOutcome> RunAsync(ScriptSource script, IMessageSink messages)
        {
            executor.Started.Enqueue(script.RelativePath);
            return executor.Run(script, messages);
        }

        public Task<IReadOnlyList<ServerError>?> CheckSyntaxAsync(string batch)
        {
            executor.Checked.Enqueue(batch);
            return executor.CheckSyntax(batch);
        }

        public void Abort()
        {
            Interlocked.Increment(ref executor._aborted);
            executor.OnAbort();
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Decrement(ref executor._openSessions);
            return ValueTask.CompletedTask;
        }
    }
}

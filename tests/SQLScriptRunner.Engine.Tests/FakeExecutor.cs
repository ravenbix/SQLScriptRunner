using System;
using System.Collections.Concurrent;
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

    /// <summary>Runs when a session opens. Throw here for a connect failure.</summary>
    public Func<RunTarget, Task> Open { get; set; } = _ => Task.CompletedTask;

    public Func<ScriptSource, IMessageSink, Task<ScriptOutcome>> Run { get; set; } =
        (_, _) => Task.FromResult<ScriptOutcome>(new ScriptOutcome.Succeeded());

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

        public void Abort()
        {
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Decrement(ref executor._openSessions);
            return ValueTask.CompletedTask;
        }
    }
}

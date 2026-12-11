using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace SQLScriptRunner.Engine;

public enum ScriptState
{
    Pending,
    Running,
    Succeeded,
    Failed,
    Interrupted,
    ResolvedManually,
    Skipped,
}

/// <summary>Calculated, never stored.</summary>
public enum RunState
{
    Running,

    /// <summary>Stop or Force stop is requested and Scripts are still in flight.</summary>
    Stopping,
    Unfinished,
    Completed,
}

/// <summary>Retry above 0: a deadlock retry starts. The Script stays running (section 11.8 of the spec).</summary>
public sealed record ScriptStateChange(
    long RunId, int Ordinal, string RelativePath, ScriptState State, int Retry = 0, int RetryCount = 0);

public sealed record RunStateChange(long RunId, long JobId, RunState State);

/// <summary>Discovery could not read a folder or a file, so the Run did not start.</summary>
public sealed class ScriptDiscoveryException(IReadOnlyList<string> unreadable)
    : Exception($"Discovery cannot read: {string.Join(", ", unreadable)}")
{
    public IReadOnlyList<string> Unreadable { get; } = unreadable;
}

public static class ScriptTransition
{
    /// <summary>The Script transitions of the spec, section 11.2. All others are illegal.</summary>
    public static bool IsAllowed(ScriptState from, ScriptState to) => (from, to) switch
    {
        (ScriptState.Pending, ScriptState.Running or ScriptState.Skipped) => true,
        (ScriptState.Running, ScriptState.Succeeded or ScriptState.Failed or ScriptState.Interrupted) => true,
        (ScriptState.Failed or ScriptState.Interrupted,
            ScriptState.Running or ScriptState.ResolvedManually or ScriptState.Skipped) => true,
        (ScriptState.ResolvedManually, ScriptState.Failed or ScriptState.Interrupted) => true, // undo
        (ScriptState.Skipped, ScriptState.Pending or ScriptState.Failed or ScriptState.Interrupted) => true, // undo
        _ => false,
    };

    internal static string StoredName(ScriptState state) =>
        state == ScriptState.ResolvedManually ? "resolved_manually" : state.ToString().ToLowerInvariant();
}

/// <summary>
/// The engine of one open Workspace. It holds one controller for each Active Run and the one writer task.
/// While the engine lives, do not use <see cref="Workspace.Connection"/> from other code during a Run.
/// The events come from worker threads, after the change is durable.
/// </summary>
public sealed class RunEngine : IAsyncDisposable
{
    // Deadlock retry n waits a random time between 0.5 and 1.5 times 1 s × 2^(n−1), with a cap (section 11.8 of the spec).
    private const int DeadlockError = 1205;
    private const double DeadlockBaseSeconds = 1;
    private const double DeadlockCapSeconds = 30;

    private readonly Workspace _workspace;
    private readonly IExecutor _executor;
    private readonly TimeProvider _time;
    private readonly Channel<(Action Write, TaskCompletionSource Done, bool Alone)> _queue =
        Channel.CreateUnbounded<(Action, TaskCompletionSource, bool)>(new UnboundedChannelOptions { SingleReader = true });

    private readonly Dictionary<long, RunController> _activeRuns = []; // by Job ID

    // The old Run task of each Script after a Force stop, by Job ID and path. It completes when the close returned.
    private readonly Dictionary<(long JobId, string Path), Task> _closing = [];
    private readonly Task _writer;

    public RunEngine(Workspace workspace, IExecutor executor, TimeProvider? time = null)
    {
        _workspace = workspace;
        _executor = executor;
        _time = time ?? TimeProvider.System;
        _writer = Task.Run(WriteLoopAsync);
    }

    public event Action<ScriptStateChange>? ScriptStateChanged;

    public event Action<RunStateChange>? RunStateChanged;

    /// <summary>Starts a new Run of the Job and gives the Run ID. The Run continues after this call.</summary>
    /// <exception cref="InvalidOperationException">The Job has an Active Run.</exception>
    /// <exception cref="ScriptDiscoveryException">Discovery could not read a folder or a file. No Run is made.</exception>
    /// <exception cref="DirectoryNotFoundException">The script folder does not exist. No Run is made.</exception>
    public Task<long> StartRunAsync(long jobId) => StartAsync(jobId, controller => controller.CreateRunAsync());

    /// <summary>
    /// Continues the Latest Run of its Job. Resume takes the pending, failed and Interrupted Scripts; rerun-failed-only
    /// (<paramref name="failedOnly"/>) takes the failed and Interrupted Scripts. Each starts from its first Batch. The target,
    /// the Script list and Folder-by-folder mode come from the Run; the other settings are the current values of the Job.
    /// The Run continues after this call.
    /// </summary>
    /// <exception cref="ArgumentException">There is no Run with the ID.</exception>
    /// <exception cref="InvalidOperationException">The Job has an Active Run, the Run is not the Latest Run, or no Script is to run.</exception>
    public async Task ResumeAsync(long runId, bool failedOnly = false)
    {
        long? jobId = null;
        await WriteAsync(() => jobId = (long?)Execute("SELECT job_id FROM run WHERE id = $run", ("$run", runId))).ConfigureAwait(false);
        await StartAsync(
            jobId ?? throw new ArgumentException($"There is no Run with the ID {runId}.", nameof(runId)),
            controller => controller.ResumeRunAsync(runId, failedOnly)).ConfigureAwait(false);
    }

    private async Task<long> StartAsync(long jobId, Func<RunController, Task> load)
    {
        var controller = new RunController(this, jobId);
        lock (_activeRuns)
        {
            if (!_activeRuns.TryAdd(jobId, controller))
            {
                throw new InvalidOperationException("The Job has an Active Run.");
            }
        }

        try
        {
            await load(controller).ConfigureAwait(false);
        }
        catch
        {
            lock (_activeRuns)
            {
                _activeRuns.Remove(jobId);
            }

            throw;
        }

        controller.Completion = Task.Run(controller.RunAsync);
        return controller.RunId;
    }

    public async Task<RunState> GetRunStateAsync(long runId)
    {
        if (Active(runId) is { } controller)
        {
            return controller.IsStopping ? RunState.Stopping : RunState.Running;
        }

        var state = RunState.Unfinished;
        await WriteAsync(() => state = ReadRunState(runId)).ConfigureAwait(false);
        return state;
    }

    /// <summary>Stop: the Scripts in flight finish, and nothing new starts. Nothing happens when the Run is not active.</summary>
    public void Stop(long runId) => Active(runId)?.Stop(force: false);

    /// <summary>
    /// Force stop: nothing new starts, and each Script in flight is Interrupted at once. Its connection closes in the
    /// background. Nothing happens when the Run is not active.
    /// </summary>
    public void ForceStop(long runId) => Active(runId)?.Stop(force: true);

    /// <summary>Force stop of one Script, by its ordinal. The Run continues. Nothing happens when it is not in flight.</summary>
    public void ForceStop(long runId, int ordinal) => Active(runId)?.ForceStop(ordinal - 1);

    private RunController? Active(long runId)
    {
        lock (_activeRuns)
        {
            return _activeRuns.Values.FirstOrDefault(controller => controller.RunId == runId);
        }
    }

    /// <summary>
    /// Does the work of a caller that is not the engine (the UI) on the writer, so that it never uses the Workspace at the
    /// same time as a Run. The work is not in the transaction of the Runs: its failure goes to this caller only.
    /// </summary>
    public async Task<T> WorkspaceAsync<T>(Func<Workspace, T> work)
    {
        T result = default!;
        await WriteAsync(() => result = work(_workspace), alone: true).ConfigureAwait(false);
        return result;
    }

    /// <summary>Waits for the Active Runs, then stops the writer.</summary>
    public async ValueTask DisposeAsync()
    {
        Task[] runs;
        lock (_activeRuns)
        {
            runs = _activeRuns.Values.Select(controller => controller.Completion).ToArray();
        }

        await Task.WhenAll(runs).ConfigureAwait(false);
        _queue.Writer.TryComplete();
        await _writer.ConfigureAwait(false);
    }

    // ADR 0001: group commit. The writer takes all queued events, writes them in one transaction,
    // then releases the workers that wait.
    private async Task WriteLoopAsync()
    {
        var batch = new List<(Action Write, TaskCompletionSource Done, bool Alone)>();
        while (await _queue.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            batch.Clear();
            while (_queue.Reader.TryRead(out var item))
            {
                batch.Add(item);
            }

            Exception? failure = null;
            try
            {
                using var transaction = _workspace.Connection.BeginTransaction();
                foreach (var item in batch)
                {
                    if (!item.Alone)
                    {
                        item.Write();
                    }
                }

                transaction.Commit();
            }
            catch (Exception exception)
            {
                failure = exception;
            }

            foreach (var item in batch)
            {
                if (item.Alone)
                {
                    try
                    {
                        item.Write();
                        item.Done.SetResult();
                    }
                    catch (Exception exception)
                    {
                        item.Done.SetException(exception);
                    }
                }
                else if (failure is null)
                {
                    item.Done.SetResult();
                }
                else
                {
                    item.Done.SetException(failure);
                }
            }
        }
    }

    /// <summary>Completes when the write is durable. All access to the Workspace file goes through here.</summary>
    private Task WriteAsync(Action write, bool alone = false)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_queue.Writer.TryWrite((write, done, alone)))
        {
            throw new ObjectDisposedException(nameof(RunEngine));
        }

        return done.Task;
    }

    private SqliteCommand Command(string sql, params (string Name, object? Value)[] parameters)
    {
        var command = _workspace.Connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    private object? Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        return command.ExecuteScalar();
    }

    private RunState ReadRunState(long runId) =>
        (long)Execute(
            "SELECT COUNT(*) FROM run_script WHERE run_id = $run AND state IN ('pending', 'running', 'failed', 'interrupted')",
            ("$run", runId))! == 0
            ? RunState.Completed
            : RunState.Unfinished;

    private long Now() => _time.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>The scheduler, the workers and the stop state of one Active Run.</summary>
    private sealed class RunController(RunEngine engine, long jobId)
    {
        private readonly List<(long Id, ScriptSource Source)> _scripts = [];
        private ScriptState[] _states = [];
        private int[] _todo = []; // the indexes of the Scripts that this start runs, in Script order
        private RunTarget _target = null!;
        private int _parallelism;
        private bool _stopOnFailure;
        private int _deadlockRetryCount;
        private bool _folderByFolder;
        private int _next = -1;
        private volatile string? _stopCause;

        // Stop and Force stop cancel it to end a deadlock retry wait.
        private readonly CancellationTokenSource _stopWait = new();

        // Guards the stop state, the Scripts in flight and the end of the Run, so that Stopping is never raised after the end.
        private readonly Lock _gate = new();
        private readonly Dictionary<int, Flight> _flights = []; // by Script index
        private bool _stopping;
        private bool _ended;

        public long RunId { get; private set; }

        public bool IsStopping => _stopping;

        public void Stop(bool force)
        {
            List<Flight> inFlight;
            lock (_gate)
            {
                if (_ended)
                {
                    return;
                }

                _stopCause = force && _stopCause is null or "stop" ? "force stop" : _stopCause ?? "stop";
                inFlight = force ? [.. _flights.Values] : [];
                if (!_stopping)
                {
                    _stopping = true;
                    engine.RunStateChanged?.Invoke(new RunStateChange(RunId, jobId, RunState.Stopping));
                }
            }

            _stopWait.Cancel();
            foreach (var flight in inFlight)
            {
                Force(flight);
            }
        }

        public void ForceStop(int index)
        {
            Flight? flight;
            lock (_gate)
            {
                _flights.TryGetValue(index, out flight);
            }

            if (flight is not null)
            {
                Force(flight);
            }
        }

        // Section 11.7 of the spec: the Script is Interrupted at the request. The close can take until the end of the
        // Batch (measured on #55), so it runs in the background and nothing waits for it here.
        private void Force(Flight flight)
        {
            IExecutorSession? session;
            lock (_gate)
            {
                if (!flight.Forced.TrySetResult())
                {
                    return;
                }

                session = flight.Session;
            }

            if (session is not null)
            {
                _ = Task.Run(session.Abort);
            }
        }

        public Task Completion { get; set; } = Task.CompletedTask;

        public async Task CreateRunAsync()
        {
            string? folder = null;
            await engine.WriteAsync(() => folder = (string?)engine.Execute(
                "SELECT script_folder FROM job WHERE id = $job", ("$job", jobId))).ConfigureAwait(false);
            if (folder is null)
            {
                throw new ArgumentException($"There is no Job with the ID {jobId}.", nameof(jobId));
            }

            var discovery = ScriptDiscovery.Discover(engine._workspace.ScriptFolderPath(folder));
            if (discovery.Unreadable.Count > 0)
            {
                throw new ScriptDiscoveryException(discovery.Unreadable);
            }

            // One transaction: the Run with its snapshot, its Script list and the prune.
            await engine.WriteAsync(() =>
            {
                using (var run = engine.Command(
                    """
                    INSERT INTO run (job_id, connection_id, server, database, login, script_folder, folder_by_folder,
                                     machine_name, display_warning, parallelism, failure_mode, deadlock_retry_count,
                                     time_limit_minutes, fallback_encoding, created_at)
                    SELECT j.id, c.id, c.server, c.database, c.login, j.script_folder, j.folder_by_folder,
                           $machine, c.display_warning,
                           COALESCE(j.parallelism, c.default_parallelism, (SELECT default_parallelism FROM workspace_setting)),
                           j.failure_mode, j.deadlock_retry_count, j.time_limit_minutes, j.fallback_encoding, $now
                    FROM job j JOIN connection c ON c.id = j.connection_id
                    WHERE j.id = $job
                    RETURNING id, connection_id, server, database, login, parallelism, failure_mode, deadlock_retry_count,
                              folder_by_folder
                    """,
                    ("$machine", Environment.MachineName), ("$now", engine.Now()), ("$job", jobId)))
                {
                    ReadSnapshot(run);
                }

                // Folder-by-folder mode: the Script order is the folder order, so that the Run view shows the run order.
                // The own Scripts of a folder come before its subfolders (depth first); the sort is stable.
                var scripts = _folderByFolder
                    ? discovery.Scripts.OrderBy(script => Folder(script.RelativePath), Comparer<string>.Create(ScriptDiscovery.ComparePaths))
                    : discovery.Scripts.AsEnumerable();
                foreach (var script in scripts)
                {
                    var id = (long)engine.Execute(
                        "INSERT INTO run_script (run_id, ordinal, path) VALUES ($run, $ordinal, $path) RETURNING id",
                        ("$run", RunId), ("$ordinal", _scripts.Count + 1), ("$path", script.RelativePath))!;
                    _scripts.Add((id, new ScriptSource(script.RelativePath, script.FullPath)));
                }

                // The prune is by age only. The count includes the new Run.
                engine.Execute(
                    """
                    DELETE FROM run WHERE job_id = $job AND id NOT IN (
                      SELECT id FROM run WHERE job_id = $job ORDER BY created_at DESC, id DESC
                      LIMIT (SELECT history_run_count FROM workspace_setting))
                    """,
                    ("$job", jobId));
            }).ConfigureAwait(false);

            _states = new ScriptState[_scripts.Count]; // all Pending
            _todo = [.. Enumerable.Range(0, _scripts.Count)];
        }

        /// <summary>Loads the stored Script list of the Run, and gives the Run snapshot the values of this start.</summary>
        public async Task ResumeRunAsync(long runId, bool failedOnly)
        {
            var latest = false;
            var states = new List<ScriptState>();
            await engine.WriteAsync(() =>
            {
                latest = (long?)engine.Execute(
                    "SELECT id FROM run WHERE job_id = $job ORDER BY created_at DESC, id DESC LIMIT 1", ("$job", jobId)) == runId;
                var folder = engine._workspace.ScriptFolderPath((string)engine.Execute(
                    "SELECT script_folder FROM run WHERE id = $run", ("$run", runId))!);
                using var command = engine.Command(
                    "SELECT id, path, state FROM run_script WHERE run_id = $run ORDER BY ordinal", ("$run", runId));
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var path = reader.GetString(1);
                    _scripts.Add((reader.GetInt64(0), new ScriptSource(path, Path.Combine(folder, path))));
                    states.Add(WorkspaceRuns.State(reader.GetString(2)));
                }
            }).ConfigureAwait(false);

            if (!latest)
            {
                throw new InvalidOperationException("Only the Latest Run of a Job can change.");
            }

            _states = [.. states];
            _todo =
            [
                .. Enumerable.Range(0, _states.Length).Where(i =>
                    _states[i] is ScriptState.Failed or ScriptState.Interrupted || (!failedOnly && _states[i] == ScriptState.Pending)),
            ];
            if (_todo.Length == 0)
            {
                throw new InvalidOperationException("The Run has no Script to run.");
            }

            // A Script whose old connection is still in the close waits for it in WorkAsync (owner decision on #38).
            await engine.WriteAsync(() =>
            {
                // The target and Folder-by-folder mode stay. The other settings are the values of this start.
                using var run = engine.Command(
                    """
                    UPDATE run
                    SET machine_name = $machine,
                        parallelism = COALESCE(j.parallelism, c.default_parallelism, (SELECT default_parallelism FROM workspace_setting)),
                        failure_mode = j.failure_mode, deadlock_retry_count = j.deadlock_retry_count,
                        time_limit_minutes = j.time_limit_minutes, fallback_encoding = j.fallback_encoding
                    FROM job j, connection c
                    WHERE run.id = $run AND j.id = run.job_id AND c.id = run.connection_id
                    RETURNING id, connection_id, server, database, login, parallelism, failure_mode, deadlock_retry_count,
                              folder_by_folder
                    """,
                    ("$machine", Environment.MachineName), ("$run", runId));
                ReadSnapshot(run);
            }).ConfigureAwait(false);
        }

        // The columns: id, connection_id, server, database, login, parallelism, failure_mode, deadlock_retry_count,
        // folder_by_folder.
        private void ReadSnapshot(SqliteCommand run)
        {
            using var reader = run.ExecuteReader();
            reader.Read();
            RunId = reader.GetInt64(0);
            _target = new RunTarget(
                reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4));
            _parallelism = reader.GetInt32(5);
            _stopOnFailure = reader.GetString(6) == "stop";
            _deadlockRetryCount = reader.GetInt32(7);
            _folderByFolder = reader.GetBoolean(8);
        }

        private static string Folder(string relativePath) => relativePath[..Math.Max(0, relativePath.LastIndexOf('/'))];

        private bool IsDone(int index) => _states[index] is ScriptState.Succeeded or ScriptState.ResolvedManually or ScriptState.Skipped;

        public async Task RunAsync()
        {
            engine.RunStateChanged?.Invoke(new RunStateChange(RunId, jobId, RunState.Running));
            var state = RunState.Unfinished;
            try
            {
                try
                {
                    await RunUnitsAsync().ConfigureAwait(false);
                }
                finally
                {
                    var cause = _stopCause;
                    await engine.WriteAsync(() =>
                    {
                        if (cause is not null)
                        {
                            engine.Execute(
                                "INSERT INTO run_note (run_id, kind, note, at) VALUES ($run, 'stop', $cause, $now)",
                                ("$run", RunId), ("$cause", cause), ("$now", engine.Now()));
                        }

                        state = engine.ReadRunState(RunId);
                    }).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // shortcut: a fault (for example a Workspace write failure) only ends this Run as Unfinished.
                // The Force stop of all Active Runs with one error for the user is a different ticket.
            }
            finally
            {
                lock (_gate)
                {
                    _ended = true;
                }

                lock (engine._activeRuns)
                {
                    engine._activeRuns.Remove(jobId);
                }

                engine.RunStateChanged?.Invoke(new RunStateChange(RunId, jobId, state));
            }
        }

        /// <summary>
        /// Runs the Scripts of this start. In Folder-by-folder mode each folder is one unit, in Script order (section 11.5
        /// of the spec): a complete folder is passed, and a folder that stays incomplete holds the later folders.
        /// </summary>
        private async Task RunUnitsAsync()
        {
            var units = _folderByFolder
                ? Enumerable.Range(0, _scripts.Count).GroupBy(i => Folder(_scripts[i].Source.RelativePath)).Select(unit => unit.ToArray()).ToArray()
                : [Enumerable.Range(0, _scripts.Count).ToArray()];
            var todo = _todo.ToHashSet();
            for (var u = 0; u < units.Length && _stopCause is null; u++)
            {
                if (units[u].All(IsDone))
                {
                    continue;
                }

                _todo = [.. units[u].Where(todo.Contains)];
                _next = -1;
                await Task.WhenAll(Enumerable.Range(0, Math.Min(_parallelism, _todo.Length)).Select(_ => Task.Run(WorkAsync)))
                    .ConfigureAwait(false);
                if (_stopCause is null && !units[u].All(IsDone) && units.Skip(u + 1).Any(unit => unit.Any(todo.Contains)))
                {
                    _stopCause = "folder hold";
                }
            }
        }

        private async Task WorkAsync()
        {
            try
            {
                while (_stopCause is null)
                {
                    var slot = Interlocked.Increment(ref _next);
                    if (slot >= _todo.Length)
                    {
                        return;
                    }

                    var index = _todo[slot];

                    var (id, source) = _scripts[index];

                    // Owner decision on #38: a Script does not start again until the close of its old connection returned.
                    // shortcut: the Script waits in its worker slot, so with parallelism 1 the Run waits too. Take the next
                    // Script in the meantime if users see such waits.
                    Task? closing;
                    lock (engine._closing)
                    {
                        engine._closing.TryGetValue((jobId, source.RelativePath), out closing);
                    }

                    if (closing is not null)
                    {
                        try
                        {
                            await closing.WaitAsync(_stopWait.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            return; // a stop: the Script stays pending
                        }
                    }

                    var flight = new Flight();
                    lock (_gate)
                    {
                        if (_stopCause is not null)
                        {
                            return; // a stop came after the check above: the Script stays pending
                        }

                        _flights[index] = flight;
                    }

                    // ADR 0001: "running" is durable before the session starts.
                    await TransitionAsync(index, ScriptState.Running, () => engine.Execute(
                        "UPDATE run_script SET state = 'running', attempt = attempt + 1, started_at = $now, ended_at = NULL WHERE id = $id",
                        ("$now", engine.Now()), ("$id", id))).ConfigureAwait(false);

                    MessageSink sink;
                    ScriptOutcome? outcome;
                    for (var retry = 1; ; retry++)
                    {
                        sink = new MessageSink();
                        outcome = null;
                        var run = ExecuteAsync(source, sink, flight);
                        if (await Task.WhenAny(run, flight.Forced.Task).ConfigureAwait(false) != run || flight.Forced.Task.IsCompleted)
                        {
                            // Force stop: no outcome, so the Script is Interrupted. The Run task is ignored (section 11.7).
                            lock (engine._closing)
                            {
                                // The continuation observes a fault. A completed entry stays: a wait for it ends at once.
                                engine._closing[(jobId, source.RelativePath)] =
                                    run.ContinueWith(task => task.Exception, TaskScheduler.Default);
                            }

                            break;
                        }

                        try
                        {
                            outcome = await run.ConfigureAwait(false);
                        }
                        catch (Exception)
                        {
                            _stopCause ??= "fault"; // a fault in the session: the Script in flight is Interrupted
                        }

                        if (outcome is not ScriptOutcome.Failed { ErrorNumber: DeadlockError } || retry > _deadlockRetryCount)
                        {
                            break;
                        }

                        // Deadlock retry: the session is closed. The attempt and its messages are durable before the wait.
                        var attempt = sink;
                        await engine.WriteAsync(() => WriteMessages(id, attempt)).ConfigureAwait(false);
                        engine.ScriptStateChanged?.Invoke(new ScriptStateChange(
                            RunId, index + 1, source.RelativePath, ScriptState.Running, retry, _deadlockRetryCount));

                        // Stop or Force stop ends the wait: the Script is failed with this 1205 error (section 11.8).
                        var wait = Task.Delay(DeadlockRetryDelay(retry), engine._time, _stopWait.Token);
                        await Task.WhenAny(wait, flight.Forced.Task).ConfigureAwait(false);
                        if (_stopWait.IsCancellationRequested || flight.Forced.Task.IsCompleted)
                        {
                            sink = new MessageSink(); // stored above
                            break;
                        }

                        await engine.WriteAsync(() => engine.Execute(
                            "UPDATE run_script SET attempt = attempt + 1 WHERE id = $id", ("$id", id))).ConfigureAwait(false);
                    }

                    lock (_gate)
                    {
                        _flights.Remove(index);
                    }

                    var failed = outcome as ScriptOutcome.Failed;
                    var state = outcome switch
                    {
                        ScriptOutcome.Succeeded => ScriptState.Succeeded,
                        ScriptOutcome.Failed => ScriptState.Failed,
                        _ => ScriptState.Interrupted,
                    };

                    if (outcome is ScriptOutcome.ConnectionLost)
                    {
                        _stopCause ??= "connection loss";
                    }
                    else if (failed is not null && _stopOnFailure)
                    {
                        _stopCause ??= "failure";
                    }

                    // ADR 0001: the result is durable before the worker takes the next Script.
                    await TransitionAsync(index, state, () =>
                    {
                        engine.Execute(
                            """
                            UPDATE run_script
                            SET state = $state, ended_at = $now, rows_affected = $rows, failed_batch = $batch,
                                failed_line = $line, go_repetition = $go, error_number = $number, hash = $hash
                            WHERE id = $id
                            """,
                            ("$state", ScriptTransition.StoredName(state)), ("$now", engine.Now()), ("$rows", sink.Rows),
                            ("$batch", failed?.Batch), ("$line", failed?.Line), ("$go", failed?.GoRepetition),
                            ("$number", failed?.ErrorNumber), ("$hash", outcome?.Hash), ("$id", id));
                        WriteMessages(id, sink);
                    }).ConfigureAwait(false);
                }
            }
            catch
            {
                _stopCause ??= "fault"; // the other workers start nothing new
                throw;
            }
        }

        private static TimeSpan DeadlockRetryDelay(int retry) => TimeSpan.FromSeconds(Math.Min(
            DeadlockCapSeconds, DeadlockBaseSeconds * Math.Pow(2, retry - 1) * (0.5 + Random.Shared.NextDouble())));

        /// <summary>On the writer: the messages of the current attempt of the Script.</summary>
        private void WriteMessages(long id, MessageSink sink)
        {
            foreach (var (message, rows) in sink.Entries)
            {
                engine.Execute(
                    """
                    INSERT INTO run_message (run_script_id, attempt, batch, line, number, severity, text, rows_affected, at)
                    SELECT id, attempt, $batch, $line, $number, $severity, $text, $rows, $now
                    FROM run_script WHERE id = $id
                    """,
                    ("$batch", message.Batch), ("$line", message.Line), ("$number", message.Number),
                    ("$severity", message.Severity), ("$text", message.Text), ("$rows", rows),
                    ("$now", engine.Now()), ("$id", id));
            }
        }

        /// <summary>Completes when the session is closed. After a Force stop the caller ignores the outcome.</summary>
        private async Task<ScriptOutcome> ExecuteAsync(ScriptSource source, MessageSink sink, Flight flight)
        {
            // An error before the first Batch. The engine has no server error here: 16 is its own error severity.
            ScriptOutcome BeforeFirstBatch(string text)
            {
                sink.Message(new ScriptMessage(0, 0, 0, 16, text));
                return new ScriptOutcome.Failed(0, 16, 0, 0, 0);
            }

            // The Script list is fixed at Run start: a stored Script whose file is gone fails at pick-up.
            if (!File.Exists(source.FullPath))
            {
                return BeforeFirstBatch("file missing");
            }

            IExecutorSession session;
            try
            {
                session = await engine._executor.OpenAsync(_target).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                return BeforeFirstBatch(exception.Message);
            }

            await using (session.ConfigureAwait(false))
            {
                lock (_gate)
                {
                    if (flight.Forced.Task.IsCompleted)
                    {
                        return new ScriptOutcome.ConnectionLost(); // forced while the session opened: run nothing
                    }

                    flight.Session = session;
                }

                try
                {
                    return await session.RunAsync(source, sink).ConfigureAwait(false);
                }
                finally
                {
                    lock (_gate)
                    {
                        flight.Session = null; // no Abort after the dispose
                    }
                }
            }
        }

        private async Task TransitionAsync(int index, ScriptState to, Action write)
        {
            if (!ScriptTransition.IsAllowed(_states[index], to))
            {
                throw new InvalidOperationException($"A Script cannot go from {_states[index]} to {to}.");
            }

            await engine.WriteAsync(write).ConfigureAwait(false);
            _states[index] = to;
            engine.ScriptStateChanged?.Invoke(
                new ScriptStateChange(RunId, index + 1, _scripts[index].Source.RelativePath, to));
        }
    }

    /// <summary>One Script in flight. The fields change under the gate of its controller.</summary>
    private sealed class Flight
    {
        public TaskCompletionSource Forced { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>The open session while it runs the Script. Null before the open and after the run.</summary>
        public IExecutorSession? Session { get; set; }
    }

    private sealed class MessageSink : IMessageSink
    {
        private readonly Lock _lock = new();

        private readonly List<(ScriptMessage Message, long? Rows)> _entries = [];

        /// <summary>
        /// A copy, in arrival order. Rows is null for a message. After a Force stop the session can still add entries.
        /// </summary>
        public List<(ScriptMessage Message, long? Rows)> Entries
        {
            get
            {
                lock (_lock)
                {
                    return [.. _entries];
                }
            }
        }

        public long? Rows { get; private set; }

        public void Message(ScriptMessage message)
        {
            lock (_lock)
            {
                _entries.Add((message, null));
            }
        }

        public void RowsAffected(int batch, long count)
        {
            lock (_lock)
            {
                _entries.Add((new ScriptMessage(batch, 0, 0, 0, ""), count));
                Rows = (Rows ?? 0) + count;
            }
        }
    }
}

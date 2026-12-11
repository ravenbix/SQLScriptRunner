using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SQLScriptRunner.Engine.Tests;

public sealed partial class RunEngineTests : IAsyncLifetime
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ssrw-run-tests-");
    private readonly FakeExecutor _executor = new();
    private readonly FakeTime _time = new();
    private readonly ConcurrentQueue<ScriptStateChange> _scriptChanges = new();
    private readonly ConcurrentQueue<RunStateChange> _runChanges = new();
    private readonly Workspace _workspace;
    private readonly RunEngine _engine;

    public RunEngineTests()
    {
        _workspace = Workspace.Create(Path.Combine(_folder.FullName, "releases.ssrw"));
        Sql("INSERT INTO connection (id, name, server, database, auth_mode, login, display_warning) "
            + "VALUES (1, 'Test', 'sql01', 'Sales', 'sql', 'deploy', 1)");
        _engine = new RunEngine(_workspace, _executor, _time);
        _engine.ScriptStateChanged += _scriptChanges.Enqueue;
        _engine.RunStateChanged += _runChanges.Enqueue;
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _engine.DisposeAsync();
        _workspace.Dispose();
        _folder.Delete(recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Task<ScriptOutcome> Outcome(ScriptOutcome outcome) => Task.FromResult(outcome);

    private static ScriptOutcome Succeeded => new ScriptOutcome.Succeeded();

    private object? Sql(string sql)
    {
        using var command = _workspace.Connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private List<string> Rows(string sql)
    {
        using var command = _workspace.Connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read())
        {
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => Convert.ToString(reader.GetValue(i)))));
        }

        return rows;
    }

    private List<string> States(long runId) =>
        Rows($"SELECT path, state FROM run_script WHERE run_id = {runId} ORDER BY ordinal");

    /// <summary>Makes Job 1 with one file for each relative path.</summary>
    private void Job(string settings, params string[] scripts)
    {
        foreach (var script in scripts)
        {
            var path = Path.Combine(_folder.FullName, "scripts", script);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "not T-SQL");
        }

        Directory.CreateDirectory(Path.Combine(_folder.FullName, "scripts"));
        Sql("INSERT INTO job (id, name, script_folder, connection_id) VALUES (1, 'Release', 'scripts', 1)");
        if (settings.Length > 0)
        {
            Sql($"UPDATE job SET {settings}");
        }
    }

    private async Task<long> RunToEndAsync()
    {
        long runId = 0;
        await ToEndAsync(async () => runId = await _engine.StartRunAsync(1));
        return runId;
    }

    private Task ResumeToEndAsync(long runId, bool failedOnly = false) => ToEndAsync(() => _engine.ResumeAsync(runId, failedOnly));

    private async Task ToEndAsync(Func<Task> start)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChange(RunStateChange change)
        {
            if (change.State is RunState.Unfinished or RunState.Completed)
            {
                ended.TrySetResult();
            }
        }

        _engine.RunStateChanged += OnChange;
        await start();
        await ended.Task.WaitAsync(Limit, Token);
        _engine.RunStateChanged -= OnChange;
    }

    /// <summary>
    /// Job 1 with a.sql to d.sql and one Unfinished Run: a.sql succeeded, b.sql failed, c.sql Interrupted (the Run stops),
    /// d.sql pending. After this, each Script succeeds.
    /// </summary>
    private async Task<long> UnfinishedRunAsync()
    {
        Job("parallelism = 1, failure_mode = 'continue'", "a.sql", "b.sql", "c.sql", "d.sql");
        _executor.Run = (script, _) => Outcome(script.RelativePath switch
        {
            "b.sql" => new ScriptOutcome.Failed(50000, 16, 1, 1, 1),
            "c.sql" => new ScriptOutcome.ConnectionLost(),
            _ => Succeeded,
        });
        var runId = await RunToEndAsync();
        Assert.Equal(["a.sql|succeeded", "b.sql|failed", "c.sql|interrupted", "d.sql|pending"], States(runId));
        _executor.Run = (_, _) => Outcome(Succeeded);
        while (_executor.Started.TryDequeue(out _))
        {
        }

        _scriptChanges.Clear();
        _runChanges.Clear();
        return runId;
    }

    [Fact]
    public async Task A_Run_runs_each_Script_in_its_own_session_and_ends_Completed()
    {
        Job("parallelism = 1", "b.sql", "a.sql", "sub/c.sql");

        var runId = await RunToEndAsync();

        Assert.Equal(["a.sql", "b.sql", "sub/c.sql"], _executor.Started);
        Assert.Equal(3, _executor.Targets.Count);
        Assert.Equal(0, _executor.OpenSessions);
        Assert.Equal(["a.sql|succeeded", "b.sql|succeeded", "sub/c.sql|succeeded"], States(runId));
        Assert.Equal(RunState.Completed, await _engine.GetRunStateAsync(runId));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM run_note"));
    }

    [Fact]
    public async Task The_engine_gives_the_Script_state_changes_and_the_Run_state_changes()
    {
        Job("parallelism = 1", "a.sql", "b.sql");
        _executor.Run = (script, _) => Outcome(script.RelativePath == "a.sql" ? Succeeded : new ScriptOutcome.Failed(1, 16, 1, 1, 1));

        var runId = await RunToEndAsync();

        Assert.Equal(
            [
                new ScriptStateChange(runId, 1, "a.sql", ScriptState.Running),
                new ScriptStateChange(runId, 1, "a.sql", ScriptState.Succeeded),
                new ScriptStateChange(runId, 2, "b.sql", ScriptState.Running),
                new ScriptStateChange(runId, 2, "b.sql", ScriptState.Failed),
            ],
            _scriptChanges);
        Assert.Equal(
            [new RunStateChange(runId, 1, RunState.Running), new RunStateChange(runId, 1, RunState.Unfinished)],
            _runChanges);
    }

    [Fact]
    public async Task A_new_Run_records_the_snapshot_of_the_target_and_the_settings()
    {
        Job("failure_mode = 'continue', folder_by_folder = 1, deadlock_retry_count = 4, time_limit_minutes = 7", "a.sql");

        var runId = await RunToEndAsync();

        Assert.Equal(
            [$"1|1|sql01|Sales|deploy|scripts|1|{Environment.MachineName}|1|2|continue|4|7|windows-1252"],
            Rows("SELECT job_id, connection_id, server, database, login, script_folder, folder_by_folder, machine_name, "
                + $"display_warning, parallelism, failure_mode, deadlock_retry_count, time_limit_minutes, fallback_encoding FROM run WHERE id = {runId}"));
        Assert.Equal([new RunTarget(1, "sql01", "Sales", "deploy")], _executor.Targets);
    }

    [Fact]
    public async Task A_new_Run_prunes_the_old_Runs_of_the_Job_and_the_count_includes_the_new_Run()
    {
        Job("", "a.sql");
        Sql("UPDATE workspace_setting SET history_run_count = 2");

        var first = await RunToEndAsync();
        var second = await RunToEndAsync();
        var third = await RunToEndAsync();

        Assert.Equal([$"{second}", $"{third}"], Rows("SELECT id FROM run ORDER BY id"));
        Assert.Equal(0L, Sql($"SELECT COUNT(*) FROM run_script WHERE run_id = {first}"));
    }

    [Fact]
    public async Task A_Run_does_not_start_when_discovery_cannot_read_a_file()
    {
        Job("", "a.sql", "sub/b.sql");
        var locked = Path.Combine(_folder.FullName, "scripts", "sub", "b.sql");

        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var exception = await Assert.ThrowsAsync<ScriptDiscoveryException>(() => _engine.StartRunAsync(1));
            Assert.EndsWith("b.sql", Assert.Single(exception.Unreadable), StringComparison.Ordinal); // macOS gives /private/var for /var
        }

        Assert.Empty(_executor.Started);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM run"));

        // The Job has no Active Run, so the next start is permitted.
        await RunToEndAsync();
    }

    [Fact]
    public async Task Running_is_durable_before_the_session_starts_and_the_result_before_the_next_Script()
    {
        Job("parallelism = 1", "a.sql", "b.sql");
        var seen = new List<List<string>>();
        _executor.Open = _ =>
        {
            // The engine writes nothing here: the one worker waits in this call.
            seen.Add(Rows("SELECT path, state, attempt FROM run_script ORDER BY ordinal"));
            return Task.CompletedTask;
        };

        await RunToEndAsync();

        Assert.Equal(["a.sql|running|1", "b.sql|pending|0"], seen[0]);
        Assert.Equal(["a.sql|succeeded|1", "b.sql|running|1"], seen[1]);
    }

    [Theory]
    [InlineData("", "", 2)] // the Workspace setting
    [InlineData("default_parallelism = 3", "", 3)] // the Connection default
    [InlineData("default_parallelism = 3", "parallelism = 4", 4)] // the Job value
    public async Task Parallelism_follows_the_cascade(string connection, string job, int expected)
    {
        Job(job, "1.sql", "2.sql", "3.sql", "4.sql", "5.sql", "6.sql", "7.sql", "8.sql");
        if (connection.Length > 0)
        {
            Sql($"UPDATE connection SET {connection}");
        }

        var inFlight = 0;
        var most = 0;
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new object();
        _executor.Run = async (_, _) =>
        {
            lock (gate)
            {
                most = Math.Max(most, ++inFlight);
                if (inFlight == expected)
                {
                    reached.TrySetResult();
                }
            }

            // Each Script stays in flight until the expected number is in flight at the same time.
            await reached.Task.WaitAsync(Limit, Token);
            await Task.Delay(20, Token);
            lock (gate)
            {
                inFlight--;
            }

            return Succeeded;
        };

        var runId = await RunToEndAsync();

        Assert.Equal(expected, most);
        Assert.Equal(RunState.Completed, await _engine.GetRunStateAsync(runId));
    }

    [Fact]
    public async Task Stop_on_first_failure_lets_the_Scripts_in_flight_finish_and_starts_nothing_new()
    {
        Job("parallelism = 2", "a.sql", "b.sql", "c.sql", "d.sql");
        var bothInFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failureIsDurable = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _engine.ScriptStateChanged += change =>
        {
            if (change.State == ScriptState.Failed)
            {
                failureIsDurable.TrySetResult();
            }
        };
        _executor.Run = async (script, _) =>
        {
            if (script.RelativePath == "a.sql")
            {
                await bothInFlight.Task.WaitAsync(Limit, Token);
                return new ScriptOutcome.Failed(208, 16, 2, 14, 3) { Hash = [0xAB, 0xCD] };
            }

            bothInFlight.TrySetResult();
            await failureIsDurable.Task.WaitAsync(Limit, Token);
            return Succeeded;
        };

        var runId = await RunToEndAsync();

        Assert.Equal(["a.sql|failed", "b.sql|succeeded", "c.sql|pending", "d.sql|pending"], States(runId));
        Assert.Equal(
            ["208|2|14|3|ABCD"],
            Rows("SELECT error_number, failed_batch, failed_line, go_repetition, hex(hash) FROM run_script WHERE path = 'a.sql'"));
        Assert.Equal(RunState.Unfinished, await _engine.GetRunStateAsync(runId));
        Assert.Equal([$"{runId}|stop|failure"], Rows("SELECT run_id, kind, note FROM run_note"));
    }

    [Fact]
    public async Task Continue_and_collect_failures_runs_the_other_Scripts()
    {
        Job("parallelism = 1, failure_mode = 'continue'", "a.sql", "b.sql", "c.sql");
        _executor.Run = (script, _) => Outcome(script.RelativePath == "a.sql" ? new ScriptOutcome.Failed(208, 16, 1, 1, 1) : Succeeded);

        var runId = await RunToEndAsync();

        Assert.Equal(["a.sql|failed", "b.sql|succeeded", "c.sql|succeeded"], States(runId));
        Assert.Equal(RunState.Unfinished, await _engine.GetRunStateAsync(runId));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM run_note"));
    }

    [Fact]
    public async Task Folder_by_folder_runs_one_folder_at_a_time_in_depth_first_order_and_its_Scripts_in_parallel()
    {
        Job("parallelism = 4, folder_by_folder = 1", "1.sql", "a/1.sql", "a/sub/x.sql", "a/z.sql", "b/2.sql");
        var endedBeforeStart = new ConcurrentDictionary<string, int>();
        var ended = 0;
        var inFolderA = 0;
        var bothInFolderA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _executor.Run = async (script, _) =>
        {
            endedBeforeStart[script.RelativePath] = Volatile.Read(ref ended);
            if (script.RelativePath is "a/1.sql" or "a/z.sql")
            {
                // The two Scripts of folder a are in flight at the same time.
                if (Interlocked.Increment(ref inFolderA) == 2)
                {
                    bothInFolderA.SetResult();
                }

                await bothInFolderA.Task.WaitAsync(Limit, Token);
            }

            Interlocked.Increment(ref ended);
            return Succeeded;
        };

        var runId = await RunToEndAsync();

        Assert.Equal(
            new Dictionary<string, int> { ["1.sql"] = 0, ["a/1.sql"] = 1, ["a/z.sql"] = 1, ["a/sub/x.sql"] = 3, ["b/2.sql"] = 4 },
            endedBeforeStart);

        // The Script order of the Run is the folder order, so the Run view shows the Scripts in the order that they run.
        Assert.Equal(["1.sql|succeeded", "a/1.sql|succeeded", "a/z.sql|succeeded", "a/sub/x.sql|succeeded", "b/2.sql|succeeded"], States(runId));
    }

    /// <summary>
    /// Job 1 in Folder-by-folder mode with "Continue and collect failures" and one Unfinished Run: 0.sql succeeded,
    /// a/1.sql failed, a/2.sql succeeded, b/1.sql and c/1.sql pending (folder hold). After this, each Script succeeds.
    /// </summary>
    private async Task<long> FolderHoldRunAsync()
    {
        Job("parallelism = 1, failure_mode = 'continue', folder_by_folder = 1", "0.sql", "a/1.sql", "a/2.sql", "b/1.sql", "c/1.sql");
        _executor.Run = (script, _) => Outcome(script.RelativePath == "a/1.sql" ? new ScriptOutcome.Failed(50000, 16, 1, 1, 1) : Succeeded);
        var runId = await RunToEndAsync();
        _executor.Run = (_, _) => Outcome(Succeeded);
        while (_executor.Started.TryDequeue(out _))
        {
        }

        return runId;
    }

    [Fact]
    public async Task Folder_by_folder_with_continue_runs_the_other_Scripts_of_the_folder_then_stops_with_folder_hold()
    {
        var runId = await FolderHoldRunAsync();

        Assert.Equal(["0.sql|succeeded", "a/1.sql|failed", "a/2.sql|succeeded", "b/1.sql|pending", "c/1.sql|pending"], States(runId));
        Assert.Equal(RunState.Unfinished, await _engine.GetRunStateAsync(runId));
        Assert.Equal(["stop|folder hold"], Rows("SELECT kind, note FROM run_note"));
    }

    [Fact]
    public async Task Folder_by_folder_has_no_folder_hold_when_no_later_folder_is_to_run()
    {
        Job("parallelism = 1, failure_mode = 'continue', folder_by_folder = 1", "a/1.sql", "b/1.sql");
        _executor.Run = (script, _) => Outcome(script.RelativePath == "b/1.sql" ? new ScriptOutcome.Failed(50000, 16, 1, 1, 1) : Succeeded);

        await RunToEndAsync();

        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM run_note"));
    }

    [Fact]
    public async Task Folder_by_folder_Resume_uses_the_value_of_the_Run_and_starts_at_the_first_folder_that_is_not_complete()
    {
        var runId = await FolderHoldRunAsync();
        Sql("UPDATE job SET folder_by_folder = 0");
        _executor.Run = (script, _) => Outcome(script.RelativePath == "a/1.sql" ? new ScriptOutcome.Failed(50000, 16, 1, 1, 1) : Succeeded);

        await ResumeToEndAsync(runId);

        // a/1.sql fails again: folder a holds the later folders.
        Assert.Equal(["a/1.sql"], _executor.Started);
        Assert.Equal(["stop|folder hold", "stop|folder hold"], Rows("SELECT kind, note FROM run_note"));

        _executor.Run = (_, _) => Outcome(Succeeded);
        _executor.Started.Clear();
        await ResumeToEndAsync(runId);

        Assert.Equal(["a/1.sql", "b/1.sql", "c/1.sql"], _executor.Started);
        Assert.Equal(RunState.Completed, await _engine.GetRunStateAsync(runId));
    }

    [Fact]
    public async Task Folder_by_folder_rerun_failed_only_continues_in_folder_order_and_leaves_the_pending_Scripts()
    {
        var runId = await FolderHoldRunAsync();

        await ResumeToEndAsync(runId, failedOnly: true);

        Assert.Equal(["a/1.sql"], _executor.Started);
        Assert.Equal(["0.sql|succeeded", "a/1.sql|succeeded", "a/2.sql|succeeded", "b/1.sql|pending", "c/1.sql|pending"], States(runId));
        Assert.Equal(["stop|folder hold"], Rows("SELECT kind, note FROM run_note"));
    }

    [Theory]
    [InlineData("stop", "pending")]
    [InlineData("continue", "failed")]
    public async Task An_error_before_the_first_Batch_gives_failed_with_Batch_0_and_the_failure_mode_applies(
        string failureMode, string secondScript)
    {
        Job($"parallelism = 1, failure_mode = '{failureMode}'", "a.sql", "b.sql");
        _executor.Open = _ => throw new IOException("The server is down.");

        var runId = await RunToEndAsync();

        Assert.Equal(["a.sql|failed", $"b.sql|{secondScript}"], States(runId));
        Assert.Equal(["0"], Rows("SELECT failed_batch FROM run_script WHERE path = 'a.sql'"));
        Assert.Contains("1|0|The server is down.", Rows("SELECT attempt, batch, text FROM run_message"));
        Assert.Empty(_executor.Started);
    }

    [Fact]
    public async Task A_lost_connection_gives_Interrupted_and_the_Run_stops()
    {
        Job("parallelism = 1, failure_mode = 'continue'", "a.sql", "b.sql");
        _executor.Run = (_, _) => Outcome(new ScriptOutcome.ConnectionLost());

        var runId = await RunToEndAsync();

        Assert.Equal(["a.sql|interrupted", "b.sql|pending"], States(runId));
        Assert.Equal(RunState.Unfinished, await _engine.GetRunStateAsync(runId));
        Assert.Equal(["stop|connection loss"], Rows("SELECT kind, note FROM run_note"));
    }

    [Fact]
    public async Task Messages_and_rows_affected_counts_are_stored_for_each_Script_and_attempt()
    {
        Job("", "a.sql");
        _executor.Run = (_, messages) =>
        {
            messages.Message(new ScriptMessage(1, 3, 0, 0, "start"));
            messages.RowsAffected(1, 5);
            messages.RowsAffected(2, 7);
            messages.Message(new ScriptMessage(2, 9, 50000, 16, "no"));
            return Outcome(new ScriptOutcome.Failed(50000, 16, 2, 9, 1));
        };

        await RunToEndAsync();

        Assert.Equal(["1|12"], Rows("SELECT attempt, rows_affected FROM run_script"));
        Assert.Equal(
            ["1|1|3|0|0|start|", "1|1|0|0|0||5", "1|2|0|0|0||7", "1|2|9|50000|16|no|"],
            Rows("SELECT attempt, batch, line, number, severity, text, rows_affected FROM run_message ORDER BY id"));
    }

    private static Task<ScriptOutcome> Deadlock(IMessageSink messages)
    {
        messages.Message(new ScriptMessage(1, 2, 1205, 13, "deadlock victim"));
        return Outcome(new ScriptOutcome.Failed(1205, 13, 1, 2, 1));
    }

    [Fact]
    public async Task A_deadlocked_Script_runs_again_in_a_new_session_up_to_the_retry_count_then_it_is_failed()
    {
        Job("deadlock_retry_count = 2", "a.sql");
        _executor.Run = (_, messages) => Deadlock(messages);
        var sessionsInWait = new ConcurrentQueue<int>();
        _time.Waiting = () => sessionsInWait.Enqueue(_executor.OpenSessions);

        var runId = await RunToEndAsync();

        Assert.Equal(["a.sql", "a.sql", "a.sql"], _executor.Started);
        Assert.Equal(3, _executor.Targets.Count);
        Assert.Equal([0, 0], sessionsInWait); // the connection is closed before the wait
        Assert.Equal(["failed|3|1205|1"], Rows("SELECT state, attempt, error_number, failed_batch FROM run_script"));
        Assert.Equal(
            ["1|1205|deadlock victim", "2|1205|deadlock victim", "3|1205|deadlock victim"],
            Rows("SELECT attempt, number, text FROM run_message ORDER BY id"));
        Assert.Equal(
            [
                new ScriptStateChange(runId, 1, "a.sql", ScriptState.Running),
                new ScriptStateChange(runId, 1, "a.sql", ScriptState.Running, Retry: 1, RetryCount: 2),
                new ScriptStateChange(runId, 1, "a.sql", ScriptState.Running, Retry: 2, RetryCount: 2),
                new ScriptStateChange(runId, 1, "a.sql", ScriptState.Failed),
            ],
            _scriptChanges);

        // The elapsed time includes the waits.
        var elapsed = (long)Sql("SELECT ended_at - started_at FROM run_script")!;
        Assert.True(elapsed >= _time.Waits.Sum(wait => (long)wait.TotalMilliseconds), $"{elapsed} ms");
    }

    [Theory]
    [InlineData(1204, 2)] // only 1205 gets a retry
    [InlineData(1205, 0)]
    public async Task A_Script_with_no_retry_fails_at_the_first_error(int error, int retryCount)
    {
        Job($"deadlock_retry_count = {retryCount}", "a.sql");
        _executor.Run = (_, _) => Outcome(new ScriptOutcome.Failed(error, 13, 1, 2, 1));

        await RunToEndAsync();

        Assert.Equal(["a.sql"], _executor.Started);
        Assert.Empty(_time.Waits);
        Assert.Equal([$"failed|1|{error}"], Rows("SELECT state, attempt, error_number FROM run_script"));
    }

    [Fact]
    public async Task A_retry_keeps_the_parallelism_slot_and_can_succeed()
    {
        Job("parallelism = 1, deadlock_retry_count = 2", "a.sql", "b.sql");
        var attempts = 0;
        _executor.Run = (script, messages) =>
            script.RelativePath == "a.sql" && Interlocked.Increment(ref attempts) == 1 ? Deadlock(messages) : Outcome(Succeeded);

        var runId = await RunToEndAsync();

        Assert.Equal(["a.sql", "a.sql", "b.sql"], _executor.Started);
        Assert.Equal(["a.sql|succeeded", "b.sql|succeeded"], States(runId));
        Assert.Equal(["2|"], Rows("SELECT attempt, error_number FROM run_script WHERE ordinal = 1"));
        Assert.Equal(["1|1205"], Rows("SELECT attempt, number FROM run_message"));
    }

    [Fact]
    public async Task Retry_n_waits_half_to_one_and_a_half_times_2_to_the_n_minus_1_seconds_with_a_cap_of_30_seconds()
    {
        Job("deadlock_retry_count = 7", "a.sql");
        _executor.Run = (_, messages) => Deadlock(messages);

        await RunToEndAsync();

        var waits = _time.Waits.ToArray();
        Assert.Equal(7, waits.Length);
        for (var n = 1; n <= 6; n++)
        {
            var seconds = waits[n - 1].TotalSeconds;
            var nominal = Math.Pow(2, n - 1);
            Assert.InRange(seconds, 0.5 * nominal, Math.Min(30, 1.5 * nominal));
        }

        Assert.Equal(TimeSpan.FromSeconds(30), waits[6]); // 0.5 × 64 s is more than the cap
    }

    [Fact]
    public async Task A_Job_has_at_most_one_Active_Run_and_an_Active_Run_is_Running()
    {
        Job("", "a.sql");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _executor.Run = async (_, _) =>
        {
            await release.Task.WaitAsync(Limit, Token);
            return Succeeded;
        };

        var run = RunToEndAsync();
        while (_executor.Started.IsEmpty)
        {
            await Task.Delay(5, Token);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => _engine.StartRunAsync(1));
        Assert.Equal(RunState.Running, await _engine.GetRunStateAsync(_runChanges.First().RunId));
        release.SetResult();
        Assert.Equal(RunState.Completed, await _engine.GetRunStateAsync(await run));
    }

    [Fact]
    public void The_engine_permits_only_the_Script_transitions_of_the_table()
    {
        const ScriptState Pending = ScriptState.Pending, Running = ScriptState.Running, Succeeded = ScriptState.Succeeded,
            Failed = ScriptState.Failed, Interrupted = ScriptState.Interrupted, Resolved = ScriptState.ResolvedManually,
            Skipped = ScriptState.Skipped;
        (ScriptState, ScriptState)[] legal =
        [
            (Pending, Running), (Pending, Skipped),
            (Running, Succeeded), (Running, Failed), (Running, Interrupted),
            (Failed, Running), (Interrupted, Running),
            (Failed, Resolved), (Failed, Skipped), (Interrupted, Resolved), (Interrupted, Skipped),
            (Resolved, Failed), (Resolved, Interrupted), (Skipped, Pending), (Skipped, Failed), (Skipped, Interrupted),
        ];

        foreach (var from in Enum.GetValues<ScriptState>())
        {
            foreach (var to in Enum.GetValues<ScriptState>())
            {
                Assert.Equal(legal.Contains((from, to)), ScriptTransition.IsAllowed(from, to));
            }
        }
    }

    [Fact]
    public async Task The_work_of_the_UI_goes_through_the_writer_and_its_failure_goes_to_the_caller_only()
    {
        Job("", "a.sql");
        var gate = new TaskCompletionSource<ScriptOutcome>();
        _executor.Run = (_, _) => gate.Task;
        var ended = new TaskCompletionSource<RunState>(TaskCreationOptions.RunContinuationsAsynchronously);
        _engine.RunStateChanged += change =>
        {
            if (change.State != RunState.Running)
            {
                ended.TrySetResult(change.State);
            }
        };
        await _engine.StartRunAsync(1);

        Assert.Equal("Release", (await _engine.WorkspaceAsync(workspace => workspace.Jobs())).Single().Name);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _engine.WorkspaceAsync(workspace => workspace.SaveJob(new(99, "No such Job", "scripts", 1))));

        gate.SetResult(Succeeded);
        Assert.Equal(RunState.Completed, await ended.Task.WaitAsync(Limit, Token));
    }

    [Fact]
    public async Task The_Workspace_gives_the_latest_Run_of_each_Job_and_the_Scripts_of_a_Run()
    {
        Job("failure_mode = 'continue'", "a.sql", "b.sql", "c.sql");
        _executor.Run = (script, _) => Outcome(script.RelativePath == "b.sql" ? new ScriptOutcome.Failed(50000, 16, 1, 1, 0) : Succeeded);
        Sql("INSERT INTO job (id, name, script_folder, connection_id) VALUES (2, 'No Runs', 'scripts', 1)");
        await RunToEndAsync();

        var runId = await RunToEndAsync();

        var run = Assert.Single(_workspace.LatestRuns());
        Assert.Equal((1L, runId), (run.JobId, run.RunId));
        Assert.Equal(2, run.Counts[(int)ScriptState.Succeeded]);
        Assert.Equal(1, run.Counts[(int)ScriptState.Failed]);
        Assert.Equal(3, run.Counts.Sum());
        Assert.True(run.EndedAt >= run.CreatedAt);
        Assert.Equal(run, Assert.Single(_workspace.LatestRuns(1)) with { Counts = run.Counts });
        Assert.Empty(_workspace.LatestRuns(2));

        var scripts = _workspace.RunScripts(runId);
        Assert.Equal(
            [("a.sql", ScriptState.Succeeded), ("b.sql", ScriptState.Failed), ("c.sql", ScriptState.Succeeded)],
            scripts.Select(script => (script.Path, script.State)));
        Assert.All(scripts, script => Assert.True(script.EndedAt >= script.StartedAt));
    }

    [Fact]
    public async Task The_Workspace_gives_each_Run_of_a_Job_newest_first_with_its_machine_name()
    {
        Job("failure_mode = 'continue'", "a.sql", "b.sql");
        _executor.Run = (script, _) => Outcome(script.RelativePath == "b.sql" ? new ScriptOutcome.Failed(50000, 16, 1, 1, 0) : Succeeded);
        var first = await RunToEndAsync();
        _executor.Run = (_, _) => Outcome(Succeeded);
        var second = await RunToEndAsync();
        Sql($"UPDATE run SET machine_name = 'OTHER' WHERE id = {first}");

        var runs = _workspace.Runs(1);

        Assert.Equal([second, first], runs.Select(run => run.RunId));
        Assert.Equal([Environment.MachineName, "OTHER"], runs.Select(run => run.MachineName));
        Assert.Equal([2, 1], runs.Select(run => run.Counts[(int)ScriptState.Succeeded]));
        Assert.Equal([0, 1], runs.Select(run => run.Counts[(int)ScriptState.Failed]));
        var latest = _workspace.LatestRuns(1).Single();
        Assert.Equal(latest, runs[0] with { Counts = latest.Counts });
        Assert.Empty(_workspace.Runs(2));
    }

    [Fact]
    public async Task Resume_runs_the_pending_failed_and_Interrupted_Scripts_again_from_the_start_and_never_a_succeeded_one()
    {
        var runId = await UnfinishedRunAsync();

        await ResumeToEndAsync(runId);

        Assert.Equal(["b.sql", "c.sql", "d.sql"], _executor.Started);
        Assert.Equal(["a.sql|succeeded|1", "b.sql|succeeded|2", "c.sql|succeeded|2", "d.sql|succeeded|1"],
            Rows($"SELECT path, state, attempt FROM run_script WHERE run_id = {runId} ORDER BY ordinal"));
        Assert.Equal(["b.sql|||0"], Rows("SELECT path, failed_batch, error_number, ended_at < started_at FROM run_script WHERE path = 'b.sql'"));
        Assert.Equal(RunState.Completed, await _engine.GetRunStateAsync(runId));
        Assert.Equal([new RunStateChange(runId, 1, RunState.Running), new RunStateChange(runId, 1, RunState.Completed)], _runChanges);
        Assert.Contains(new ScriptStateChange(runId, 2, "b.sql", ScriptState.Running), _scriptChanges);
        Assert.Single(Rows("SELECT id FROM run"));
    }

    [Fact]
    public async Task Rerun_failed_only_runs_the_failed_and_Interrupted_Scripts_and_leaves_the_pending_ones()
    {
        var runId = await UnfinishedRunAsync();

        await ResumeToEndAsync(runId, failedOnly: true);

        Assert.Equal(["b.sql", "c.sql"], _executor.Started);
        Assert.Equal(["a.sql|succeeded", "b.sql|succeeded", "c.sql|succeeded", "d.sql|pending"], States(runId));
        Assert.Equal(RunState.Unfinished, await _engine.GetRunStateAsync(runId));
    }

    [Fact]
    public async Task Resume_keeps_the_target_and_the_order_of_the_Run_and_takes_the_other_settings_from_the_Job()
    {
        var runId = await UnfinishedRunAsync();
        Sql("UPDATE job SET parallelism = 3, failure_mode = 'stop', folder_by_folder = 1, deadlock_retry_count = 5, "
            + "time_limit_minutes = 9, fallback_encoding = 'utf-16'");
        Sql("UPDATE connection SET server = 'sql02', database = 'Other', login = 'someone', display_warning = 0");
        Sql($"UPDATE run SET machine_name = 'OTHER' WHERE id = {runId}");
        while (_executor.Targets.TryDequeue(out _))
        {
        }

        await ResumeToEndAsync(runId);

        Assert.Equal([new RunTarget(1, "sql01", "Sales", "deploy")], _executor.Targets.Distinct());
        Assert.Equal(
            [$"sql01|Sales|deploy|scripts|0|{Environment.MachineName}|1|3|stop|5|9|utf-16"],
            Rows("SELECT server, database, login, script_folder, folder_by_folder, machine_name, display_warning, parallelism, "
                + $"failure_mode, deadlock_retry_count, time_limit_minutes, fallback_encoding FROM run WHERE id = {runId}"));
    }

    [Fact]
    public async Task Resume_uses_the_stored_Script_list_and_a_stored_Script_whose_file_is_gone_fails_with_file_missing()
    {
        var runId = await UnfinishedRunAsync();
        File.WriteAllText(Path.Combine(_folder.FullName, "scripts", "a2.sql"), "added later");
        File.Delete(Path.Combine(_folder.FullName, "scripts", "c.sql"));

        await ResumeToEndAsync(runId);

        Assert.Equal(["b.sql", "d.sql"], _executor.Started);
        Assert.Equal(["a.sql|succeeded", "b.sql|succeeded", "c.sql|failed", "d.sql|succeeded"], States(runId));
        Assert.Equal(["0"], Rows("SELECT failed_batch FROM run_script WHERE path = 'c.sql'"));
        Assert.Equal(["file missing"], Rows("SELECT m.text FROM run_message m JOIN run_script s ON s.id = m.run_script_id WHERE s.path = 'c.sql' AND m.attempt = 2"));
    }

    [Fact]
    public async Task Only_the_Latest_Run_can_resume_and_a_Run_with_nothing_to_run_cannot()
    {
        var older = await UnfinishedRunAsync();
        var latest = await RunToEndAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => _engine.ResumeAsync(older));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _engine.ResumeAsync(older, failedOnly: true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _engine.ResumeAsync(latest)); // Completed
        await Assert.ThrowsAsync<ArgumentException>(() => _engine.ResumeAsync(999));

        Assert.Equal(["a.sql|succeeded", "b.sql|failed", "c.sql|interrupted", "d.sql|pending"], States(older));
        Assert.Equal(["a.sql", "b.sql", "c.sql", "d.sql"], _executor.Started); // the second Run only
        await RunToEndAsync(); // the Job has no Active Run after a refusal
    }

    [Fact]
    public async Task Resume_is_refused_while_the_Job_has_an_Active_Run_and_is_available_when_the_Run_ends()
    {
        var runId = await UnfinishedRunAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _executor.Run = async (_, _) =>
        {
            await release.Task.WaitAsync(Limit, Token);
            return Succeeded;
        };

        var resume = ResumeToEndAsync(runId, failedOnly: true);
        while (_executor.Started.IsEmpty && !resume.IsCompleted)
        {
            await Task.Delay(5, Token);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => _engine.ResumeAsync(runId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _engine.StartRunAsync(1));
        Assert.Equal(RunState.Running, await _engine.GetRunStateAsync(runId));
        release.SetResult();
        await resume;

        await ResumeToEndAsync(runId); // d.sql
        Assert.Equal(RunState.Completed, await _engine.GetRunStateAsync(runId));
    }
}

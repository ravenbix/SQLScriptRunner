namespace SqlScriptRunner.Core;

/// <summary>The application core: Connections, Jobs and Executions, stored in the local SQLite database.</summary>
/// <param name="time">The clock for start times and durations. Defaults to the system clock.</param>
/// <param name="secretStore">Encrypts remembered passwords (ADR-0002). Null when this computer cannot remember them.</param>
public sealed partial class ScriptRunner(string databasePath, ITargetDatabase targetDatabase, TimeProvider? time = null,
    ISecretStore? secretStore = null)
{
    private readonly Store store = new(databasePath);

    /// <summary>The SQLite file that holds the Jobs, Connections, settings and history.</summary>
    public string DatabaseFile { get; } = databasePath;
    private readonly TimeProvider time = time ?? TimeProvider.System;

    /// <summary>The data folder in the user's local application data folder.</summary>
    public static string DefaultDataFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "SqlScriptRunner");

    /// <summary>The SQLite file in a data folder.</summary>
    public static string DatabasePath(string dataFolder) => Path.Combine(dataFolder, "SqlScriptRunner.db");

    public Connection AddConnection(string name, string server, string login, string defaultDatabase, bool trustServerCertificate = false,
        SignIn signIn = SignIn.SqlLogin) =>
        store.AddConnection(name, server, login, defaultDatabase, trustServerCertificate, signIn);

    /// <summary>All Connections, by name.</summary>
    public IReadOnlyList<Connection> Connections() => store.Connections();

    /// <summary>
    /// Saves the Connection. Its server and sign-in change for every Job that uses it; recorded Executions keep theirs.
    /// The default database only fills in new Jobs. With <see cref="Connection.PasswordRemembered"/> and a SQL login, a
    /// <paramref name="password"/> is remembered when this computer can, and an empty one keeps the remembered password; otherwise the
    /// saved password is deleted.
    /// Returns the Connection as saved.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A threads Override is not 1 to 32; nothing is saved.</exception>
    public Connection UpdateConnection(Connection connection, string? password = null)
    {
        CheckThreads(connection.Overrides.Threads);
        store.UpdateConnection(connection);
        if (connection is not { SignIn: SignIn.SqlLogin, PasswordRemembered: true }) ForgetPassword(connection.Id);
        else if (!string.IsNullOrEmpty(password) && CanRememberPasswords) RememberPassword(connection.Id, password);
        return store.Connections(connection.Id).Single();
    }

    /// <summary>False when this computer has no secret store, so passwords are asked for each time.</summary>
    public bool CanRememberPasswords => secretStore is not null;

    /// <summary>Saves the password encrypted, so a Pass on the Connection does not ask for it.</summary>
    /// <exception cref="InvalidOperationException">This computer cannot remember passwords.</exception>
    public void RememberPassword(long connectionId, string password) =>
        store.SetProtectedPassword(connectionId, (secretStore ?? throw new InvalidOperationException("This computer cannot remember passwords."))
            .Protect(System.Text.Encoding.UTF8.GetBytes(password)));

    /// <summary>Deletes the remembered password, if any.</summary>
    public void ForgetPassword(long connectionId) => store.SetProtectedPassword(connectionId, null);

    /// <summary>The remembered password, or null when none is saved or it cannot be decrypted, for example on another computer.</summary>
    private string? RememberedPassword(long connectionId) =>
        store.ProtectedPassword(connectionId) is { } saved && secretStore?.Unprotect(saved) is { } password
            ? System.Text.Encoding.UTF8.GetString(password)
            : null;

    /// <summary>Deletes an unused Connection. The caller asks the user to confirm first.</summary>
    /// <exception cref="InvalidOperationException">A Job uses the Connection; nothing is deleted.</exception>
    public void DeleteConnection(long connectionId)
    {
        if (!store.DeleteConnection(connectionId))
            throw new InvalidOperationException("Jobs use this Connection. Move them to another Connection first.");
    }

    public Job AddJob(string name, long connectionId, string database, string folder) => store.AddJob(name, connectionId, database, folder);

    /// <summary>
    /// Saves every field of the Job. A folder that is not found can be saved. The file pattern and Exclusions are stored with '/';
    /// the folder is stored exactly as entered.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A threads Override is not 1 to 32; nothing is saved.</exception>
    public Job UpdateJob(Job job)
    {
        CheckThreads(job.Overrides.Threads);
        job = job with { FilePattern = ToSlashes(job.FilePattern), Exclusions = job.Exclusions.Select(ToSlashes).ToArray() };
        store.UpdateJob(job);
        return job;
    }

    /// <summary>All Jobs, the most recent activity (added, edited or started) first.</summary>
    public IReadOnlyList<Job> Jobs() => store.Jobs();

    /// <summary>Adds a Job with the same definition under a new name. Its history and its error are not copied.</summary>
    public Job CopyJob(long jobId, string name) => store.Jobs(store.CopyJob(jobId, name)).Single();

    /// <summary>Deletes the Job and its history. The caller asks the user to confirm first.</summary>
    /// <exception cref="InvalidOperationException">The Job has an Active pass, or one is signing in; nothing is deleted.</exception>
    public void DeleteJob(long jobId)
    {
        // Claimed like a Pass, so no Pass starts while the Job is deleted.
        var claimed = busyJobs.TryAdd(jobId, null);
        try
        {
            if (!claimed || !store.DeleteJob(jobId))
                throw new InvalidOperationException("The Job has a Pass in progress. Delete it after the Pass ends.");
        }
        finally
        {
            if (claimed) busyJobs.TryRemove(jobId, out _);
        }
    }

    /// <summary>The error of the Job's last Pass that failed to start or ended with an error, kept until it is dismissed; else null.</summary>
    public string? LastError(long jobId) => store.LastError(jobId);

    public void DismissError(long jobId) => store.SetLastError(jobId, null);

    /// <summary>The Execution with each Script's latest Attempt and every Pass, or null when it is not found.</summary>
    public Execution? GetExecution(long id) => store.GetExecution(id);

    /// <summary>The values of the settings that no Connection or Job overrides.</summary>
    public Settings GlobalDefaults() => store.GlobalDefaults();

    /// <summary>Saves the Global defaults. They apply from the next Execution.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Threads is not 1 to 32.</exception>
    public void SaveGlobalDefaults(Settings settings)
    {
        CheckThreads(settings.Threads);
        store.SaveGlobalDefaults(settings);
    }

    private static void CheckThreads(int? threads)
    {
        if (threads is not { } n) return;
        ArgumentOutOfRangeException.ThrowIfLessThan(n, 1, nameof(Settings.Threads));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(n, Settings.MaxThreads, nameof(Settings.Threads));
    }

    /// <summary>Light, Dark or System. It applies at once and changes no Job, so it is saved apart from the Global defaults.</summary>
    public Appearance Appearance() => store.Appearance();

    public void SaveAppearance(Appearance appearance) => store.SaveAppearance(appearance);

    /// <summary>The Job's most recent Execution, or null before its first.</summary>
    public Execution? LastExecution(long jobId) => store.LastExecutionId(jobId) is { } id ? store.GetExecution(id) : null;

    /// <summary>Connects once with what the user entered. Returns the reason the connection failed, or null.</summary>
    public async Task<string?> TestConnectionAsync(Target target, CancellationToken cancellationToken = default)
    {
        if (target.SignIn == SignIn.Windows && !OperatingSystem.IsWindows()) return Connection.WindowsOnly;
        try
        {
            await using (await targetDatabase.ConnectAsync(target, cancellationToken)) { }
            return null;
        }
        catch (TargetConnectionException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Starts a new Execution of the Job: uses the remembered password or asks for it (Windows sign-in needs none), connects once,
    /// then runs the Job's <see cref="ScriptList"/>, fixed at start. Scripts start in run order, as many at a time as the threads
    /// setting (the Job's Override, else the Connection's, else the Global default), each in its own session. Each file is read when
    /// it starts and run batch by batch. Each Script's result is saved the moment it finishes, and every change is reported to <paramref name="progress"/>, from any thread.
    /// Returns null when the user cancels the password prompt; then nothing runs.
    /// When another Job's Active pass has the same Target, <paramref name="confirmSameTarget"/> gets a warning and returns false to cancel;
    /// then nothing runs and nothing is recorded. Without it the Pass runs.
    /// <paramref name="cancellationToken"/> stops the Pass: before the Pass is recorded, also while the password prompt, Validate before
    /// running or the warning is open, nothing is recorded, nothing runs and it returns null; after that, it cancels the Pass like
    /// <see cref="Cancel"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// No Script matches, or the Job already has an Active pass or one that is signing in; nothing was asked or run.
    /// </exception>
    /// <exception cref="ValidationFailedException">
    /// Validate before running is on and a Script is Invalid; nothing ran and no Execution is recorded. Resume and Rerun selected validate
    /// only the Scripts that their Pass runs, when the Execution recorded the setting on.
    /// </exception>
    /// <exception cref="DirectoryNotFoundException">The Job's folder is not found; nothing was asked or run.</exception>
    /// <exception cref="TargetConnectionException">
    /// The connection failed, or the Connection has a <see cref="Connection.Warning"/>; no Script ran and no Execution is recorded.
    /// </exception>
    /// <remarks>A Pass that fails to start or ends with a failed Script leaves its error on the Job: see <see cref="LastError"/>.</remarks>
    public Task<Execution?> StartAsync(long jobId, Func<Connection, Task<string?>> askPassword, IProgress<Execution>? progress = null,
        Func<string, Task<bool>>? confirmSameTarget = null, CancellationToken cancellationToken = default) =>
        WithLastErrorAsync(jobId, () =>
        {
            var job = store.Jobs(jobId).Single();
            var paths = ScriptList(job);
            if (paths.Count == 0) throw new InvalidOperationException($"No script matches the file pattern {job.FilePattern}.");
            var connection = store.Connections(job.ConnectionId).Single();
            var settings = job.Overrides.Over(connection.Overrides.Over(store.GlobalDefaults()));
            return RunPassAsync(jobId, connection, job.Database, job.Folder, PassKind.Start, askPassword, confirmSameTarget, progress,
                settings.ValidateBeforeRunning ? paths : null, pass => store.AddExecution(job, connection, paths, settings, pass), cancellationToken);
        });

    /// <summary>
    /// Starts a Resume Pass of the Execution: like <see cref="StartAsync"/>, but it runs only the Failed and Cancelled Scripts, each in a
    /// new Attempt, with the script list, Connection, database and settings that the Execution recorded. Succeeded Scripts keep their
    /// status. Returns null when the user cancels the password prompt or the same-Target warning, or <paramref name="cancellationToken"/>
    /// stops it before the Pass is recorded; then nothing runs.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The Execution is not the Job's most recent, has a Pass in progress, or has no Failed or Cancelled Script; nothing ran.
    /// </exception>
    /// <exception cref="TargetConnectionException">The connection failed; no Script ran and no Pass is recorded.</exception>
    public Task<Execution?> ResumeAsync(long executionId, Func<Connection, Task<string?>> askPassword, IProgress<Execution>? progress = null,
        Func<string, Task<bool>>? confirmSameTarget = null, CancellationToken cancellationToken = default) =>
        RerunAsync(executionId, PassKind.Resume, _ => true, askPassword, confirmSameTarget, progress, cancellationToken);

    /// <summary>
    /// Starts a Rerun selected Pass of the Execution: like <see cref="ResumeAsync"/>, but it runs only the chosen Scripts that are Failed or
    /// Cancelled. <paramref name="paths"/> are Script paths as the Execution lists them.
    /// </summary>
    /// <exception cref="InvalidOperationException">As for <see cref="ResumeAsync"/>, or no chosen Script is Failed or Cancelled.</exception>
    public Task<Execution?> RerunSelectedAsync(long executionId, IEnumerable<string> paths, Func<Connection, Task<string?>> askPassword,
        IProgress<Execution>? progress = null, Func<string, Task<bool>>? confirmSameTarget = null, CancellationToken cancellationToken = default)
    {
        var chosen = paths.ToHashSet();
        return RerunAsync(executionId, PassKind.RerunSelected, s => chosen.Contains(s.Path), askPassword, confirmSameTarget, progress,
            cancellationToken);
    }

    private Task<Execution?> RerunAsync(long executionId, PassKind kind, Func<Script, bool> chosen, Func<Connection, Task<string?>> askPassword,
        Func<string, Task<bool>>? confirmSameTarget, IProgress<Execution>? progress, CancellationToken cancellationToken)
    {
        var execution = store.GetExecution(executionId) ?? throw new InvalidOperationException("The Execution is not found.");
        return WithLastErrorAsync(execution.JobId, () =>
        {
            if (store.LastExecutionId(execution.JobId) != execution.Id)
                throw new InvalidOperationException("Only the most recent Execution can be resumed.");
            if (execution.Result is null) throw new InvalidOperationException("The Execution has a Pass in progress.");
            var ordinals = execution.Scripts.Select((s, i) => (s, i))
                .Where(x => x.s.Status is ScriptStatus.Failed or ScriptStatus.Cancelled && chosen(x.s)).Select(x => x.i).ToList();
            if (ordinals.Count == 0) throw new InvalidOperationException("No Failed or Cancelled Script is chosen.");
            var (connection, folder, _) = store.Recorded(executionId);
            var validate = execution.Settings.ValidateBeforeRunning ? ordinals.Select(i => execution.Scripts[i].Path).ToList() : null;
            return RunPassAsync(execution.JobId, connection, connection.DefaultDatabase, folder, kind, askPassword, confirmSameTarget, progress,
                validate, pass =>
            {
                pass = pass with { Number = execution.Passes.Count + 1 };
                store.AddPass(executionId, pass, ordinals);
                var scripts = execution.Scripts.ToArray();
                foreach (var i in ordinals)
                    scripts[i] = new Script(scripts[i].Path, ScriptStatus.Queued, Pass: pass.Number,
                        EarlierAttempts: [.. scripts[i].EarlierAttempts, scripts[i] with { EarlierAttempts = [], Messages = "" }]);
                return execution with { Scripts = scripts, Passes = [.. execution.Passes, pass], Result = null };
            }, cancellationToken);
        });
    }

    /// <summary>
    /// Claims the Job for one Pass until it ends, and keeps the error of a Pass that fails to start, ends with a failed Script or stops
    /// on an unexpected error on the Job: see <see cref="LastError"/>.
    /// </summary>
    private async Task<Execution?> WithLastErrorAsync(long jobId, Func<Task<Execution?>> run)
    {
        // In this process only: one instance runs for each data folder. Not kept as the Job's error, which belongs to the running Pass.
        if (!busyJobs.TryAdd(jobId, null)) throw new InvalidOperationException("The Job has a Pass in progress.");
        Execution? execution;
        try
        {
            execution = await run();
        }
        catch (Exception ex)
        {
            store.SetLastError(jobId, ex switch
            {
                TargetConnectionException => $"Nothing ran: the connection failed. {ex.Message}",
                InvalidOperationException or IOException => $"Nothing ran. {ex.Message}",
                _ => $"The Pass stopped on an unexpected error. {ex.Message}",
            });
            throw;
        }
        finally
        {
            busyJobs.TryRemove(jobId, out _);
        }
        if (execution is not null) SetPassError(execution);
        return execution;
    }

    /// <summary>Keeps the error of the Execution's latest Pass on its Job when a Script of that Pass failed, except by a force stop.</summary>
    private void SetPassError(Execution execution)
    {
        if (execution.LatestPassScripts.Where(s => s.Status == ScriptStatus.Failed && s.Error != Script.ForceStopped).ToList() is [var first, ..] failed)
            store.SetLastError(execution.JobId, $"Pass {execution.LatestPass.Number} of Execution {execution.Number} failed: " +
                $"{Scripts(failed.Count)} failed. First: {first.Path}");
    }

    private static string Scripts(int count) => $"{count} Script{(count == 1 ? "" : "s")}";

    /// <summary>
    /// Crash recovery: ends every Pass that the app left in progress when it closed unexpectedly. Its Running Scripts become Failed with
    /// <see cref="Script.Interrupted"/> and its Queued Scripts become Cancelled, so Resume reruns them. Call it once at startup, before the main
    /// window opens and before any Pass starts, and only while this instance holds the data folder. Returns the warning for the user,
    /// or null when no Pass was in progress.
    /// </summary>
    public string? RecoverInterrupted()
    {
        var lines = new List<string>();
        var interrupted = 0;
        foreach (var id in store.InProgressExecutionIds())
        {
            var execution = store.GetExecution(id)!;
            var pass = execution.LatestPass;
            var scripts = execution.Scripts.Select(s => s.Status switch
            {
                ScriptStatus.Running => s with { Status = ScriptStatus.Failed, Error = Script.Interrupted },
                ScriptStatus.Queued => s with { Status = ScriptStatus.Cancelled },
                _ => s,
            }).ToArray();
            var changed = scripts.Select((s, i) => (Ordinal: i, Script: s)).Where(c => c.Script != execution.Scripts[c.Ordinal]).ToList();
            var ended = execution with { Scripts = scripts };
            store.UpdateScripts(id, changed);
            store.FinishPass(id, pass.Number, Result(ended.LatestPassScripts.ToList()), Result(scripts));
            var (failed, cancelled) = (changed.Count(c => c.Script.Status == ScriptStatus.Failed), changed.Count(c => c.Script.Status == ScriptStatus.Cancelled));
            // Each Job that recovery changed keeps an error (US-7), also when no Script failed.
            if (failed > 0) SetPassError(ended);
            else if (cancelled > 0)
                store.SetLastError(execution.JobId, $"Pass {pass.Number} of Execution {execution.Number} was interrupted: " +
                    $"{Scripts(cancelled)} {(cancelled == 1 ? "was" : "were")} marked Cancelled.");
            interrupted += failed;
            lines.Add($"In {store.Jobs(execution.JobId).Single().Name} on {pass.ServerName}, " +
                $"{Scripts(failed)} {(failed == 1 ? "was" : "were")} marked Failed (Interrupted) and " +
                $"{Scripts(cancelled)} {(cancelled == 1 ? "was" : "were")} marked Cancelled.");
        }
        if (lines.Count == 0) return null;
        return string.Join(" ", ["SQL Script Runner closed unexpectedly last time.", .. lines,
            .. interrupted > 0 ? ["The interrupted Scripts may be partly applied."] : Array.Empty<string>()]);
    }

    /// <summary>
    /// The Target with the remembered password, or the one the user enters; Windows sign-in needs none. Null when the user cancels the
    /// password prompt.
    /// </summary>
    /// <exception cref="TargetConnectionException">The Connection has a <see cref="Connection.Warning"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> stopped it, also while the prompt is open.</exception>
    private async Task<Target?> SignInAsync(Connection connection, string database, Func<Connection, Task<string?>> askPassword,
        CancellationToken cancellationToken)
    {
        if (connection.Warning is { } warning) throw new TargetConnectionException(warning);
        var password = connection.SignIn == SignIn.Windows ? ""
            : RememberedPassword(connection.Id) ?? await askPassword(connection).WaitAsync(cancellationToken);
        return password is null ? null
            : new Target(connection.Server, database, connection.Login, password, connection.TrustServerCertificate, connection.SignIn);
    }

    /// <summary>
    /// Signs in, connects once and validates the <paramref name="validate"/> Scripts, if any, then records the Pass with
    /// <paramref name="record"/>, which returns the Execution with the Pass's Scripts Queued, and runs them. Returns null when the user
    /// cancels the password prompt or the same-Target warning, or <paramref name="cancellationToken"/> stops it before the Pass is recorded.
    /// After that, the token cancels the Pass like <see cref="Cancel"/>. The Pass always ends, also on an unexpected error.
    /// </summary>
    /// <exception cref="ValidationFailedException">A Script to validate is Invalid; nothing is recorded.</exception>
    private async Task<Execution?> RunPassAsync(long jobId, Connection connection, string database, string folder, PassKind kind,
        Func<Connection, Task<string?>> askPassword, Func<string, Task<bool>>? confirmSameTarget, IProgress<Execution>? progress,
        IReadOnlyList<string>? validate, Func<Pass, Execution> record, CancellationToken cancellationToken)
    {
        Target target;
        SessionIdentity identity;
        try
        {
            if (await SignInAsync(connection, database, askPassword, cancellationToken) is not { } signedIn) return null;
            target = signedIn;
            await using (var session = await targetDatabase.ConnectAsync(target, cancellationToken))
            {
                identity = await session.IdentityAsync(cancellationToken);
                if (validate is not null && await ValidateAsync(session, folder, validate, cancellationToken) is { Invalid: > 0 } validation)
                    throw new ValidationFailedException(validation);
            }
            // Set before the warning, so two Passes that connect at once both warn.
            busyJobs[jobId] = (identity.ServerName, identity.Database);
            var sameTarget = busyJobs.Where(j => j.Key != jobId && j.Value is var (server, db) &&
                    server.Equals(identity.ServerName, StringComparison.OrdinalIgnoreCase) && db.Equals(identity.Database, StringComparison.OrdinalIgnoreCase))
                .Select(j => store.Jobs(j.Key).SingleOrDefault()?.Name).OfType<string>().ToList();
            if (sameTarget.Count > 0 && confirmSameTarget is not null && !await confirmSameTarget(
                    $"The Job{(sameTarget.Count == 1 ? "" : "s")} {string.Join(", ", sameTarget)} {(sameTarget.Count == 1 ? "has a Pass" : "have Passes")} " +
                    $"in progress on the same Target, {identity.ServerName}, {identity.Database}.").WaitAsync(cancellationToken))
                return null;
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            return null; // stopped before the Pass was recorded, whatever the stop interrupted: nothing ran
        }
        var execution = record(new Pass(1, kind, time.GetUtcNow(), Environment.UserName, identity.Login, identity.ServerName, identity.Database));
        var pass = execution.Passes[^1];
        var settings = execution.Settings;
        var scripts = execution.Scripts.ToArray();
        void Update(Func<int, Script, Script> change)
        {
            // Serialized, so snapshots and saved rows change together, in order.
            lock (scripts)
            {
                var changed = scripts.Select((s, i) => (Ordinal: i, Script: change(i, s))).Where(c => c.Script != scripts[c.Ordinal]).ToList();
                foreach (var (i, script) in changed) scripts[i] = script;
                store.UpdateScripts(execution.Id, changed);
                progress?.Report(execution with { Scripts = scripts.ToArray() });
            }
        }
        var active = new ActivePass(() => Update((_, s) => s.Status == ScriptStatus.Queued ? s with { Status = ScriptStatus.Cancelled } : s));
        activePasses[execution.Id] = active;
        // Before the first report: a stop that came after the check above cancels every Script before one starts.
        using var stopping = cancellationToken.Register(active.CancelQueued);
        var (passResult, result) = (ExecutionResult.Failed, ExecutionResult.Failed);
        try
        {
            progress?.Report(execution);
            await RunScriptsAsync();
        }
        catch (Exception ex)
        {
            // Ends the Scripts that an unexpected error left Queued or Running, without a report: the report can be what failed.
            lock (scripts)
            {
                var unfinished = scripts.Select((s, i) => (Ordinal: i, Script: s.Status switch
                {
                    ScriptStatus.Queued => s with { Status = ScriptStatus.Cancelled },
                    ScriptStatus.Running => s with { Status = ScriptStatus.Failed, Error = ex.Message },
                    _ => s,
                })).Where(c => c.Script != scripts[c.Ordinal]).ToList();
                foreach (var (i, script) in unfinished) scripts[i] = script;
                store.UpdateScripts(execution.Id, unfinished);
            }
            throw;
        }
        finally
        {
            activePasses.TryRemove(execution.Id, out _);
            (passResult, result) = (Result((execution with { Scripts = scripts }).LatestPassScripts.ToList()), Result(scripts));
            store.FinishPass(execution.Id, pass.Number, passResult, result);
        }
        return execution with { Scripts = scripts, Passes = [.. execution.Passes.SkipLast(1), pass with { Result = passResult }], Result = result };

        // The Pass's Scripts start in run order, each when a thread is free. After a failure with Stop on first failure, or after Cancel
        // or Force stop, the queued ones are Cancelled and none starts.
        async Task RunScriptsAsync()
        {
            using var threads = new SemaphoreSlim(settings.Threads);
            var running = new List<Task>();
            try
            {
                foreach (var index in Enumerable.Range(0, scripts.Length).Where(i => scripts[i].Pass == pass.Number).ToList())
                {
                    await threads.WaitAsync();
                    Update((j, s) => j == index && s.Status == ScriptStatus.Queued ? s with { Status = ScriptStatus.Running, StartedAt = time.GetUtcNow() } : s);
                    if (scripts[index].Status != ScriptStatus.Running) break;
                    running.Add(Task.Run(async () =>
                    {
                        var messages = new MessageLog();
                        var key = (execution.Id, scripts[index].Path);
                        runningMessages[key] = messages;
                        try
                        {
                            var error = await RunScriptAsync(target, Path.Combine(folder, scripts[index].Path), messages.Add, active.ForceStop.Token);
                            var stop = error is not null && settings.StopOnFailure;
                            Update((j, s) => j == index ? s with
                            {
                                Status = error is null ? ScriptStatus.Succeeded : ScriptStatus.Failed,
                                Error = error,
                                Duration = time.GetUtcNow() - s.StartedAt,
                                Messages = messages.ToString(),
                            } : stop && s.Status == ScriptStatus.Queued ? s with { Status = ScriptStatus.Cancelled } : s);
                        }
                        finally
                        {
                            // After the Attempt saved its messages, so a reader always finds them in one place or the other.
                            runningMessages.TryRemove(key, out _);
                            threads.Release();
                        }
                    }));
                }
            }
            catch
            {
                // The Scripts that started finish before the Pass ends.
                await Task.WhenAll(running).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                throw;
            }
            await Task.WhenAll(running);
        }
    }

    // Each Job with a Pass from its start until it ends, including while it signs in, by Job id; with its Target once connected.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, (string Server, string Database)?> busyJobs = new();

    // The Active pass of each Execution, by Execution id.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, ActivePass> activePasses = new();

    /// <summary>Lets Cancel and Force stop reach an Active pass. CancelQueued marks its queued Scripts Cancelled.</summary>
    private sealed record ActivePass(Action CancelQueued)
    {
        // Not disposed: it has no timer, and Force stop can come at any moment.
        public CancellationTokenSource ForceStop { get; } = new();
    }

    /// <summary>
    /// Cancels the Execution's Active pass, like Stop on first failure: no new Script starts, running Scripts finish and queued Scripts
    /// become Cancelled. The caller asks the user to confirm first. Does nothing when no Pass is in progress.
    /// </summary>
    public void Cancel(long executionId)
    {
        if (activePasses.TryGetValue(executionId, out var pass)) pass.CancelQueued();
    }

    /// <summary>
    /// Force stops the Execution's Active pass: queued Scripts become Cancelled, and every running command is cancelled on the server.
    /// Each stopped Script rolls back its open transaction, closes its session and becomes Failed with <see cref="Script.ForceStopped"/>.
    /// The caller warns the user that running Scripts may be partly applied, and asks to confirm. Does nothing when no Pass is in progress.
    /// </summary>
    public void ForceStop(long executionId)
    {
        if (!activePasses.TryGetValue(executionId, out var pass)) return;
        pass.CancelQueued();
        pass.ForceStop.Cancel();
    }

    /// <summary>
    /// The result of an Execution or a Pass, from each Script's latest Attempt: Failed if any Script failed for a reason other than a
    /// force stop, else Cancelled if any Script is Cancelled or was force stopped, else Succeeded.
    /// </summary>
    private static ExecutionResult Result(IReadOnlyCollection<Script> scripts) =>
        scripts.Any(s => s is { Status: ScriptStatus.Failed } && s.Error != Script.ForceStopped) ? ExecutionResult.Failed
        : scripts.Any(s => s.Status == ScriptStatus.Cancelled || s.Error == Script.ForceStopped) ? ExecutionResult.Cancelled
        : ExecutionResult.Succeeded;

    /// <summary>
    /// Reads one Script from disk and runs its batches in its own session, with no transaction around them, so finished batches stay
    /// committed. The first batch error stops the Script. A transaction that the Script leaves open is rolled back before the session
    /// closes; a Script that otherwise succeeded then fails. A force stop cancels the running batch on the server, and the Script fails
    /// with <see cref="Script.ForceStopped"/>. Returns the error message, or null on success.
    /// </summary>
    private async Task<string?> RunScriptAsync(Target target, string path, Action<string> onMessage, CancellationToken forceStop)
    {
        try
        {
            var batches = ScriptFile.Split(await ScriptFile.ReadAsync(path));
            await using var session = await targetDatabase.ConnectAsync(target, forceStop);
            var error = await RunBatchesAsync();
            return await session.RollbackAsync() && error is null ? "Script left a transaction open; rolled back" : error;

            async Task<string?> RunBatchesAsync()
            {
                try
                {
                    foreach (var batch in batches)
                        for (var run = 0; run < batch.Count; run++)
                            if (await session.ExecuteBatchAsync(batch.Sql, onMessage, forceStop) is { } failure) return batch.ErrorText(failure);
                    return null;
                }
                catch (OperationCanceledException) when (forceStop.IsCancellationRequested)
                {
                    return Script.ForceStopped;
                }
            }
        }
        catch (OperationCanceledException) when (forceStop.IsCancellationRequested)
        {
            return Script.ForceStopped; // while it connected
        }
        // Any other error too, for example a broken connection while it rolls back: the Script fails with it and the Pass goes on.
        catch (Exception ex)
        {
            return ScriptError(ex, path);
        }
    }

    /// <summary>The error of a Script that could not be read, validated or run, as the user reads it.</summary>
    private static string ScriptError(Exception ex, string path) =>
        ex is FileNotFoundException or DirectoryNotFoundException ? $"File not found: {path}" : ex.Message;

    // The messages of each running Attempt, by Execution id and Script path.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(long, string), MessageLog> runningMessages = new();

    /// <summary>
    /// The messages so far of the Script's running Attempt, or null when it is not running. A finished Attempt keeps its messages in
    /// <see cref="Script.Messages"/>.
    /// </summary>
    public string? RunningMessages(long executionId, string path) =>
        runningMessages.TryGetValue((executionId, path), out var messages) ? messages.ToString() : null;

    /// <summary>The messages of one Attempt, one per line: at most 1 MB (UTF-8), then one truncation line. Lines can come from any thread.</summary>
    private sealed class MessageLog
    {
        private const int Limit = 1024 * 1024;
        private readonly System.Text.StringBuilder text = new();
        private int bytes;
        private bool truncated;

        public void Add(string line)
        {
            lock (text)
            {
                if (truncated) return;
                bytes += System.Text.Encoding.UTF8.GetByteCount(line) + 1;
                truncated = bytes > Limit;
                text.Append(truncated ? "…output truncated" : line).Append('\n');
            }
        }

        public override string ToString()
        {
            lock (text) return text.ToString();
        }
    }
}

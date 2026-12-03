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

    // The only writer of Script state, Pass ends and the Job's error.
    private ExecutionLedger Ledger => field ??= new(store, this.time);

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
        Setting.Check(connection.Overrides);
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

    /// <summary>
    /// True when the Connection exists with the same server, sign-in method and login as <paramref name="signedIn"/> (server and login
    /// ignore case), so its remembered password belongs to that sign-in. False when the Connection changed or was deleted after an
    /// Execution recorded it.
    /// </summary>
    public bool SignInUnchanged(Connection signedIn) => store.Connections(signedIn.Id).SingleOrDefault() is { } c && c.SignIn == signedIn.SignIn &&
        string.Equals(c.Server, signedIn.Server, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(c.Login, signedIn.Login, StringComparison.OrdinalIgnoreCase);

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
        Setting.Check(job.Overrides);
        job = WithSlashes(job);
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

    public void DismissError(long jobId) => Ledger.DismissError(jobId);

    /// <summary>The Execution with each Script's latest Attempt and every Pass, or null when it is not found.</summary>
    public Execution? GetExecution(long id) => store.GetExecution(id);

    /// <summary>The values of the settings that no Connection or Job overrides.</summary>
    public Settings GlobalDefaults() => store.GlobalDefaults();

    /// <summary>Saves the Global defaults. They apply from the next Execution.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Threads is not 1 to 32.</exception>
    public void SaveGlobalDefaults(Settings settings)
    {
        Setting.Check(settings);
        store.SaveGlobalDefaults(settings);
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
    /// Starts a new Execution of the Job and returns its <see cref="ActivePass"/> at once; the Pass runs off the caller's thread. It uses
    /// the remembered password or asks <paramref name="prompts"/> for it (Windows sign-in needs none), connects once, then runs the Job's
    /// <see cref="ScriptList"/>, fixed at start. Scripts start in run order, as many at a time as the threads setting (the Job's Override,
    /// else the Connection's, else the Global default), each in its own session. Each file is read when it starts and run batch by batch.
    /// Each Script's result is saved the moment it finishes, and every change shows in <see cref="ActivePass.Execution"/>.
    /// The Pass ends with null when the user cancels the password prompt; then nothing runs.
    /// When another Job's Active pass has the same Target, <paramref name="prompts"/> gets a warning and can cancel the Pass; then nothing
    /// runs and nothing is recorded.
    /// </summary>
    /// <remarks>
    /// <see cref="ActivePass.Completion"/> fails with these errors:
    /// <list type="bullet">
    /// <item><see cref="InvalidOperationException"/>: no Script matches, or the Job already has an Active pass; nothing was asked or run.</item>
    /// <item><see cref="ValidationFailedException"/>: Validate before running is on and a Script is Invalid; nothing ran and no Execution
    /// is recorded. Resume and Rerun selected validate only the Scripts that their Pass runs, when the Execution recorded the setting on.</item>
    /// <item><see cref="DirectoryNotFoundException"/>: the Job's folder is not found; nothing was asked or run.</item>
    /// <item><see cref="TargetConnectionException"/>: the connection failed, or the Connection has a <see cref="Connection.Warning"/>; no
    /// Script ran and no Execution is recorded.</item>
    /// </list>
    /// A Pass that fails to start or ends with a failed Script leaves its error on the Job: see <see cref="LastError"/>.
    /// </remarks>
    public ActivePass Start(long jobId, IPassPrompts prompts) => new(prompts, active => active.ClaimAsync(jobId, busyJobs, Ledger, () =>
    {
        var job = store.Jobs(jobId).Single();
        var paths = ScriptList(job);
        if (paths.Count == 0) throw new InvalidOperationException($"No script matches the file pattern {job.FilePattern}.");
        var connection = store.Connections(job.ConnectionId).Single();
        var settings = Setting.ResolveAll(job.Overrides, connection.Overrides, store.GlobalDefaults());
        return RunPassAsync(active, connection, job.Database, job.Folder, PassKind.Start, settings.ValidateBeforeRunning ? paths : null,
            pass => Ledger.Begin(job, connection, paths, settings, pass, active.Reports));
    }));

    /// <summary>
    /// Starts a Resume Pass of the Execution: like <see cref="Start"/>, but it runs only the Failed and Cancelled Scripts, each in a
    /// new Attempt, with the script list, Connection, database and settings that the Execution recorded. Succeeded Scripts keep their
    /// status. The Pass ends with null when the user cancels the password prompt or the same-Target warning, or it stops before it is
    /// recorded; then nothing runs.
    /// </summary>
    /// <remarks>
    /// <see cref="ActivePass.Completion"/> fails with <see cref="InvalidOperationException"/> when the Execution is not found, is not the
    /// Job's most recent, has a Pass in progress, or has no Failed or Cancelled Script; nothing ran. It fails with
    /// <see cref="TargetConnectionException"/> when the connection failed; no Script ran and no Pass is recorded.
    /// </remarks>
    public ActivePass Resume(long executionId, IPassPrompts prompts) => Rerun(executionId, PassKind.Resume, _ => true, prompts);

    /// <summary>
    /// Starts a Rerun selected Pass of the Execution: like <see cref="Resume"/>, but it runs only the chosen Scripts that are Failed or
    /// Cancelled. <paramref name="paths"/> are Script paths as the Execution lists them. <see cref="ActivePass.Completion"/> fails as for
    /// <see cref="Resume"/>, or when no chosen Script is Failed or Cancelled.
    /// </summary>
    public ActivePass RerunSelected(long executionId, IEnumerable<string> paths, IPassPrompts prompts)
    {
        var chosen = paths.ToHashSet();
        return Rerun(executionId, PassKind.RerunSelected, s => chosen.Contains(s.Path), prompts);
    }

    private ActivePass Rerun(long executionId, PassKind kind, Func<Script, bool> chosen, IPassPrompts prompts) => new(prompts, active =>
    {
        var execution = store.GetExecution(executionId) ?? throw new InvalidOperationException("The Execution is not found.");
        return active.ClaimAsync(execution.JobId, busyJobs, Ledger, () =>
        {
            if (store.LastExecutionId(execution.JobId) != execution.Id)
                throw new InvalidOperationException("Only the most recent Execution can be resumed.");
            if (execution.Result is null) throw new InvalidOperationException("The Execution has a Pass in progress.");
            var ordinals = execution.Scripts.Select((s, i) => (s, i))
                .Where(x => x.s.Status is ScriptStatus.Failed or ScriptStatus.Cancelled && chosen(x.s)).Select(x => x.i).ToList();
            if (ordinals.Count == 0) throw new InvalidOperationException("No Failed or Cancelled Script is chosen.");
            var validate = execution.Settings.ValidateBeforeRunning ? ordinals.Select(i => execution.Scripts[i].Path).ToList() : null;
            return RunPassAsync(active, execution.Connection, execution.Database, execution.Folder, kind, validate,
                pass => Ledger.Begin(execution, ordinals, pass, active.Reports));
        });
    });

    /// <summary>
    /// Crash recovery: ends every Pass that the app left in progress when it closed unexpectedly. Its Running Scripts become Failed with
    /// <see cref="FailReason.Interrupted"/> and its Queued Scripts become Cancelled, so Resume reruns them. Call it once at startup, before the main
    /// window opens and before any Pass starts, and only while this instance holds the data folder. Returns the warning for the user,
    /// or null when no Pass was in progress.
    /// </summary>
    public string? RecoverInterrupted() => Ledger.EndInterrupted();

    /// <summary>
    /// The Target with the remembered password, or the one the user enters; Windows sign-in needs none. The remembered password is used
    /// only when the Connection is <see cref="SignInUnchanged"/>. Null when the user cancels the
    /// password prompt.
    /// </summary>
    /// <exception cref="TargetConnectionException">The Connection has a <see cref="Connection.Warning"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> stopped it, also while the prompt is open.</exception>
    private async Task<Target?> SignInAsync(Connection connection, string database, IPassPrompts prompts, CancellationToken cancellationToken)
    {
        if (connection.Warning is { } warning) throw new TargetConnectionException(warning);
        var password = connection.SignIn == SignIn.Windows ? ""
            : (SignInUnchanged(connection) ? RememberedPassword(connection.Id) : null) ?? await prompts.AskPassword(connection).WaitAsync(cancellationToken);
        return password is null ? null
            : new Target(connection.Server, database, connection.Login, password, connection.TrustServerCertificate, connection.SignIn);
    }

    /// <summary>
    /// Signs in, connects once and validates the <paramref name="validate"/> Scripts, if any, then records the Pass with
    /// <paramref name="record"/>, which returns its record with the Pass's Scripts Queued, and runs them. Returns null when the user
    /// cancels the password prompt or the same-Target warning, or <paramref name="active"/> stops before the Pass is recorded.
    /// The Pass always ends, also on an unexpected error.
    /// </summary>
    /// <exception cref="ValidationFailedException">A Script to validate is Invalid; nothing is recorded.</exception>
    private async Task<Execution?> RunPassAsync(ActivePass active, Connection connection, string database, string folder, PassKind kind,
        IReadOnlyList<string>? validate, Func<Pass, ExecutionLedger.PassRecord> record)
    {
        var (jobId, stopping) = (active.JobId, active.Stopping);
        Target target;
        SessionIdentity identity;
        try
        {
            if (await SignInAsync(connection, database, active.Prompts, stopping) is not { } signedIn) return null;
            target = signedIn;
            await using (var session = await targetDatabase.ConnectAsync(target, stopping))
            {
                identity = await session.IdentityAsync(stopping);
                if (validate is not null && await ValidateAsync(session, folder, validate, stopping) is { Invalid: > 0 } validation)
                    throw new ValidationFailedException(validation);
            }
            // Set before the warning, so two Passes that connect at once both warn.
            busyJobs[jobId] = (identity.ServerName, identity.Database);
            var sameTarget = busyJobs.Where(j => j.Key != jobId && j.Value is var (server, db) &&
                    server.Equals(identity.ServerName, StringComparison.OrdinalIgnoreCase) && db.Equals(identity.Database, StringComparison.OrdinalIgnoreCase))
                .Select(j => store.Jobs(j.Key).SingleOrDefault()?.Name).OfType<string>().ToList();
            if (sameTarget.Count > 0 && !await active.Prompts.ConfirmSameTarget(
                    $"The Job{(sameTarget.Count == 1 ? "" : "s")} {string.Join(", ", sameTarget)} {(sameTarget.Count == 1 ? "has a Pass" : "have Passes")} " +
                    $"in progress on the same Target, {identity.ServerName}, {identity.Database}.").WaitAsync(stopping))
                return null;
            stopping.ThrowIfCancellationRequested();
        }
        catch (Exception) when (stopping.IsCancellationRequested)
        {
            return null; // stopped before the Pass was recorded, whatever the stop interrupted: nothing ran
        }
        var ledger = active.Recorded(record(new Pass(1, kind, time.GetUtcNow(), Environment.UserName, identity.Login, identity.ServerName, identity.Database)));
        var execution = ledger.Execution;
        Exception? unexpected = null;
        try
        {
            active.Reports.Report(execution);
            await RunScriptsAsync();
        }
        catch (Exception ex)
        {
            unexpected = ex;
            throw;
        }
        finally
        {
            execution = active.End(unexpected);
        }
        return execution;

        // The Pass's Scripts start in run order, each when a thread is free. After a failure with Stop on first failure, or after Cancel
        // or Force stop, the queued ones are Cancelled and none starts.
        async Task RunScriptsAsync()
        {
            using var threads = new SemaphoreSlim(execution.Settings.Threads);
            var running = new List<Task>();
            try
            {
                var pass = execution.LatestPass.Number;
                foreach (var index in Enumerable.Range(0, execution.Scripts.Count).Where(i => execution.Scripts[i].Pass == pass).ToList())
                {
                    await threads.WaitAsync();
                    if (!ledger.Start(index)) break;
                    running.Add(Task.Run(async () =>
                    {
                        var path = execution.Scripts[index].Path;
                        var messages = active.Running(path);
                        try
                        {
                            var failure = await RunScriptAsync(target, Path.Combine(folder, path), messages.Add, active.ForceStopping);
                            ledger.Finish(index, messages.ToString(), failure);
                        }
                        finally
                        {
                            active.Finished(path);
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

    /// <summary>
    /// Reads one Script from disk and runs its batches in its own session, with no transaction around them, so finished batches stay
    /// committed. The first batch error stops the Script. A transaction that the Script leaves open is rolled back before the session
    /// closes; a Script that otherwise succeeded then fails. A force stop cancels the running batch on the server, and the Script fails
    /// with <see cref="FailReason.ForceStopped"/>. Returns why it failed, or null on success.
    /// </summary>
    private async Task<(FailReason Reason, string? Error)?> RunScriptAsync(Target target, string path, Action<string> onMessage, CancellationToken forceStop)
    {
        try
        {
            var batches = ScriptFile.Split(await ScriptFile.ReadAsync(path));
            await using var session = await targetDatabase.ConnectAsync(target, forceStop);
            var failure = await RunBatchesAsync();
            return await session.RollbackAsync() && failure is null ? (FailReason.Error, "Script left a transaction open; rolled back") : failure;

            async Task<(FailReason, string?)?> RunBatchesAsync()
            {
                try
                {
                    foreach (var batch in batches)
                        for (var run = 0; run < batch.Count; run++)
                            if (await session.ExecuteBatchAsync(batch.Sql, onMessage, forceStop) is { } failure)
                                return (FailReason.Error, batch.ErrorText(failure));
                    return null;
                }
                catch (OperationCanceledException) when (forceStop.IsCancellationRequested)
                {
                    return (FailReason.ForceStopped, null);
                }
            }
        }
        catch (OperationCanceledException) when (forceStop.IsCancellationRequested)
        {
            return (FailReason.ForceStopped, null); // while it connected
        }
        // Any other error too, for example a broken connection while it rolls back: the Script fails with it and the Pass goes on.
        catch (Exception ex)
        {
            return (FailReason.Error, ScriptError(ex, path));
        }
    }

    /// <summary>The error of a Script that could not be read, validated or run, as the user reads it.</summary>
    private static string ScriptError(Exception ex, string path) =>
        ex is FileNotFoundException or DirectoryNotFoundException ? $"File not found: {path}" : ex.Message;
}

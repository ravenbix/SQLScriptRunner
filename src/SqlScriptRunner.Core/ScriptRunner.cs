namespace SqlScriptRunner.Core;

/// <summary>The application core: Connections, Jobs and Executions, stored in the local SQLite database.</summary>
/// <param name="time">The clock for start times and durations. Defaults to the system clock.</param>
/// <param name="secretStore">Encrypts remembered passwords (ADR-0002). Null when this computer cannot remember them.</param>
public sealed partial class ScriptRunner(string databasePath, ITargetDatabase targetDatabase, TimeProvider? time = null,
    ISecretStore? secretStore = null)
{
    private readonly Store store = new(databasePath);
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
    public Connection UpdateConnection(Connection connection, string? password = null)
    {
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
    public Job UpdateJob(Job job)
    {
        job = job with { FilePattern = ToSlashes(job.FilePattern), Exclusions = job.Exclusions.Select(ToSlashes).ToArray() };
        store.UpdateJob(job);
        return job;
    }

    /// <summary>All Jobs, the most recent activity (added, edited or started) first.</summary>
    public IReadOnlyList<Job> Jobs() => store.Jobs();

    /// <summary>The Execution with each Script's latest Attempt and every Pass, or null when it is not found.</summary>
    public Execution? GetExecution(long id) => store.GetExecution(id);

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
    /// Starts a new Execution of the Job: uses the remembered password or asks for it (Windows sign-in needs none), connects once, then runs the Job's <see cref="ScriptList"/>,
    /// fixed at start, one at a time in run order. Each file is one batch. Each Script's result is saved the moment it
    /// finishes, and every change is reported to <paramref name="progress"/>.
    /// Returns null when the user cancels the password prompt; then nothing runs.
    /// </summary>
    /// <exception cref="InvalidOperationException">No Script matches; nothing was asked or run.</exception>
    /// <exception cref="DirectoryNotFoundException">The Job's folder is not found; nothing was asked or run.</exception>
    /// <exception cref="TargetConnectionException">The connection failed, or the Connection has a <see cref="Connection.Warning"/>; no Script ran and nothing is recorded.</exception>
    public async Task<Execution?> StartAsync(long jobId, Func<Connection, Task<string?>> askPassword, IProgress<Execution>? progress = null)
    {
        var job = store.Jobs(jobId).Single();
        var paths = ScriptList(job);
        if (paths.Count == 0) throw new InvalidOperationException($"No script matches the file pattern {job.FilePattern}.");
        var connection = store.Connections(job.ConnectionId).Single();
        if (connection.Warning is { } warning) throw new TargetConnectionException(warning);
        var password = connection.SignIn == SignIn.Windows ? "" : RememberedPassword(connection.Id) ?? await askPassword(connection);
        if (password is null) return null;
        var target = new Target(connection.Server, job.Database, connection.Login, password, connection.TrustServerCertificate, connection.SignIn);
        SessionIdentity identity;
        await using (var session = await targetDatabase.ConnectAsync(target))
            identity = await session.IdentityAsync();
        var pass = new Pass(1, PassKind.Start, time.GetUtcNow(), Environment.UserName, identity.Login, identity.ServerName, identity.Database);

        // shortcut: the skeleton runs one Script at a time, without stop on failure or validation, and records that;
        // #23, #25 and #30 record the resolved settings instead.
        var execution = store.AddExecution(job, connection, paths, new Settings(1, false, false), pass);
        progress?.Report(execution);
        var scripts = execution.Scripts.ToArray();
        void Update(int i, Script script)
        {
            scripts[i] = script;
            store.UpdateScript(execution.Id, i, script);
            progress?.Report(execution with { Scripts = scripts.ToArray() });
        }
        for (var i = 0; i < scripts.Length; i++)
        {
            Update(i, scripts[i] with { Status = ScriptStatus.Running, StartedAt = time.GetUtcNow() });
            var error = await RunScriptAsync(target, Path.Combine(job.Folder, scripts[i].Path));
            Update(i, scripts[i] with
            {
                Status = error is null ? ScriptStatus.Succeeded : ScriptStatus.Failed,
                Error = error,
                Duration = time.GetUtcNow() - scripts[i].StartedAt,
            });
        }

        var result = scripts.All(s => s.Status == ScriptStatus.Succeeded) ? ExecutionResult.Succeeded : ExecutionResult.Failed;
        store.FinishPass(execution.Id, pass.Number, result, result);
        return execution with { Scripts = scripts, Passes = [pass with { Result = result }], Result = result };
    }

    /// <summary>Runs one Script as one batch in its own session. Returns the error message, or null on success.</summary>
    private async Task<string?> RunScriptAsync(Target target, string path)
    {
        try
        {
            var sql = await File.ReadAllTextAsync(path);
            await using var session = await targetDatabase.ConnectAsync(target);
            // shortcut: one file is one batch; #22 splits on GO and reports the line in the file.
            return await session.ExecuteBatchAsync(sql) is { } error ? $"Line {Math.Max(error.Line, 1)} (batch 1): {error.Message}" : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TargetConnectionException)
        {
            return ex is FileNotFoundException or DirectoryNotFoundException ? $"File not found: {path}" : ex.Message;
        }
    }
}

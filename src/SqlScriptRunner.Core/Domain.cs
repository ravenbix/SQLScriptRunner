namespace SqlScriptRunner.Core;

/// <summary>How a Connection signs in: with a SQL login and its password, or as the user who is signed in to Windows.</summary>
public enum SignIn { SqlLogin, Windows }

/// <summary>
/// A named, reusable server and sign-in with a default database. Login is empty for Windows sign-in.
/// TrustServerCertificate accepts a server certificate that no trusted authority signed, such as a self-signed one.
/// PasswordRemembered is true when an encrypted password is saved for the SQL login.
/// Overrides replace the Global defaults for every Job on the Connection, unless the Job overrides them too.
/// </summary>
public sealed record Connection(long Id, string Name, string Server, string Login, string DefaultDatabase, bool TrustServerCertificate = false,
    SignIn SignIn = SignIn.SqlLogin, bool PasswordRemembered = false, Overrides? Overrides = null)
{
    public Overrides Overrides { get; init; } = Overrides ?? new();

    public const string WindowsOnly = "Windows sign-in is available only on Windows";

    /// <summary>Why Validate and Start cannot use this Connection on this computer; else null.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Warning => SignIn == SignIn.Windows && !OperatingSystem.IsWindows() ? WindowsOnly : null;
}

/// <summary>A named, reusable definition of what to run: a Connection, a database, a folder and the files in it to run.</summary>
/// <param name="FilePattern">The file names to run, with '/' for a folder level.</param>
/// <param name="Exclusions">Paths relative to the folder, with '/', that match the pattern but must not run.</param>
/// <param name="Overrides">Replace the Connection's Overrides and the Global defaults.</param>
public sealed record Job(long Id, string Name, long ConnectionId, string Database, string Folder, string FilePattern = "*.sql", bool IncludeSubfolders = true,
    IReadOnlyList<string>? Exclusions = null, Overrides? Overrides = null)
{
    public IReadOnlyList<string> Exclusions { get; init; } = Exclusions ?? [];
    public Overrides Overrides { get; init; } = Overrides ?? new();

    // Exclusions are a set: their order does not matter.
    public bool Equals(Job? other) => other is not null &&
        (Id, Name, ConnectionId, Database, Folder, FilePattern, IncludeSubfolders, Overrides) ==
        (other.Id, other.Name, other.ConnectionId, other.Database, other.Folder, other.FilePattern, other.IncludeSubfolders, other.Overrides) &&
        Exclusions.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(other.Exclusions);

    public override int GetHashCode() => HashCode.Combine(Id, Name, ConnectionId, Database, Folder, FilePattern, IncludeSubfolders);
}

public enum ScriptStatus { Queued, Running, Succeeded, Failed, Cancelled }

public enum ExecutionResult { Succeeded, Failed, Cancelled }

/// <summary>
/// Why a Script failed: an error while it ran, a force stop by the user, or an app that closed unexpectedly while it ran. Its status
/// stays Failed.
/// </summary>
public enum FailReason { Error, ForceStopped, Interrupted }

/// <summary>What started a Pass.</summary>
public enum PassKind { Start, Resume, RerunSelected }

/// <summary>One Attempt at a Script: a file in an Execution's script list, identified by its path relative to the Job's folder.</summary>
/// <param name="StartedAt">When the Script started running; null while Queued.</param>
/// <param name="Duration">How long the Script ran; null until it finishes.</param>
/// <param name="Pass">The number of the Pass that made this Attempt.</param>
/// <param name="Messages">
/// PRINT, informational messages and row counts, one per line, at most 1 MB. Set when the Attempt finishes; while it runs, see
/// <see cref="ScriptRunner.RunningMessages"/>.
/// </param>
/// <param name="EarlierAttempts">The Script's Attempts in earlier Passes, oldest first, without their messages.</param>
/// <param name="Reason">Why the Script failed; null unless it is Failed. <see cref="Error"/> is the text for the reason.</param>
public sealed record Script(
    string Path,
    ScriptStatus Status,
    string? Error = null,
    DateTimeOffset? StartedAt = null,
    TimeSpan? Duration = null,
    int Pass = 1,
    string Messages = "",
    IReadOnlyList<Script>? EarlierAttempts = null,
    FailReason? Reason = null)
{
    public IReadOnlyList<Script> EarlierAttempts { get; init; } = EarlierAttempts ?? [];

    /// <summary>The error of a Script that the user force stopped. It does not make the Execution Failed.</summary>
    public const string ForceStopped = "Force stopped by user";

    /// <summary>The error of a Script that was running when the app closed unexpectedly. It may be partly applied.</summary>
    public const string Interrupted = "Interrupted";

    /// <summary>The error the user reads for a Script that failed for the reason: the fixed text, else <paramref name="error"/>.</summary>
    internal static string? ErrorText(FailReason reason, string? error) => reason switch
    {
        FailReason.ForceStopped => ForceStopped,
        FailReason.Interrupted => Interrupted,
        _ => error,
    };
}

/// <summary>One Start, Resume or Rerun selected within an Execution, numbered from 1.</summary>
/// <param name="OsUser">The user signed in to the operating system who started the Pass.</param>
/// <param name="ServerLogin">The sign-in the server reported for the Pass (<c>SUSER_SNAME()</c>).</param>
/// <param name="ServerName">The name the server reported for itself when the Pass connected (<c>@@SERVERNAME</c>).</param>
/// <param name="DatabaseName">The database the server reported when the Pass connected (<c>DB_NAME()</c>).</param>
/// <param name="Result">The outcome of the Scripts that ran in this Pass; null while it is in progress.</param>
public sealed record Pass(
    int Number, PassKind Kind, DateTimeOffset StartedAt, string OsUser, string ServerLogin, string ServerName, string DatabaseName,
    ExecutionResult? Result = null);

/// <summary>
/// One start of a Job. Number counts the Job's Executions from 1. Connection, Database, Folder, Settings, FilePattern and
/// IncludeSubfolders are the values recorded when it started; Resume and Rerun selected use them. The recorded Connection has its id,
/// name, server, sign-in, login and trust setting, but no default database and no Overrides. Result is null while a Pass is in progress.
/// </summary>
public sealed record Execution(
    long Id,
    long JobId,
    int Number,
    Connection Connection,
    string Database,
    string Folder,
    IReadOnlyList<Script> Scripts,
    IReadOnlyList<Pass> Passes,
    Settings Settings,
    ExecutionResult? Result = null,
    string FilePattern = "*.sql",
    bool IncludeSubfolders = true)
{
    public Pass LatestPass => Passes[^1];

    /// <summary>The Scripts whose latest Attempt the latest Pass made.</summary>
    public IEnumerable<Script> LatestPassScripts => Scripts.Where(s => s.Pass == LatestPass.Number);

    /// <summary>How many Scripts have the status, by their latest Attempt.</summary>
    public int Count(ScriptStatus status) => Scripts.Count(s => s.Status == status);
}

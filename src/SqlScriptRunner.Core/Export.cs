using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SqlScriptRunner.Core;

/// <summary>
/// The content of an export file: Connections and Jobs without passwords or history. Ids are keys within the file only; a Job's
/// ConnectionId names a Connection in the file.
/// </summary>
public sealed record ExportFile(IReadOnlyList<Connection> Connections, IReadOnlyList<Job> Jobs)
{
    public const string Marker = "SQL Script Runner export";

    // No default: a file without the marker is not an export.
    public string? Format { get; init; }

    public int Version { get; init; } = 1;
}

/// <summary>What to bring in from an <see cref="ExportFile"/>, by file id.</summary>
/// <param name="JobIds">The Jobs to import. Each brings its Connection.</param>
/// <param name="ConnectionIds">Connections to import, also when no chosen Job uses them.</param>
/// <param name="Reuse">Connections whose <see cref="ScriptRunner.Match"/> is used instead of a new Connection.</param>
public sealed record ImportChoice(IReadOnlyCollection<long> JobIds, IReadOnlyCollection<long> ConnectionIds, IReadOnlyCollection<long> Reuse);

// Export and import of Jobs and Connections (US-13).
public sealed partial class ScriptRunner
{
    public const long MaxExportSize = 10 * 1024 * 1024;

    public const string ExportTooLarge = "This file is too large to be an export from SQL Script Runner";

    public const string NotAnExport = "This file is not an export from SQL Script Runner, or it is damaged";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// Writes the Jobs, the Connections they use and the other given Connections to the file, with their Overrides and Trust server
    /// certificate option. Login names are written; passwords and history never are.
    /// </summary>
    public void Export(string path, IEnumerable<long> jobIds, IEnumerable<long> connectionIds)
    {
        var jobs = store.Jobs().Where(j => jobIds.Contains(j.Id)).ToList();
        var used = connectionIds.Concat(jobs.Select(j => j.ConnectionId)).ToHashSet();
        var connections = store.Connections().Where(c => used.Contains(c.Id)).Select(c => c with { PasswordRemembered = false }).ToList();
        File.WriteAllText(path, JsonSerializer.Serialize(new ExportFile(connections, jobs) { Format = ExportFile.Marker }, Json));
    }

    /// <summary>
    /// Reads an export file and checks every value before anything is imported. A relative Job folder, as a file written by hand may
    /// hold, is made full against the export file's folder.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The file is larger than <see cref="MaxExportSize"/> (<see cref="ExportTooLarge"/>), or it is not a valid export (<see cref="NotAnExport"/>).
    /// </exception>
    public static ExportFile ReadExport(string path)
    {
        if (new FileInfo(path).Length > MaxExportSize) throw new InvalidDataException(ExportTooLarge);
        ExportFile? file;
        try
        {
            file = JsonSerializer.Deserialize<ExportFile>(File.ReadAllText(path), Json);
        }
        catch (JsonException)
        {
            file = null;
        }
        if (file is not { Format: ExportFile.Marker, Connections: not null, Jobs: not null } ||
            file.Connections.Any(c => c is null || c.Name is null || c.Server is null || c.Login is null || c.DefaultDatabase is null ||
                !Enum.IsDefined(c.SignIn) || !ValidOverrides(c.Overrides)) ||
            file.Connections.DistinctBy(c => c.Id).Count() != file.Connections.Count ||
            file.Jobs.DistinctBy(j => j?.Id).Count() != file.Jobs.Count ||
            file.Jobs.Any(j => j is null || j.Name is null || j.Database is null || j.Folder is null || j.FilePattern is null ||
                j.Exclusions.Any(e => e is null) || !ValidOverrides(j.Overrides) || file.Connections.All(c => c.Id != j.ConnectionId)))
            throw new InvalidDataException(NotAnExport);
        var exportFolder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return file with { Jobs = file.Jobs.Select(j => IsRelative(j.Folder) ? j with { Folder = Path.GetFullPath(j.Folder, exportFolder) } : j).ToList() };

        static bool ValidOverrides(Overrides? overrides) => overrides is not null && Setting.Valid(overrides);

        // A Windows path such as C:\Releases or \\server\share is not rooted on macOS or Linux, but it is not relative either.
        static bool IsRelative(string folder) => folder.Length > 0 && !Path.IsPathRooted(folder) &&
            !(folder.Length >= 2 && folder[1] == ':') && !folder.StartsWith('\\');
    }

    /// <summary>The Connection here with the same server, sign-in method and login name as the imported one; else null.</summary>
    public Connection? Match(Connection imported) => store.Connections().FirstOrDefault(c => c.SignIn == imported.SignIn &&
        string.Equals(c.Server, imported.Server, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(c.Login, imported.Login, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Adds the chosen Jobs and Connections in one transaction: if it fails, nothing is imported. Nothing is overwritten: a name that
    /// exists gets the import date and time added, for example "Release 43 (2026-11-30 12:14:58)", then a number if that name exists too.
    /// A Job keeps its folder as read; its file pattern and Exclusions are stored with '/', as UpdateJob stores them.
    /// An imported Connection has no remembered password, so its first Pass asks for it. Returns the added Jobs.
    /// </summary>
    /// <exception cref="InvalidDataException">A chosen Job's Connection is not in the file; nothing is imported.</exception>
    public IReadOnlyList<Job> Import(ExportFile file, ImportChoice choice)
    {
        var jobs = file.Jobs.Where(j => choice.JobIds.Contains(j.Id)).Select(WithSlashes).ToList();
        var wanted = choice.ConnectionIds.Concat(jobs.Select(j => j.ConnectionId)).ToHashSet();
        var connections = file.Connections.Where(c => wanted.Contains(c.Id)).ToList();
        var reuse = new Dictionary<long, long>();
        foreach (var connection in connections.Where(c => choice.Reuse.Contains(c.Id)))
            if (Match(connection) is { } match) reuse[connection.Id] = match.Id;
        var stamp = time.GetLocalNow().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        return store.Import(connections, reuse, jobs, stamp).Select(id => store.Jobs(id).Single()).ToList();
    }
}

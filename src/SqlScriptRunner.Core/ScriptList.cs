using System.Text.RegularExpressions;

namespace SqlScriptRunner.Core;

// The script list rules (US-2): file pattern, subfolders, Exclusions and run order.
public sealed partial class ScriptRunner
{
    /// <summary>The Scripts a new Execution of the Job runs, as relative paths with '/', in run order.</summary>
    /// <exception cref="DirectoryNotFoundException">The folder is not found.</exception>
    public static IReadOnlyList<string> ScriptList(Job job)
    {
        var excluded = job.Exclusions.Select(ToSlashes).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return MatchingFiles(job).Where(path => !excluded.Contains(path)).ToList();
    }

    /// <summary>The files that match the Job's file pattern, Exclusions included, in run order. The Setup list shows these.</summary>
    /// <exception cref="DirectoryNotFoundException">The folder is not found.</exception>
    public static IReadOnlyList<string> MatchingFiles(Job job)
    {
        var patterns = Patterns(job).Select(p => (Regex: PatternRegex(p), HasFolder: p.Contains('/'))).ToList();
        return Directory.EnumerateFiles(job.Folder, "*", new EnumerationOptions { RecurseSubdirectories = job.IncludeSubfolders })
            .Select(path => ToSlashes(Path.GetRelativePath(job.Folder, path)))
            // A pattern with a folder matches the relative path; any other pattern matches the file name at every depth.
            .Where(path => patterns.Any(p => p.Regex.IsMatch(p.HasFolder ? path : path[(path.LastIndexOf('/') + 1)..])))
            .Order(RunOrder)
            .ToList();
    }

    /// <summary>True when Include subfolders is off and a pattern names a folder, so that pattern matches nothing.</summary>
    public static bool PatternNamesFolderWithoutSubfolders(Job job) => !job.IncludeSubfolders && Patterns(job).Any(p => p.Contains('/'));

    private static IEnumerable<string> Patterns(Job job) =>
        ToSlashes(job.FilePattern).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>'*' is any run of characters and '?' is one character, both within one folder level.</summary>
    private static Regex PatternRegex(string pattern) => new(
        "^" + Regex.Escape(pattern).Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]") + "$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Compares paths one folder level at a time, ordinal and case-insensitive.</summary>
    private static readonly Comparer<string> RunOrder = Comparer<string>.Create((x, y) =>
    {
        var (a, b) = (x.Split('/'), y.Split('/'));
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            var c = StringComparer.OrdinalIgnoreCase.Compare(a[i], b[i]);
            if (c != 0) return c;
        }
        // Equal ignoring case only on a case-sensitive file system: keep the order stable.
        return a.Length != b.Length ? a.Length - b.Length : StringComparer.Ordinal.Compare(x, y);
    });

    private static string ToSlashes(string path) => path.Replace('\\', '/');
}

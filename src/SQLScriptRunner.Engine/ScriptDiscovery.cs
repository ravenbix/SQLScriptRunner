using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SQLScriptRunner.Engine;

/// <summary>A Script found in a script folder. <see cref="RelativePath"/> uses "/", keeps its case and is in Unicode NFC.</summary>
public sealed record DiscoveredScript(string RelativePath, string FullPath);

/// <summary>
/// The Scripts of a script folder in Run order.
/// <see cref="Unreadable"/> has the full path of each folder and file that discovery could not read.
/// <see cref="Conflicts"/> has each group of relative paths that differ only in case or in normalisation form.
/// </summary>
public sealed record ScriptDiscoveryResult(
    IReadOnlyList<DiscoveredScript> Scripts,
    IReadOnlyList<string> Unreadable,
    IReadOnlyList<IReadOnlyList<string>> Conflicts);

public static class ScriptDiscovery
{
    /// <exception cref="DirectoryNotFoundException">The script folder does not exist.</exception>
    public static ScriptDiscoveryResult Discover(string scriptFolder)
    {
        var root = new DirectoryInfo(scriptFolder);
        if (!root.Exists)
        {
            throw new DirectoryNotFoundException($"Script folder not found: {scriptFolder}");
        }

        var scripts = new List<DiscoveredScript>();
        var unreadable = new List<string>();
        Walk(root, "", scripts, unreadable);

        scripts.Sort((x, y) => ComparePaths(x.RelativePath, y.RelativePath));
        unreadable.Sort(StringComparer.Ordinal);
        var conflicts = scripts
            .GroupBy(script => script.RelativePath, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => (IReadOnlyList<string>)group.Select(script => script.RelativePath).ToList())
            .ToList();

        return new ScriptDiscoveryResult(scripts, unreadable, conflicts);
    }

    private static void Walk(DirectoryInfo folder, string prefix, List<DiscoveredScript> scripts, List<string> unreadable)
    {
        List<FileSystemInfo> entries;
        try
        {
            entries = folder.EnumerateFileSystemInfos().ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            unreadable.Add(folder.FullName);
            return;
        }

        foreach (var entry in entries)
        {
            try
            {
                if (entry.Name.StartsWith('.')
                    || (OperatingSystem.IsWindows() && entry.Attributes.HasFlag(FileAttributes.Hidden)))
                {
                    continue;
                }

                // Normalize throws ArgumentException for a name that is not valid Unicode.
                var relativePath = prefix + entry.Name.Normalize(NormalizationForm.FormC);
                if (entry is DirectoryInfo subfolder)
                {
                    // A link target means a symlink or a junction: do not follow it.
                    if (subfolder.LinkTarget is null)
                    {
                        Walk(subfolder, relativePath + "/", scripts, unreadable);
                    }
                }
                else if (entry.Name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
                {
                    // Open the file to prove that a Run can read it.
                    using (new FileStream(entry.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                    }

                    scripts.Add(new DiscoveredScript(relativePath, entry.FullName));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                unreadable.Add(entry.FullName);
            }
        }
    }

    internal static int ComparePaths(string x, string y)
    {
        var xSegments = x.Split('/');
        var ySegments = y.Split('/');
        for (var i = 0; i < Math.Min(xSegments.Length, ySegments.Length); i++)
        {
            var result = StringComparer.OrdinalIgnoreCase.Compare(xSegments[i], ySegments[i]);
            if (result != 0)
            {
                return result;
            }
        }

        var byLength = xSegments.Length.CompareTo(ySegments.Length);
        return byLength != 0 ? byLength : string.CompareOrdinal(x, y);
    }
}

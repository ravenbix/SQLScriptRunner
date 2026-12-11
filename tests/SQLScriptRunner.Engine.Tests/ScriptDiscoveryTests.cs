using System;
using System.IO;
using System.Linq;
using Xunit;

namespace SQLScriptRunner.Engine.Tests;

public sealed class ScriptDiscoveryTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ssr-discovery-");

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
        {
            // Give back the access that a test removed, so that the delete works.
            foreach (var directory in _folder.EnumerateDirectories("*", SearchOption.AllDirectories))
            {
                directory.UnixFileMode |= UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            }
        }

        _folder.Delete(recursive: true);
    }

    private string Add(string relativePath)
    {
        // GetFullPath changes "/" to the separator of the OS.
        var path = Path.GetFullPath(Path.Combine(_folder.FullName, relativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "SELECT 1;");
        return path;
    }

    private ScriptDiscoveryResult Discover() => ScriptDiscovery.Discover(_folder.FullName);

    private string[] DiscoveredPaths() => Discover().Scripts.Select(script => script.RelativePath).ToArray();

    [Fact]
    public void Scripts_are_found_at_each_depth_with_slash_separated_relative_paths()
    {
        Add("a.sql");
        Add("one/b.sql");
        Add("one/two/three/c.sql");

        Assert.Equal(["a.sql", "one/b.sql", "one/two/three/c.sql"], DiscoveredPaths());
    }

    [Fact]
    public void A_Script_is_a_file_with_the_sql_extension_in_any_case_and_keeps_its_case()
    {
        Add("Upper.SQL");
        Add("mixed.Sql");
        Add("notes.txt");
        Add("sql");
        Add("backup.sql.bak");

        Assert.Equal(["mixed.Sql", "Upper.SQL"], DiscoveredPaths());
    }

    [Fact]
    public void A_folder_with_a_sql_name_is_not_a_Script()
    {
        Add("folder.sql/a.sql");

        Assert.Equal(["folder.sql/a.sql"], DiscoveredPaths());
    }

    [Fact]
    public void Each_Script_has_the_full_path_of_its_file()
    {
        var path = Add("one/a.sql");

        Assert.Equal(path, Assert.Single(Discover().Scripts).FullPath);
    }

    [Fact]
    public void Names_that_start_with_a_dot_are_skipped_and_a_folder_with_all_its_contents()
    {
        Add("a.sql");
        Add(".hidden.sql");
        Add(".git/b.sql");
        Add(".git/deep/c.sql");

        Assert.Equal(["a.sql"], DiscoveredPaths());
    }

    [Fact]
    public void Items_with_the_Hidden_attribute_are_skipped_on_Windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Hidden attribute is for Windows only.");
        Add("a.sql");
        var file = Add("hidden.sql");
        Add("hidden-folder/b.sql");
        File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.Hidden);
        var folder = new DirectoryInfo(Path.Combine(_folder.FullName, "hidden-folder"));
        folder.Attributes |= FileAttributes.Hidden;

        Assert.Equal(["a.sql"], DiscoveredPaths());
    }

    [Fact]
    public void A_folder_symlink_is_not_followed()
    {
        Add("real/a.sql");
        CreateSymbolicLink(
            () => Directory.CreateSymbolicLink(
                Path.Combine(_folder.FullName, "link"),
                Path.Combine(_folder.FullName, "real")));

        Assert.Equal(["real/a.sql"], DiscoveredPaths());
    }

    [Fact]
    public void A_sql_file_that_is_a_symlink_is_a_Script()
    {
        var target = Add("target.txt");
        CreateSymbolicLink(() => File.CreateSymbolicLink(Path.Combine(_folder.FullName, "link.sql"), target));

        Assert.Equal(["link.sql"], DiscoveredPaths());
    }

    [Fact]
    public void The_relative_path_is_normalised_to_NFC()
    {
        // "e" + combining acute accent (NFD) becomes "é" (NFC).
        Add("café/é.sql");

        Assert.Equal(["café/é.sql"], DiscoveredPaths());
    }

    [Fact]
    public void Scripts_are_sorted_without_case_and_not_by_number_value()
    {
        Add("2_x.sql");
        Add("10_x.sql");
        Add("b.sql");
        Add("A.sql");
        Add("C.sql");

        Assert.Equal(["10_x.sql", "2_x.sql", "A.sql", "b.sql", "C.sql"], DiscoveredPaths());
    }

    [Fact]
    public void The_sort_compares_segment_by_segment()
    {
        // As whole strings, "a-b/c.sql" is before "a/z.sql", because "-" is before "/".
        Add("a-b/c.sql");
        Add("a/z.sql");
        Add("a.sql");

        Assert.Equal(["a/z.sql", "a-b/c.sql", "a.sql"], DiscoveredPaths());
    }

    [Fact]
    public void Paths_that_differ_only_in_case_are_reported_and_sorted_by_the_case_sensitive_compare()
    {
        Add("one/a.sql");
        Add("one/A.sql");
        Add("b.sql");
        Assert.SkipUnless(
            Directory.GetFiles(Path.Combine(_folder.FullName, "one")).Length == 2,
            "This file system is not case-sensitive.");

        var result = Discover();

        Assert.Equal(["b.sql", "one/A.sql", "one/a.sql"], result.Scripts.Select(script => script.RelativePath));
        Assert.Equal(["one/A.sql", "one/a.sql"], Assert.Single(result.Conflicts));
    }

    [Fact]
    public void Paths_that_differ_only_in_normalisation_form_are_reported()
    {
        Add("é.sql");
        Add("é.sql");
        Assert.SkipUnless(
            Directory.GetFiles(_folder.FullName).Length == 2,
            "This file system does not keep the normalisation form.");

        var result = Discover();

        Assert.Equal(["é.sql", "é.sql"], Assert.Single(result.Conflicts));
    }

    [Fact]
    public void Paths_with_no_conflict_and_no_read_problem_give_empty_reports()
    {
        Add("a.sql");
        Add("one/a.sql");

        var result = Discover();

        Assert.Empty(result.Conflicts);
        Assert.Empty(result.Unreadable);
    }

    [Fact]
    public void An_unreadable_file_is_reported_with_its_path()
    {
        Add("a.sql");
        var locked = Add("one/locked.sql");
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var result = Discover();

        Assert.Equal([locked], result.Unreadable);
        Assert.Equal(["a.sql"], result.Scripts.Select(script => script.RelativePath));
    }

    [Fact]
    public void An_unreadable_subfolder_is_reported_with_its_path()
    {
        Add("a.sql");
        Add("closed/b.sql");
        var closed = new DirectoryInfo(Path.Combine(_folder.FullName, "closed"));
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            Assert.Skip("The test removes access with a Unix file mode, and that does not stop a privileged user.");
        }
        else
        {
            closed.UnixFileMode = UnixFileMode.None;
        }

        var result = Discover();

        Assert.Equal([closed.FullName], result.Unreadable);
        Assert.Equal(["a.sql"], result.Scripts.Select(script => script.RelativePath));
    }

    [Fact]
    public void A_script_folder_that_does_not_exist_is_an_error()
    {
        var missing = Path.Combine(_folder.FullName, "missing");

        Assert.Throws<DirectoryNotFoundException>(() => ScriptDiscovery.Discover(missing));
    }

    private static void CreateSymbolicLink(Action create)
    {
        try
        {
            create();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Windows needs Developer Mode or an elevated process for a symlink.
            Assert.Skip("This user cannot create a symlink.");
        }
    }
}

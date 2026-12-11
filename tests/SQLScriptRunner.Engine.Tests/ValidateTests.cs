using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Xunit;

namespace SQLScriptRunner.Engine.Tests;

public sealed class ValidateTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ssr-validate-");

    public void Dispose() => _folder.Delete(recursive: true);

    private Job Job => new(1, "Release", _folder.FullName, 1);

    private void Add(string relativePath, string text)
    {
        var path = Path.GetFullPath(Path.Combine(_folder.FullName, relativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    private ValidateReport Local(Job? job = null, Action<int, int>? progress = null, CancellationToken? cancel = null) =>
        Validate.Local(job ?? Job, progress, cancel ?? TestContext.Current.CancellationToken);

    /// <summary>One line for each result: the severity, the path with the line, and the message.</summary>
    private static string[] Lines(ValidateReport report) =>
    [
        .. report.Results.Select(r =>
            $"{(r.IsError ? "Error" : "Warning")}|{r.Path}{(r.Line is { } line ? $":{line}" : "")}|{r.Message}"),
    ];

    [Fact]
    public void A_script_folder_that_is_not_there_gives_one_Validate_error_with_its_path()
    {
        var missing = Path.Combine(_folder.FullName, "gone");

        var report = Local(Job with { ScriptFolder = missing });

        Assert.Equal([$"Error||Script folder not found: {missing}"], Lines(report));
        Assert.Equal(0, report.ScriptsChecked);
    }

    [Fact]
    public void Each_occurrence_of_an_error_is_one_result_and_the_results_are_in_Script_order_with_errors_first()
    {
        Add("b/2.sql", "SELECT '$(Table)';\nGO 0\nSET PARSEONLY ON;\nGO;\n:r other.sql\nSELECT $(Again);\nSET PARSEONLY OFF;");
        Add("a.sql", "SELECT 1;\nGO SELECT 2\nSELECT 'open");
        Add("b/1.sql", "SELECT 1;\nGO\nSELECT 2;");

        var report = Local();

        Assert.Equal(
            [
                "Error|a.sql:2|A statement is on a GO line",
                "Error|a.sql:3|A string that starts on this line is still open at the end of the file",
                "Error|b/2.sql:2|Bad GO count '0': the count must be an integer from 1 to 2147483647",
                "Error|b/2.sql:3|SET PARSEONLY is not permitted in a Script",
                "Error|b/2.sql:4|GO; is not permitted: remove the semicolon",
                "Error|b/2.sql:5|SQLCMD command lines are not permitted in a Script",
                "Error|b/2.sql:7|SET PARSEONLY is not permitted in a Script",
                "Warning|b/2.sql:1|Script contains $(Name); v1 does not substitute variables",
            ],
            Lines(report));
        Assert.Equal((3, 2, 7, 1), (report.ScriptsChecked, report.ScriptsWithErrors, report.ErrorCount, report.WarningCount));
    }

    [Fact]
    public void A_warning_is_one_result_for_each_rule_in_each_Script()
    {
        Add("comment.sql", "-- no Batch\nGO 3\n/* nothing */");
        Add("variables.sql", "SELECT 1;\nSELECT $(One), $(Two);\nSELECT $(Three);");
        // 0xE9 is "é" in windows-1252 and is not valid UTF-8.
        File.WriteAllBytes(Path.Combine(_folder.FullName, "legacy.sql"), [.. "SELECT '"u8, 0xE9, .. "';"u8]);

        var report = Local();

        Assert.Equal(
            [
                "Warning|comment.sql|Script has no Batches",
                "Warning|legacy.sql|File decoded with the fallback encoding (windows-1252)",
                "Warning|variables.sql:2|Script contains $(Name); v1 does not substitute variables",
            ],
            Lines(report));
        Assert.Equal((3, 0, 0, 3), (report.ScriptsChecked, report.ScriptsWithErrors, report.ErrorCount, report.WarningCount));
    }

    [Fact]
    public void A_file_over_the_size_limit_of_the_Job_is_an_error_and_is_not_read()
    {
        Add("large.sql", "GO 0\n" + new string(' ', 1024 * 1024));
        Add("small.sql", "SELECT 1;");

        var report = Local(Job with { FileSizeLimitMb = 1 });

        Assert.Equal(["Error|large.sql|The file is larger than the file size limit of the Job (1 MB)"], Lines(report));
    }

    [Fact]
    public void A_script_folder_with_zero_Scripts_is_an_error()
    {
        Add("notes.txt", "SELECT 1;");

        Assert.Equal(["Error||The script folder has no Scripts"], Lines(Local()));
    }

    [Fact]
    public void An_unreadable_file_is_an_error_that_names_the_path()
    {
        Add("a.sql", "SELECT 1;");
        Add("locked.sql", "SELECT 1;");
        var locked = Path.Combine(_folder.FullName, "locked.sql");
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal([$"Error||Not readable: {locked}"], Lines(Local()));
    }

    [Fact]
    public void Paths_that_differ_only_in_normalisation_form_are_an_error_for_each_Script()
    {
        Add("e\u0301.sql", "SELECT 1;");
        Add("\u00e9.sql", "SELECT 1;");
        Assert.SkipUnless(
            Directory.GetFiles(_folder.FullName).Length == 2,
            "This file system does not keep the normalisation form.");

        var report = Local();

        Assert.Equal(
            Enumerable.Repeat("Error|\u00e9.sql|A different Script has this path with a different case or normalisation form", 2),
            Lines(report));
    }

    [Fact]
    public void The_check_reports_each_Script_and_stops_at_a_cancel()
    {
        Add("1.sql", "SELECT 1;");
        Add("2.sql", "SELECT 1;");
        Add("3.sql", "SELECT 1;");
        using var cancel = new CancellationTokenSource();
        var seen = new System.Collections.Generic.List<(int, int)>();

        Assert.Throws<OperationCanceledException>(() => Local(
            progress: (n, count) =>
            {
                seen.Add((n, count));
                if (n == 2)
                    cancel.Cancel();
            },
            cancel: cancel.Token));

        Assert.Equal([(1, 3), (2, 3)], seen);
    }

    [Fact]
    public void A_Resume_checks_only_the_Scripts_that_will_run_with_the_current_size_limit_and_a_missing_file_is_an_error()
    {
        Add("done.sql", "GO;");
        Add("added.sql", "GO;");
        Add("large.sql", "SELECT 1;\n" + new string(' ', 1024 * 1024));
        Add("warn.sql", "SELECT $(Name);");
        var gone = Path.Combine(_folder.FullName, "gone.sql");

        var report = Validate.Local(
            Job with { FileSizeLimitMb = 1 }, cancel: TestContext.Current.CancellationToken, only: ["large.sql", "gone.sql", "warn.sql"]);

        Assert.Equal(
            [
                "Error|large.sql|The file is larger than the file size limit of the Job (1 MB)",
                "Error|gone.sql|Not readable: Could not find file '" + gone + "'.",
                "Warning|warn.sql:1|Script contains $(Name); v1 does not substitute variables",
            ],
            Lines(report));
        Assert.Equal(3, report.ScriptsChecked);
    }
}

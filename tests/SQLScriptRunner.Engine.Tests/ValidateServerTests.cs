using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SQLScriptRunner.Engine.Tests;

/// <summary>The server phase of Validate, through the fake Executor.</summary>
public sealed class ValidateServerTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ssr-validate-server-");
    private readonly FakeExecutor _executor = new();

    public void Dispose() => _folder.Delete(recursive: true);

    private Job Job => new(1, "Release", _folder.FullName, 1);

    private void Add(string relativePath, string text)
    {
        var path = Path.GetFullPath(Path.Combine(_folder.FullName, relativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    private async Task<ValidateReport> ServerAsync(Action<int, int>? progress = null, CancellationToken? cancel = null)
    {
        var local = Validate.Local(Job, cancel: TestContext.Current.CancellationToken);
        await using var session = await _executor.OpenAsync(new RunTarget(1, "server", "db", null));
        return await Validate.ServerAsync(Job, local, session, progress, cancel ?? TestContext.Current.CancellationToken);
    }

    /// <summary>The fake server gives <paramref name="errors"/> for each Batch that contains <paramref name="marker"/>.</summary>
    private void ServerGives(string marker, params ServerError[] errors) =>
        _executor.CheckSyntax = batch =>
            Task.FromResult<IReadOnlyList<ServerError>?>(batch.Contains(marker, StringComparison.Ordinal) ? errors : []);

    /// <summary>One line for each result: the severity, the path with the line, the Batch, the error number, and the message.</summary>
    private static string[] Lines(ValidateReport report) =>
    [
        .. report.Results.Select(r =>
            $"{(r.IsError ? "Error" : "Warning")}|{r.Path}{(r.Line is { } line ? $":{line}" : "")}|{r.Batch}|{r.ErrorNumber}|{r.Message}"),
    ];

    [Fact]
    public async Task Validate_sets_NOEXEC_then_PARSEONLY_and_sends_each_Batch_one_time_on_one_connection()
    {
        Add("a.sql", "SELECT 1;\nGO 5\nSELECT 2;");
        Add("b.sql", "SELECT 3;");
        Add("c.sql", "-- no Batch");

        var report = await ServerAsync();

        Assert.Equal(
            [
                "SET NOEXEC ON", "SET PARSEONLY ON",
                "SET QUOTED_IDENTIFIER ON", "SELECT 1;", "SELECT 2;",
                "SET QUOTED_IDENTIFIER ON", "SELECT 3;",
            ],
            _executor.Checked);
        Assert.Single(_executor.Targets);
        Assert.True(report.SyntaxChecked);
        Assert.Equal(3, report.ScriptsChecked);
        Assert.Equal(["Warning|c.sql|||Script has no Batches"], Lines(report));
    }

    [Fact]
    public async Task The_server_phase_skips_each_Script_with_a_local_error_and_checks_all_others()
    {
        Add("1.sql", "SELECT 1;");
        Add("2.sql", "DELETE FROM t;\nGO\nSET PARSEONLY OFF;");
        Add("3.sql", "SELECT 3;");

        var report = await ServerAsync();

        Assert.Equal(["SELECT 1;", "SELECT 3;"], _executor.Checked.Where(batch => !batch.StartsWith("SET ", StringComparison.Ordinal)));
        Assert.DoesNotContain(_executor.Checked, batch => batch.Contains("OFF", StringComparison.Ordinal));
        Assert.Equal(["Error|2.sql:3|||SET PARSEONLY is not permitted in a Script"], Lines(report));
    }

    [Fact]
    public async Task A_Resume_sends_only_the_Scripts_that_will_run_to_the_server()
    {
        Add("1.sql", "SELECT 1;");
        Add("2.sql", "SELECT 2;");
        Add("3.sql", "SELECT 3;");
        string[] only = ["3.sql", "2.sql"];
        var local = Validate.Local(Job, cancel: TestContext.Current.CancellationToken, only: only);
        ServerGives("SELECT 2", new ServerError(102, 15, 1, "Incorrect syntax."));
        await using var session = await _executor.OpenAsync(new RunTarget(1, "server", "db", null));

        var report = await Validate.ServerAsync(Job, local, session, null, TestContext.Current.CancellationToken, only);

        Assert.Equal(["SELECT 3;", "SELECT 2;"], _executor.Checked.Where(batch => !batch.StartsWith("SET ", StringComparison.Ordinal)));
        Assert.Equal(["Error|2.sql:1|1|102|Incorrect syntax."], Lines(report));
        Assert.Equal(2, report.ScriptsChecked);
    }

    [Fact]
    public async Task A_Script_that_got_a_local_error_after_the_local_phase_does_not_go_to_the_server()
    {
        Add("1.sql", "SELECT 1;");
        var local = Validate.Local(Job, cancel: TestContext.Current.CancellationToken);
        Add("1.sql", "SET PARSEONLY OFF;\nDELETE FROM t;");
        await using var session = await _executor.OpenAsync(new RunTarget(1, "server", "db", null));

        var report = await Validate.ServerAsync(Job, local, session, null, TestContext.Current.CancellationToken);

        Assert.Equal(["SET NOEXEC ON", "SET PARSEONLY ON"], _executor.Checked);
        Assert.Equal(["Error|1.sql|||The file changed during Validate. Do Validate again."], Lines(report));
    }

    [Fact]
    public async Task A_class_15_error_is_a_Validate_error_with_the_file_line_the_Batch_number_and_the_error_number()
    {
        Add("a.sql", "SELECT 1;\nGO\n\nSELECT 2;\nSELEC 3;\nGO\nCREATE PROC p AS SELECT 1;\nSELECT $(Name);");
        _executor.CheckSyntax = batch => Task.FromResult<IReadOnlyList<ServerError>?>(
            batch.Contains("SELEC 3", StringComparison.Ordinal)
                ? [new(102, 15, 3, "Incorrect syntax near 'SELEC'."), new(156, 15, 3, "Incorrect syntax near the keyword 'AS'.")]
                : batch.Contains("PROC", StringComparison.Ordinal) ? [new(111, 15, 0, "'CREATE PROCEDURE' must be the first statement.")]
                : []);

        var report = await ServerAsync();

        // The Batch of line 3 starts with an empty line: the server line 3 is the file line 5.
        Assert.Equal(
            [
                "Error|a.sql:5|2|102|Incorrect syntax near 'SELEC'.",
                "Error|a.sql:5|2|156|Incorrect syntax near the keyword 'AS'.",
                "Error|a.sql|3|111|'CREATE PROCEDURE' must be the first statement.", // line 0 shows no line
                "Warning|a.sql:8|||Script contains $(Name); v1 does not substitute variables",
            ],
            Lines(report));
        Assert.Equal((3, 1, 1), (report.ErrorCount, report.WarningCount, report.ScriptsWithErrors));
        Assert.Equal("a.sql:5, Batch 2, error 102", report.Results[0].Location);
        Assert.Equal("a.sql, Batch 3, error 111", report.Results[2].Location);
    }

    [Fact]
    public async Task Errors_911_and_916_are_a_warning_that_names_the_database()
    {
        Add("a.sql", "USE gone;\nSELECT 1;");
        Add("b.sql", "USE secret;");
        _executor.CheckSyntax = batch => Task.FromResult<IReadOnlyList<ServerError>?>(
            batch.Contains("gone", StringComparison.Ordinal)
                ? [new(911, 16, 1, "Database 'gone' does not exist. Make sure that the name is entered correctly.")]
                : batch.Contains("secret", StringComparison.Ordinal)
                    ? [new(916, 14, 1, "The server principal \"deploy\" is not able to access the database \"secret\" under the current security context.")]
                    : []);

        var report = await ServerAsync();

        Assert.Equal(
            [
                "Warning|a.sql:1|1|911|Database 'gone' does not exist or the login has no access. The rest of this Batch was not checked.",
                "Warning|b.sql:1|1|916|Database 'secret' does not exist or the login has no access. The rest of this Batch was not checked.",
            ],
            Lines(report));
        Assert.Equal(0, report.ErrorCount);
    }

    [Fact]
    public async Task Each_other_server_error_with_the_connection_open_is_a_warning()
    {
        Add("a.sql", "SELECT 1;");
        ServerGives("SELECT 1", new ServerError(701, 19, 0, "There is insufficient system memory."));

        var report = await ServerAsync();

        Assert.Equal(["Warning|a.sql|1|701|The server could not check this Batch (error 701)"], Lines(report));
    }

    [Fact]
    public async Task The_results_stay_in_Script_order_with_the_errors_before_the_warnings_in_each_Script()
    {
        Add("1.sql", "SELECT $(Name);");
        Add("2.sql", "SELEC $(Name);");
        Add("3.sql", "SELECT 1;\nGO;");
        ServerGives("SELEC ", new ServerError(102, 15, 1, "Incorrect syntax."));

        var report = await ServerAsync();

        Assert.Equal(
            [
                "Warning|1.sql:1|||Script contains $(Name); v1 does not substitute variables",
                "Error|2.sql:1|1|102|Incorrect syntax.",
                "Warning|2.sql:1|||Script contains $(Name); v1 does not substitute variables",
                "Error|3.sql:2|||GO; is not permitted: remove the semicolon",
            ],
            Lines(report));
    }

    [Fact]
    public async Task A_connection_that_drops_keeps_the_local_results_with_the_syntax_not_checked()
    {
        Add("1.sql", "SELEC 1;");
        Add("2.sql", "SELECT $(Name);");
        Add("3.sql", "SELECT 3;");
        _executor.CheckSyntax = batch => Task.FromResult<IReadOnlyList<ServerError>?>(
            batch.Contains("SELEC ", StringComparison.Ordinal) ? [new(102, 15, 1, "Incorrect syntax.")]
            : batch.Contains("Name", StringComparison.Ordinal) ? null
            : []);

        var report = await ServerAsync();

        Assert.False(report.SyntaxChecked);
        Assert.Equal(["Warning|2.sql:1|||Script contains $(Name); v1 does not substitute variables"], Lines(report));
        Assert.DoesNotContain("SELECT 3;", _executor.Checked);
    }

    [Theory]
    [InlineData("SET NOEXEC ON")]
    [InlineData("SET PARSEONLY ON")]
    public async Task No_Batch_goes_to_the_server_when_a_guard_Batch_gives_an_error(string guard)
    {
        Add("1.sql", "DELETE FROM t;");
        ServerGives(guard, new ServerError(8000, 16, 1, "no"));

        var report = await ServerAsync();

        Assert.False(report.SyntaxChecked);
        Assert.Equal(guard, _executor.Checked.Last());
    }

    [Fact]
    public async Task The_server_phase_reports_each_Script_and_a_cancel_stops_it_and_closes_the_connection()
    {
        Add("1.sql", "SELECT 1;");
        Add("2.sql", "SELECT 2;");
        Add("3.sql", "SELECT 3;");
        using var cancel = new CancellationTokenSource();
        var seen = new List<(int, int)>();
        _executor.CheckSyntax = batch =>
        {
            if (batch == "SELECT 2;")
                cancel.Cancel();
            return Task.FromResult<IReadOnlyList<ServerError>?>([]);
        };

        await Assert.ThrowsAsync<OperationCanceledException>(() => ServerAsync((n, count) => seen.Add((n, count)), cancel.Token));

        Assert.Equal([(1, 3), (2, 3)], seen);
        Assert.DoesNotContain("SELECT 3;", _executor.Checked);
        for (var i = 0; i < 500 && _executor.Aborted == 0; i++)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.Equal(1, _executor.Aborted);
    }
}

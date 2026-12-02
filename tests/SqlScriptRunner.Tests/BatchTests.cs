using System.Globalization;
using System.Text;
using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;
using static SqlScriptRunner.Tests.TempWorkspace;

namespace SqlScriptRunner.Tests;

/// <summary>How a Script is read from disk and split into batches when it starts.</summary>
public sealed class BatchTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public async Task A_script_is_split_into_batches_on_GO_on_its_own_line()
    {
        workspace.Script("a.sql", "create table t (x int)\nGO\n  go  \ninsert t values (1)\r\nGo\r\n");

        await Start();

        Assert.Equal(["create table t (x int)\n", "insert t values (1)\r\n"], ExecutedSql());
    }

    [Fact]
    public async Task GO_with_a_count_runs_the_batch_that_many_times()
    {
        workspace.Script("a.sql", "insert t default values\nGO 3\nselect 1\n");

        await Start();

        Assert.Equal(["insert t default values\n", "insert t default values\n", "insert t default values\n", "select 1\n"],
            ExecutedSql());
    }

    [Fact]
    public async Task GO_inside_a_comment_or_a_string_is_not_a_separator()
    {
        const string script =
            "/* outer /* nested */\nGO\n*/\n" +
            "print 'it''s\nGO\n'\n" +
            "select [a]]\nGO\n] from t -- '\n" +
            "select \"b\nGO\n\" from t\n" +
            "-- /*\n";
        workspace.Script("a.sql", script + "GO\nselect 2");

        await Start();

        Assert.Equal([script, "select 2"], ExecutedSql());
    }

    [Fact]
    public async Task A_script_is_read_from_disk_at_the_moment_it_starts()
    {
        workspace.Script("a.sql", "select 1");
        workspace.Script("b.sql", "select 'old'");
        target.BatchError = sql =>
        {
            if (sql == "select 1") workspace.Script("b.sql", "select 'fixed'");
            return null;
        };

        await Start();

        Assert.Equal(["select 1", "select 'fixed'"], ExecutedSql());
    }

    [Fact]
    public async Task An_error_without_a_procedure_gives_the_line_in_the_file_and_later_batches_do_not_run()
    {
        workspace.Script("a.sql", "select 1\nGO\n\nselect 2\nGO\nprint 'x'\nselect * from missing\nGO\nselect 3\n");
        target.BatchError = sql => sql.Contains("missing") ? "Invalid object name 'missing'." : null;
        target.ErrorLine = _ => 2;

        var execution = await Start();

        Assert.Equal("Line 7 (batch 3): Invalid object name 'missing'.", execution.Scripts[0].Error);
        Assert.DoesNotContain("select 3\n", ExecutedSql());
    }

    [Theory]
    [InlineData("create procedure dbo.Load as\nselect * from missing", "Load")]
    [InlineData("-- create view dbo.Old\nCREATE OR ALTER PROC [dbo].[Load] as\nselect * from missing", "Load")]
    [InlineData("alter trigger Sales.Audit on Sales.Orders after insert as\nselect * from missing", "Audit")]
    public async Task An_error_in_the_object_that_the_batch_creates_gives_the_line_in_the_file(string batch, string procedure)
    {
        workspace.Script("a.sql", $"select 1\nGO\n{batch}\nGO\n");
        target.BatchError = sql => sql.Contains("missing") ? "Invalid object name 'missing'." : null;
        target.ErrorLine = sql => sql.Split('\n').Length - 1;
        target.Procedure = _ => procedure;

        var execution = await Start();

        Assert.Equal($"Line {batch.Split('\n').Length + 2} (batch 2): Invalid object name 'missing'.", execution.Scripts[0].Error);
    }

    [Fact]
    public async Task An_error_in_another_object_gives_the_batch_the_object_and_its_line()
    {
        workspace.Script("a.sql", "select 1\nGO\ncreate procedure dbo.Load as\nexec dbo.Check\nGO\n");
        target.BatchError = sql => sql.Contains("Check") ? "Check failed" : null;
        target.ErrorLine = _ => 12;
        target.Procedure = _ => "dbo.Check";

        var execution = await Start();

        Assert.Equal("Batch 2, in `dbo.Check`, line 12: Check failed", execution.Scripts[0].Error);
    }

    [Fact]
    public async Task An_error_past_the_end_of_the_batch_is_inside_dynamic_SQL()
    {
        workspace.Script("a.sql", "select 1\nGO\nselect 2\nGO\n\nexec (@sql)\n");
        target.BatchError = sql => sql.Contains("@sql") ? "Divide by zero error encountered." : null;
        target.ErrorLine = _ => 40;

        var execution = await Start();

        Assert.Equal("Batch 3, line 40 (inside dynamic SQL): Divide by zero error encountered.", execution.Scripts[0].Error);
    }

    private const string Text = "select N'Crème brûlée', N'Ελληνικά', N'日本語'";

    public static TheoryData<string, byte[]> Encodings => new()
    {
        { "UTF-8 with BOM", [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Text)] },
        { "UTF-8 without BOM", Encoding.UTF8.GetBytes(Text) },
        { "UTF-16 LE", [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(Text)] },
        { "UTF-16 BE", [.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes(Text)] },
        { "UTF-32 LE", [.. Encoding.UTF32.GetPreamble(), .. Encoding.UTF32.GetBytes(Text)] },
        { "UTF-32 BE", [.. new UTF32Encoding(true, true).GetPreamble(), .. new UTF32Encoding(true, true).GetBytes(Text)] },
    };

    [Theory]
    [MemberData(nameof(Encodings))]
    public async Task A_BOM_or_strict_UTF8_decides_the_encoding(string encoding, byte[] bytes)
    {
        File.WriteAllBytes(Path.Combine(workspace.ScriptFolder, "a.sql"), bytes);

        await Start();

        Assert.True(ExecutedSql() is [Text], $"{encoding}: {string.Join(" | ", ExecutedSql())}");
    }

    [Fact]
    public async Task Without_a_BOM_a_script_that_is_not_UTF8_is_read_with_the_system_ANSI_code_page_not_the_culture()
    {
        // "café" in Windows-1252: the code page on macOS and Linux, and the system ANSI code page of a Western Windows.
        // 0xE9 alone is not valid UTF-8. ja-JP's ANSI code page (932) would read it differently.
        File.WriteAllBytes(Path.Combine(workspace.ScriptFolder, "a.sql"), [.. "select 'caf"u8, 0xE9, (byte)'\'']);
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ja-JP");
        try
        {
            await Start();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        Assert.Equal(["select 'café'"], ExecutedSql());
    }

    [Theory]
    [InlineData(":setvar Env Prod")]
    [InlineData("  :r other.sql")]
    [InlineData(":connect sql02")]
    [InlineData("!! dir")]
    [InlineData("select * from $(Table)")]
    [InlineData("exec [$(Proc)]")]
    [InlineData("select 1 as [it's], $(Table)")]
    public async Task A_script_with_SQLCMD_syntax_fails_at_start_and_none_of_its_batches_run(string command)
    {
        workspace.Script("a.sql", $"select 1\nGO\n{command}\nselect 2\n");
        workspace.Script("b.sql", "/*\n:setvar InComment 1\n$(InComment)\n*/\nprint '\n!! in a string $(x)\n' -- $(y)\nexec [it's]");

        var execution = await Start();

        Assert.Equal((ScriptStatus.Failed, "SQLCMD syntax isn't supported"), (execution.Scripts[0].Status, execution.Scripts[0].Error));
        Assert.Equal(ScriptStatus.Succeeded, execution.Scripts[1].Status);
        Assert.DoesNotContain(ExecutedSql(), sql => sql.Contains("select"));
    }

    private string[] ExecutedSql() => target.Executed.Select(e => e.Sql).ToArray();

    private async Task<Execution> Start()
    {
        var runner = workspace.Runner(target);
        // One at a time, so file reads follow run order; every Script runs. No validation, so the Pass itself meets each file.
        runner.SaveGlobalDefaults(new Settings(Threads: 1, StopOnFailure: false, ValidateBeforeRunning: false));
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        var job = runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder);
        return (await runner.StartAsync(job.Id, Password("pw")))!;
    }
}

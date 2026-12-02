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

    private string[] ExecutedSql() => target.Executed.Select(e => e.Sql).ToArray();

    private async Task<Execution> Start()
    {
        var runner = workspace.Runner(target);
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        var job = runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder);
        return (await runner.StartAsync(job.Id, Password("pw")))!;
    }
}

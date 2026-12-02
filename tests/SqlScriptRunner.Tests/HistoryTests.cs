using System.Globalization;
using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;
using static SqlScriptRunner.Tests.TempWorkspace;

namespace SqlScriptRunner.Tests;

/// <summary>The history of a Job's Executions: list, delete and CSV export (US-8, US-9).</summary>
public sealed class HistoryTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public async Task A_jobs_executions_are_listed_newest_first_with_every_pass_and_attempt_but_no_messages()
    {
        workspace.Script("a.sql", "select 'a'");
        target.Messages = _ => ["(1 row affected)"];
        var (runner, job) = DevJob();
        target.BatchError = _ => "Deploy check failed";
        var first = await runner.StartAsync(job.Id, Password("pw"));
        target.BatchError = _ => null;
        await runner.ResumeAsync(first!.Id, Password("pw"));
        var second = await runner.StartAsync(job.Id, Password("pw"));

        var history = runner.Executions(job.Id);

        Assert.Equal([2, 1], history.Select(e => e.Number));
        Assert.Equal([ExecutionResult.Succeeded, ExecutionResult.Succeeded], history.Select(e => e.Result));
        Assert.Equal([PassKind.Start, PassKind.Resume], history[1].Passes.Select(p => p.Kind));
        Assert.Equal([1], history[1].Scripts[0].EarlierAttempts.Select(a => a.Pass));
        Assert.All(history, e => Assert.Equal("", e.Scripts[0].Messages));
        Assert.Equal("(1 row affected)\n", runner.GetExecution(second!.Id)!.Scripts[0].Messages);
        Assert.Empty(runner.Executions(runner.AddJob("Other", job.ConnectionId, "AppDb", workspace.ScriptFolder).Id));
    }

    [Fact]
    public async Task Deleting_an_execution_removes_it_and_the_one_before_becomes_the_most_recent()
    {
        workspace.Script("a.sql", "select 'a'");
        var (runner, job) = DevJob();
        target.BatchError = _ => "Deploy check failed";
        var first = await runner.StartAsync(job.Id, Password("pw"));
        var second = await runner.StartAsync(job.Id, Password("pw"));

        runner.DeleteExecution(second!.Id);

        Assert.Equal([first!.Id], runner.Executions(job.Id).Select(e => e.Id));
        Assert.Null(runner.GetExecution(second.Id));
        Assert.Equal(first.Id, runner.LastExecution(job.Id)!.Id);
        Assert.NotNull(await runner.ResumeAsync(first.Id, Password("pw")));
    }

    [Fact]
    public async Task An_execution_in_progress_cannot_be_deleted_and_delete_all_then_deletes_nothing()
    {
        workspace.Script("a.sql", "select 'a'");
        var (runner, job) = DevJob();
        var done = await runner.StartAsync(job.Id, Password("pw"));
        var release = new TaskCompletionSource();
        target.WhileRunning = _ => release.Task;
        var reports = new Progress();
        var running = runner.StartAsync(job.Id, Password("pw"), reports);
        var inProgress = await reports.First;

        Assert.Throws<InvalidOperationException>(() => runner.DeleteExecution(inProgress.Id));
        Assert.Throws<InvalidOperationException>(() => runner.DeleteExecutions(job.Id));
        Assert.Equal(2, runner.Executions(job.Id).Count);

        release.SetResult();
        await running;
        runner.DeleteExecutions(job.Id);

        Assert.Empty(runner.Executions(job.Id));
        Assert.Null(runner.GetExecution(done!.Id));
        Assert.Null(runner.LastExecution(job.Id));
        Assert.Single(runner.Jobs());
    }

    [Fact]
    public async Task Export_csv_writes_one_row_for_each_attempt_with_failed_scripts_first_then_by_path()
    {
        workspace.Script("b.sql", "select 'b'");
        workspace.Script("a.sql", "select 'a'");
        workspace.Script("c.sql", "select 'c'");
        var started = new DateTimeOffset(2026, 12, 2, 9, 30, 0, TimeSpan.Zero);
        var (runner, job) = DevJob(new ManualClock(started), stopOnFailure: false);
        target.ServerName = _ => "SQL01\\PROD";
        target.ServerLogin = _ => "deploy_svc";
        target.BatchError = sql => sql is "select 'a'" or "select 'c'" ? "Deploy check failed, see \"log\"" : null;
        var first = await runner.StartAsync(job.Id, Password("pw"));
        target.BatchError = sql => sql == "select 'c'" ? "Still broken" : null;
        await runner.ResumeAsync(first!.Id, Password("pw"));

        var rows = Rows(runner.ExportCsv(first.Id));

        Assert.Equal(["Job", "Server", "Server name (@@SERVERNAME)", "Database (DB_NAME())", "File pattern", "Pass", "OS user", "Server login", "Script", "Attempt",
            "Status", "Start time", "Duration (s)", "Error"], rows[0]);
        Assert.Equal([("c.sql", "1", "1", "Failed"), ("c.sql", "2", "2", "Failed"), ("a.sql", "1", "1", "Failed"), ("a.sql", "2", "2", "Succeeded"),
            ("b.sql", "1", "1", "Succeeded")], rows.Skip(1).Select(r => (r[8], r[5], r[9], r[10])));
        Assert.Equal(["Release 43", "sql01", "SQL01\\PROD", "AppDb", "*.sql", "1", Environment.UserName, "deploy_svc", "c.sql", "1", "Failed"],
            rows[1][..11]);
        Assert.Equal(started, DateTimeOffset.Parse(rows[1][11], CultureInfo.InvariantCulture));
        Assert.Equal("0.000", rows[1][12]);
        Assert.Equal("Line 1 (batch 1): Deploy check failed, see \"log\"", rows[1][13]);
        Assert.Equal("Line 1 (batch 1): Still broken", rows[2][13]);
        Assert.Equal("", rows[4][13]);
    }

    [Fact]
    public async Task Export_csv_protects_fields_that_a_spreadsheet_would_run_as_a_formula()
    {
        workspace.Script("-1.sql", "select 1");
        workspace.Script("=2.sql", "select 2");
        var (runner, job) = DevJob();
        runner.UpdateJob(job with { Name = "=HYPERLINK(\"http://x\")" });
        target.ServerLogin = _ => "@admin";
        target.ServerName = _ => "+srv";
        var execution = await runner.StartAsync(job.Id, Password("pw"));

        var csv = runner.ExportCsv(execution!.Id);
        var rows = Rows(csv);

        Assert.Equal(["'=HYPERLINK(\"http://x\")", "'+srv", "'@admin", "'-1.sql"], new[] { rows[1][0], rows[1][2], rows[1][7], rows[1][8] });
        Assert.Equal("'=2.sql", rows[2][8]);
        Assert.Contains("\"'=HYPERLINK(\"\"http://x\"\")\"", csv);
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+1", "'+1")]
    [InlineData("-1", "'-1")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("\tx", "'\tx")]
    [InlineData("\rx", "\"'\rx\"")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("line\nbreak", "\"line\nbreak\"")]
    [InlineData("plain", "plain")]
    public void A_csv_field_is_quoted_when_needed_and_a_formula_start_is_escaped(string value, string field) =>
        Assert.Equal(field, ScriptRunner.CsvField(value));

    /// <summary>Parses the CSV: fields split on commas outside quotes, rows on CRLF outside quotes.</summary>
    private static List<string[]> Rows(string csv)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var field = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < csv.Length; i++)
        {
            var c = csv[i];
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < csv.Length && csv[i + 1] == '"') { field.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (c == '\r' && i + 1 < csv.Length && csv[i + 1] == '\n')
            {
                row.Add(field.ToString());
                field.Clear();
                rows.Add([.. row]);
                row.Clear();
                i++;
            }
            else field.Append(c);
        }
        Assert.Equal(0, field.Length + row.Count); // the file ends with a line break
        return rows;
    }

    private (ScriptRunner Runner, Job Job) DevJob(TimeProvider? time = null, bool stopOnFailure = true)
    {
        var runner = workspace.Runner(target, time);
        runner.SaveGlobalDefaults(runner.GlobalDefaults() with { Threads = 1, StopOnFailure = stopOnFailure });
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        return (runner, runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder));
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Completes <see cref="First"/> with the first progress report.</summary>
    private sealed class Progress : IProgress<Execution>
    {
        private readonly TaskCompletionSource<Execution> first = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<Execution> First => first.Task;

        public void Report(Execution value) => first.TrySetResult(value);
    }
}

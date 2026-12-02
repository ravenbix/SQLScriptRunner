using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;
using static SqlScriptRunner.Tests.TempWorkspace;

namespace SqlScriptRunner.Tests;

public sealed class StartTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public async Task With_1_thread_Start_runs_every_sql_file_in_path_order_one_at_a_time_and_the_execution_succeeds()
    {
        workspace.Script("02_views.sql", "create view v as select 1 as x");
        workspace.Script("01_tables.SQL", "create table t (x int)");
        workspace.Script("notes.txt", "not a script");
        var (runner, job) = DevJob();

        var execution = await runner.StartAsync(job.Id, Password("s3cret"));

        Assert.NotNull(execution);
        Assert.Equal(ExecutionResult.Succeeded, execution.Result);
        Assert.Equal(["01_tables.SQL", "02_views.sql"], execution.Scripts.Select(s => s.Path));
        Assert.All(execution.Scripts, s => Assert.Equal(ScriptStatus.Succeeded, s.Status));
        Assert.Equal(["create table t (x int)", "create view v as select 1 as x"], target.Executed.Select(e => e.Sql));
        Assert.All(target.Executed, e => Assert.Equal(new Target("sql01", "AppDb", "deployer", "s3cret"), e.Target));
    }

    [Fact]
    public async Task Each_script_file_runs_as_one_batch()
    {
        workspace.Script("a.sql", "create table t (x int)\nGO\ninsert t values (1)");
        var (runner, job) = DevJob();

        await runner.StartAsync(job.Id, Password("pw"));

        Assert.Equal(["create table t (x int)\nGO\ninsert t values (1)"], target.Executed.Select(e => e.Sql));
    }

    [Fact]
    public async Task Each_script_status_is_reported_as_it_changes()
    {
        workspace.Script("a.sql", "select 1");
        workspace.Script("b.sql", "select 2");
        var (runner, job) = DevJob();
        var progress = new Reports();

        await runner.StartAsync(job.Id, Password("pw"), progress);

        string[] StatusesOf(int script) =>
            progress.Snapshots.Select(e => e.Scripts[script].Status.ToString()).Distinct().ToArray();
        Assert.Equal(["Queued", "Running", "Succeeded"], StatusesOf(0));
        Assert.Equal(["Queued", "Running", "Succeeded"], StatusesOf(1));
        var running = progress.Snapshots.First(e => e.Scripts[1].Status == ScriptStatus.Running);
        Assert.Equal(ScriptStatus.Succeeded, running.Scripts[0].Status);
    }

    [Fact]
    public async Task The_target_the_server_reports_is_known_before_any_script_runs()
    {
        workspace.Script("a.sql", "select 1");
        target.ServerName = _ => "SQL01\\PROD";
        var (runner, job) = DevJob();
        var progress = new Reports();

        await runner.StartAsync(job.Id, Password("pw"), progress);

        var first = progress.Snapshots[0];
        Assert.Equal(("Dev", "sql01", "AppDb", 1), (first.ConnectionName, first.Server, first.Database, first.Number));
        Assert.Equal(ScriptStatus.Queued, first.Scripts[0].Status);
        Assert.Null(first.Result);
        var pass = Assert.Single(first.Passes);
        Assert.Equal((1, PassKind.Start, Environment.UserName, "deployer", "SQL01\\PROD", "AppDb"),
            (pass.Number, pass.Kind, pass.OsUser, pass.ServerLogin, pass.ServerName, pass.DatabaseName));
    }

    [Fact]
    public async Task A_failed_script_records_its_error_the_rest_still_run_and_the_execution_fails()
    {
        workspace.Script("a.sql", "select * from missing");
        workspace.Script("b.sql", "select 2");
        target.BatchError = sql => sql.Contains("missing") ? "Invalid object name 'missing'." : null;
        var (runner, job) = DevJob();

        var execution = await runner.StartAsync(job.Id, Password("pw"));

        Assert.Equal(ExecutionResult.Failed, execution!.Result);
        Assert.Equal(("a.sql", ScriptStatus.Failed, "Line 1 (batch 1): Invalid object name 'missing'."),
            (execution.Scripts[0].Path, execution.Scripts[0].Status, execution.Scripts[0].Error));
        Assert.Equal(ScriptStatus.Succeeded, execution.Scripts[1].Status);
    }

    [Fact]
    public async Task Each_script_result_is_saved_the_moment_it_finishes()
    {
        workspace.Script("a.sql", "select * from missing");
        workspace.Script("b.sql", "select 2");
        var (runner, job) = DevJob();
        var progress = new Reports();
        Execution? savedWhileBRuns = null;
        target.BatchError = sql =>
        {
            if (sql == "select 2")
                savedWhileBRuns = workspace.Runner(target).GetExecution(progress.Snapshots[0].Id);
            return sql.Contains("missing") ? "Invalid object name 'missing'." : null;
        };

        var execution = await runner.StartAsync(job.Id, Password("pw"), progress);

        Assert.NotNull(savedWhileBRuns);
        Assert.Equal((ScriptStatus.Failed, "Line 1 (batch 1): Invalid object name 'missing'."),
            (savedWhileBRuns.Scripts[0].Status, savedWhileBRuns.Scripts[0].Error));
        Assert.Equal(ScriptStatus.Running, savedWhileBRuns.Scripts[1].Status);
        Assert.Null(savedWhileBRuns.Result);
        var saved = workspace.Runner(target).GetExecution(execution!.Id);
        Assert.Equivalent(execution, saved, strict: true);
    }

    [Fact]
    public async Task A_new_execution_of_the_same_job_gets_the_next_number()
    {
        workspace.Script("a.sql", "select 1");
        var (runner, job) = DevJob();

        await runner.StartAsync(job.Id, Password("pw"));
        var second = await runner.StartAsync(job.Id, Password("pw"));

        Assert.Equal(2, second!.Number);
        Assert.Equal(second.Id, runner.LastExecution(job.Id)?.Id);
    }

    [Fact]
    public async Task When_the_connection_fails_at_start_no_script_runs_and_the_reason_is_given()
    {
        workspace.Script("a.sql", "select 1");
        target.ConnectError = t => t.Password == "wrong" ? "Login failed for user 'deployer'." : null;
        var (runner, job) = DevJob();
        var progress = new Reports();

        var error = await Assert.ThrowsAsync<TargetConnectionException>(() => runner.StartAsync(job.Id, Password("wrong"), progress));

        Assert.Equal("Login failed for user 'deployer'.", error.Message);
        Assert.Empty(target.Executed);
        Assert.Empty(progress.Snapshots);
        Assert.Null(runner.LastExecution(job.Id));
    }

    [Fact]
    public async Task Cancelling_the_password_prompt_runs_nothing()
    {
        workspace.Script("a.sql", "select 1");
        var (runner, job) = DevJob();
        Connection? asked = null;

        var execution = await runner.StartAsync(job.Id, c => { asked = c; return Task.FromResult<string?>(null); });

        Assert.Null(execution);
        Assert.Equal("Dev", asked?.Name);
        Assert.Empty(target.Executed);
    }

    [Fact]
    public async Task When_no_script_matches_nothing_starts_and_no_password_is_asked()
    {
        workspace.Script("notes.txt", "not a script");
        var (runner, job) = DevJob();
        var asked = false;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.StartAsync(job.Id, _ => { asked = true; return Task.FromResult<string?>("pw"); }));

        Assert.Equal("No script matches the file pattern *.sql.", error.Message);
        Assert.False(asked);
    }

    [Fact]
    public async Task Start_runs_the_saved_script_list_its_pattern_subfolders_and_exclusions_in_run_order()
    {
        workspace.Script("2_views/v.sql", "select 2");
        workspace.Script("10_tables/t.sql", "select 10");
        workspace.Script("10_tables/old.sql", "select 'old'");
        workspace.Script("10_tables/notes.txt", "not a script");
        var (runner, job) = DevJob();
        runner.UpdateJob(job with { FilePattern = "*.sql;*.txt", Exclusions = [@"10_tables\old.sql", "10_tables/notes.txt"] });

        var execution = await runner.StartAsync(job.Id, Password("pw"));

        Assert.Equal(["10_tables/t.sql", "2_views/v.sql"], execution!.Scripts.Select(s => s.Path));
        Assert.Equal(["select 10", "select 2"], target.Executed.Select(e => e.Sql));
    }

    [Fact]
    public async Task When_every_matching_script_is_excluded_nothing_starts()
    {
        workspace.Script("a.sql", "select 1");
        var (runner, job) = DevJob();
        runner.UpdateJob(job with { FilePattern = "a.sql", Exclusions = ["a.sql"] });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.StartAsync(job.Id, Password("pw")));

        Assert.Equal("No script matches the file pattern a.sql.", error.Message);
    }

    [Fact]
    public async Task An_execution_fixes_its_script_list_when_it_starts()
    {
        workspace.Script("a.sql", "select 1");
        target.BatchError = _ =>
        {
            workspace.Script("b.sql", "select 2");
            return null;
        };
        var (runner, job) = DevJob();

        var execution = await runner.StartAsync(job.Id, Password("pw"));

        Assert.Equal(["a.sql"], execution!.Scripts.Select(s => s.Path));
        Assert.Equal(["a.sql"], runner.GetExecution(execution.Id)!.Scripts.Select(s => s.Path));
        Assert.Equal(["select 1"], target.Executed.Select(e => e.Sql));
    }

    [Fact]
    public async Task A_connection_that_trusts_the_server_certificate_starts_with_a_target_that_trusts_it()
    {
        workspace.Script("a.sql", "select 1");
        var runner = workspace.Runner(target);
        var connection = runner.AddConnection("Docker", "localhost,1433", "sa", "AppDb", trustServerCertificate: true);
        var job = runner.AddJob("Local", connection.Id, "AppDb", workspace.ScriptFolder);

        await runner.StartAsync(job.Id, Password("pw"));

        Assert.True(Assert.Single(target.Executed).Target.TrustServerCertificate);
    }

    /// <summary>A Job that runs one Script at a time, so these tests can expect Scripts in sequence.</summary>
    private (ScriptRunner Runner, Job Job) DevJob()
    {
        var runner = workspace.Runner(target);
        runner.SaveGlobalDefaults(runner.GlobalDefaults() with { Threads = 1 });
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        return (runner, runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder));
    }

    /// <summary>Collects progress reports synchronously, in order.</summary>
    private sealed class Reports : IProgress<Execution>
    {
        public List<Execution> Snapshots { get; } = [];

        public void Report(Execution value) => Snapshots.Add(value);
    }
}

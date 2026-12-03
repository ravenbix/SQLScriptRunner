using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests;

/// <summary>Validate and Validate before running (US-10, ADR-0003). A Validation changes nothing and is not an Execution.</summary>
public sealed class ValidateTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public async Task Validate_parses_every_batch_of_every_script_in_run_order_and_executes_nothing()
    {
        workspace.Script("b.sql", "select 'b1'\nGO\n\nselec 'b2'\n");
        workspace.Script("a.sql", "select 'a'");
        target.ParseError = sql => sql.Contains("selec ") ? "Incorrect syntax near 'b2'." : null;
        target.ErrorLine = _ => 2;
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 2, 21, 6, 49, TimeSpan.Zero));
        var (runner, job) = DevJob(clock);

        var validation = await runner.ValidateAsync(job.Id, new FakePassPrompts());

        Assert.NotNull(validation);
        Assert.Equal(clock.GetUtcNow(), validation.ValidatedAt);
        Assert.Equal([("a.sql", null), ("b.sql", "Line 4 (batch 2): Incorrect syntax near 'b2'.")],
            validation.Scripts.Select(s => (s.Path, s.Error)));
        Assert.Equal((1, 1), (validation.Valid, validation.Invalid));
        Assert.Equal(["select 'a'", "select 'b1'\n", "\nselec 'b2'\n"], target.Parsed.Select(p => p.Sql));
        Assert.Empty(target.Executed);
        Assert.Null(runner.LastExecution(job.Id));
    }

    [Fact]
    public async Task A_batch_that_uses_PARSEONLY_outside_comments_and_strings_is_invalid_and_never_sent()
    {
        workspace.Script("a.sql", "select 1\nGO\nprint 'x'\nSET PARSEONLY OFF\ncreate table t (x int)\nGO\nselect 3\n");
        workspace.Script("b.sql", "-- set parseonly off\nselect 'set parseonly off' as [parseonly] /* parseonly */");
        var (runner, job) = DevJob();

        var validation = await runner.ValidateAsync(job.Id, new FakePassPrompts());

        Assert.Equal([("a.sql", "Line 4 (batch 2): PARSEONLY is not allowed in a Script. Validate never sends this batch."), ("b.sql", null)],
            validation!.Scripts.Select(s => (s.Path, s.Error)));
        Assert.DoesNotContain(target.Parsed, p => p.Sql.Contains("PARSEONLY OFF"));
        Assert.Empty(target.Executed);
    }

    [Fact]
    public async Task A_script_with_SQLCMD_syntax_is_invalid_and_nothing_of_it_is_sent()
    {
        workspace.Script("a.sql", ":setvar Env Prod\nselect 1");
        workspace.Script("b.sql", "select '$(Env)' -- $(Env)\nselect $(Env)");
        var (runner, job) = DevJob();

        var validation = await runner.ValidateAsync(job.Id, new FakePassPrompts());

        Assert.All(validation!.Scripts, s => Assert.Equal("SQLCMD syntax isn't supported", s.Error));
        Assert.Empty(target.Parsed);
    }

    [Fact]
    public async Task Validate_asks_for_the_password_when_it_is_not_remembered_and_cancelling_checks_nothing()
    {
        workspace.Script("a.sql", "select 1");
        var (runner, job) = DevJob();
        var asked = new List<string>();

        var validation = await runner.ValidateAsync(job.Id, new FakePassPrompts
        {
            OnAskPassword = connection =>
            {
                asked.Add(connection.Name);
                return Task.FromResult<string?>(null);
            },
        });

        Assert.Null(validation);
        Assert.Equal(["Dev"], asked);
        Assert.Empty(target.Parsed);
    }

    [Fact]
    public async Task A_stopped_validate_checks_no_more_scripts_and_returns_no_validation()
    {
        workspace.Script("a.sql", "select 'a'");
        workspace.Script("b.sql", "select 'b'");
        var (runner, job) = DevJob();
        using var stop = new CancellationTokenSource();
        target.ParseError = _ =>
        {
            stop.Cancel();
            return null;
        };

        var validation = await runner.ValidateAsync(job.Id, new FakePassPrompts(), stop.Token);

        Assert.Null(validation);
        Assert.Single(target.Parsed);
    }

    [Fact]
    public async Task Validate_checks_the_connection_and_sign_in_with_the_saved_values()
    {
        workspace.Script("a.sql", "select 1");
        var connected = new List<Target>();
        target.ConnectError = t =>
        {
            connected.Add(t);
            return t.Password == "s3cret" ? null : "Login failed for user 'deployer'.";
        };
        var (runner, job) = DevJob();
        runner.UpdateJob(job with { Database = "Sales" });

        var error = await Assert.ThrowsAsync<TargetConnectionException>(() => runner.ValidateAsync(job.Id, new FakePassPrompts("wrong")));
        var validation = await runner.ValidateAsync(job.Id, new FakePassPrompts("s3cret"));

        Assert.Equal("Login failed for user 'deployer'.", error.Message);
        Assert.Equal(new Target("sql01", "Sales", "deployer", "s3cret"), connected[^1]);
        Assert.True(Assert.Single(validation!.Scripts).IsValid);
        Assert.Null(runner.LastError(job.Id));
    }

    [Fact]
    public async Task Off_Windows_validate_is_refused_for_windows_sign_in()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows sign-in works on Windows.");
        workspace.Script("a.sql", "select 1");
        var runner = workspace.Runner(target);
        var connection = runner.AddConnection("Dev", "sql01", "", "AppDb", signIn: SignIn.Windows);
        var job = runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder);

        var error = await Assert.ThrowsAsync<TargetConnectionException>(() => runner.ValidateAsync(job.Id, new FakePassPrompts()));

        Assert.Equal(Connection.WindowsOnly, error.Message);
        Assert.Empty(target.Parsed);
    }

    [Fact]
    public async Task With_validate_before_running_on_an_invalid_script_stops_start_and_records_no_execution()
    {
        workspace.Script("a.sql", "select 1");
        workspace.Script("b.sql", "selec 2");
        target.ParseError = sql => sql.Contains("selec ") ? "Incorrect syntax near '2'." : null;
        var (runner, job) = DevJob();
        Assert.True(runner.GlobalDefaults().ValidateBeforeRunning);

        var error = await Assert.ThrowsAsync<ValidationFailedException>(() => runner.Start(job.Id, new FakePassPrompts()).Completion);

        Assert.Equal([true, false], error.Validation.Scripts.Select(s => s.IsValid));
        Assert.Empty(target.Executed);
        Assert.Null(runner.LastExecution(job.Id));
        Assert.Equal("Nothing ran. 1 Script is invalid. First: b.sql", runner.LastError(job.Id));
    }

    [Fact]
    public async Task With_validate_before_running_on_valid_scripts_start_and_records_the_setting()
    {
        workspace.Script("a.sql", "select 1");
        var asked = 0;
        var (runner, job) = DevJob();

        var execution = await runner.Start(job.Id, new FakePassPrompts { OnAskPassword = _ => Task.FromResult<string?>($"pw{++asked}") }).Completion;

        Assert.Equal(1, asked);
        Assert.Equal(["select 1"], target.Parsed.Select(p => p.Sql));
        Assert.Equal(["select 1"], target.Executed.Select(e => e.Sql));
        Assert.True(execution!.Settings.ValidateBeforeRunning);
        Assert.True(runner.GetExecution(execution.Id)!.Settings.ValidateBeforeRunning);
    }

    [Fact]
    public async Task With_validate_before_running_off_start_does_not_validate()
    {
        workspace.Script("a.sql", "selec 1");
        target.ParseError = _ => "Incorrect syntax";
        var (runner, job) = DevJob();
        runner.SaveGlobalDefaults(runner.GlobalDefaults() with { ValidateBeforeRunning = false });

        var execution = await runner.Start(job.Id, new FakePassPrompts()).Completion;

        Assert.Empty(target.Parsed);
        Assert.Equal(["selec 1"], target.Executed.Select(e => e.Sql));
        Assert.False(execution!.Settings.ValidateBeforeRunning);
    }

    [Fact]
    public async Task Resume_validates_only_the_scripts_that_the_pass_will_run_and_an_invalid_one_records_no_pass()
    {
        foreach (var name in new[] { "a", "b", "c" })
            workspace.Script($"{name}.sql", $"select '{name}'");
        target.BatchError = sql => sql == "select 'b'" ? "Deploy check failed" : null;
        var (runner, job) = DevJob();
        runner.SaveGlobalDefaults(runner.GlobalDefaults() with { Threads = 1, StopOnFailure = false });
        var first = await runner.Start(job.Id, new FakePassPrompts()).Completion;
        target.Parsed.Clear();
        File.Delete(Path.Combine(workspace.ScriptFolder, "b.sql"));

        var error = await Assert.ThrowsAsync<ValidationFailedException>(() => runner.Resume(first!.Id, new FakePassPrompts()).Completion);

        var invalid = Assert.Single(error.Validation.Scripts);
        Assert.Equal(("b.sql", $"File not found: {Path.Combine(workspace.ScriptFolder, "b.sql")}"), (invalid.Path, invalid.Error));
        Assert.Empty(target.Parsed);
        Assert.Single(runner.GetExecution(first!.Id)!.Passes);
    }

    private (ScriptRunner Runner, Job Job) DevJob(TimeProvider? time = null)
    {
        var runner = workspace.Runner(target, time);
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        return (runner, runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

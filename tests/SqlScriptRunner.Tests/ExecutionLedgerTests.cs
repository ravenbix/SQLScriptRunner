using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests;

/// <summary>
/// The Execution ledger: every change to Script state, the end of each Pass, its results and the Job's error, on a temp SQLite file.
/// </summary>
public sealed class ExecutionLedgerTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private static readonly DateTimeOffset Start = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
    private readonly ManualClock clock = new(Start);
    private readonly Store store;
    private readonly Job job;
    private readonly Connection connection;

    public ExecutionLedgerTests()
    {
        store = new Store(workspace.DatabasePath);
        connection = store.AddConnection("Dev", "sql01", "deployer", "OtherDb", true, SignIn.SqlLogin);
        job = store.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder);
    }

    public void Dispose() => workspace.Dispose();

    private ExecutionLedger Ledger() => new(store, clock);

    private Pass Pass(PassKind kind = PassKind.Start) => new(1, kind, clock.GetUtcNow(), "hank", "deployer", "SQL01", "AppDb");

    private ExecutionLedger.PassRecord Begin(Settings? settings = null, IProgress<Execution>? progress = null, params string[] paths) =>
        Ledger().Begin(job, connection, paths, settings ?? new Settings(), Pass(), progress);

    private Execution Saved(long id) => new Store(workspace.DatabasePath).GetExecution(id)!;

    // Records compare lists by reference: compare their items.
    private static object Head(Execution e) =>
        (e.Id, e.JobId, e.Number, e.Connection, e.Database, e.Folder, e.Settings, e.Result, e.FilePattern, e.IncludeSubfolders,
            string.Join(", ", e.Passes));

    private static IEnumerable<string> Rows(Execution e) =>
        e.Scripts.Select(s => $"{Row(s)} after [{string.Join(", ", s.EarlierAttempts.Select(Row))}]");

    private static string Row(Script s) => $"{s.Path} {s.Status} {s.Reason} {s.Error} {s.StartedAt} {s.Duration} {s.Pass} {s.Messages}";

    [Fact]
    public void Begin_records_the_execution_with_its_start_state_and_every_script_queued()
    {
        var record = Begin(new Settings(2, false, false), null, "a.sql", "b.sql");

        var saved = Saved(record.Execution.Id);
        Assert.Equal(Head(record.Execution), Head(saved));
        Assert.Equal(Rows(record.Execution), Rows(saved));
        Assert.Equal([(ScriptStatus.Queued, 1), (ScriptStatus.Queued, 1)], saved.Scripts.Select(s => (s.Status, s.Pass)));
        Assert.Equal((connection.Id, "Dev", "sql01", "deployer", true, SignIn.SqlLogin),
            (saved.Connection.Id, saved.Connection.Name, saved.Connection.Server, saved.Connection.Login, saved.Connection.TrustServerCertificate,
                saved.Connection.SignIn));
        Assert.Equal((1, "AppDb", workspace.ScriptFolder, "*.sql", new Settings(2, false, false)),
            (saved.Number, saved.Database, saved.Folder, saved.FilePattern, saved.Settings));
        Assert.Null(saved.Result);
        Assert.Null(Assert.Single(saved.Passes).Result);
    }

    [Fact]
    public void A_pass_whose_scripts_all_succeed_ends_succeeded_with_start_times_durations_and_messages()
    {
        var record = Begin(null, null, "a.sql", "b.sql");

        Assert.True(record.Start(0));
        clock.Advance(TimeSpan.FromSeconds(3));
        record.Finish(0, "1 row affected\n", null);
        Assert.True(record.Start(1));
        record.Finish(1, "", null);
        var ended = record.End();

        var saved = Saved(record.Execution.Id);
        Assert.Equal(Rows(ended), Rows(saved));
        Assert.Equal((ExecutionResult.Succeeded, ExecutionResult.Succeeded), (saved.Result, saved.Passes.Single().Result));
        Assert.Equal((ended.Result, ended.LatestPass), (saved.Result, saved.LatestPass));
        Assert.Equal((ScriptStatus.Succeeded, Start, TimeSpan.FromSeconds(3), "1 row affected\n", null),
            (saved.Scripts[0].Status, saved.Scripts[0].StartedAt, saved.Scripts[0].Duration, saved.Scripts[0].Messages, saved.Scripts[0].Reason));
        Assert.Null(store.LastError(job.Id));
    }

    [Fact]
    public void A_failed_script_fails_the_pass_and_the_job_keeps_the_error()
    {
        var record = Begin(new Settings(StopOnFailure: false), null, "a.sql", "b.sql", "c.sql");

        record.Start(0);
        record.Finish(0, "", (FailReason.Error, "Line 1 (batch 1): Deploy check failed"));
        record.Start(1);
        record.Finish(1, "", (FailReason.Error, "Invalid object name 'missing'."));
        record.Start(2);
        record.Finish(2, "", null);
        var ended = record.End();

        Assert.Equal([(ScriptStatus.Failed, FailReason.Error, "Line 1 (batch 1): Deploy check failed"),
            (ScriptStatus.Failed, FailReason.Error, "Invalid object name 'missing'."), (ScriptStatus.Succeeded, null, null)],
            Saved(ended.Id).Scripts.Select(s => (s.Status, s.Reason, s.Error)));
        Assert.Equal((ExecutionResult.Failed, ExecutionResult.Failed), (ended.Result, ended.LatestPass.Result));
        Assert.Equal("Pass 1 of Execution 1 failed: 2 Scripts failed. First: a.sql", store.LastError(job.Id));
    }

    [Fact]
    public void With_stop_on_first_failure_a_failed_script_cancels_the_queued_ones_and_they_do_not_start()
    {
        var record = Begin(new Settings(StopOnFailure: true), null, "a.sql", "b.sql", "c.sql");

        record.Start(0);
        record.Start(1);
        record.Finish(0, "", (FailReason.Error, "Deploy check failed"));
        var savedAtOnce = Saved(record.Execution.Id);
        Assert.Equal([ScriptStatus.Failed, ScriptStatus.Running, ScriptStatus.Cancelled], savedAtOnce.Scripts.Select(s => s.Status));
        Assert.Null(savedAtOnce.Result);
        Assert.False(record.Start(2));
        record.Finish(1, "", null);
        var ended = record.End();

        Assert.Equal([ScriptStatus.Failed, ScriptStatus.Succeeded, ScriptStatus.Cancelled], Saved(ended.Id).Scripts.Select(s => s.Status));
        Assert.Equal("Pass 1 of Execution 1 failed: 1 Script failed. First: a.sql", store.LastError(job.Id));
    }

    [Fact]
    public void A_cancelled_pass_ends_cancelled_and_keeps_no_error()
    {
        var record = Begin(null, null, "a.sql", "b.sql");

        record.Start(0);
        record.CancelQueued();
        Assert.False(record.Start(1));
        record.Finish(0, "", null);
        var ended = record.End();

        Assert.Equal([ScriptStatus.Succeeded, ScriptStatus.Cancelled], Saved(ended.Id).Scripts.Select(s => s.Status));
        Assert.Equal((ExecutionResult.Cancelled, ExecutionResult.Cancelled), (ended.Result, ended.LatestPass.Result));
        Assert.Null(store.LastError(job.Id));
    }

    [Fact]
    public void A_force_stopped_script_is_failed_with_its_reason_and_text_but_the_pass_is_cancelled_and_keeps_no_error()
    {
        var record = Begin(null, null, "a.sql", "b.sql");

        record.Start(0);
        record.CancelQueued();
        record.Finish(0, "", (FailReason.ForceStopped, null));
        var ended = record.End();

        Assert.Equal([(ScriptStatus.Failed, FailReason.ForceStopped, "Force stopped by user"), (ScriptStatus.Cancelled, null, null)],
            Saved(ended.Id).Scripts.Select(s => (s.Status, s.Reason, s.Error)));
        Assert.Equal((ExecutionResult.Cancelled, ExecutionResult.Cancelled), (ended.Result, ended.LatestPass.Result));
        Assert.Null(store.LastError(job.Id));
    }

    [Fact]
    public void A_force_stop_and_a_failure_for_another_reason_fail_the_pass()
    {
        var record = Begin(new Settings(StopOnFailure: false), null, "a.sql", "b.sql");

        record.Start(0);
        record.Start(1);
        record.Finish(0, "", (FailReason.Error, "Deploy check failed"));
        record.Finish(1, "", (FailReason.ForceStopped, null));
        var ended = record.End();

        Assert.Equal(ExecutionResult.Failed, ended.Result);
        Assert.Equal("Pass 1 of Execution 1 failed: 1 Script failed. First: a.sql", store.LastError(job.Id));
    }

    [Fact]
    public void Each_change_is_reported_in_order_and_an_unexpected_error_ends_the_pass_without_a_report()
    {
        var reports = new List<Execution>();
        var record = Begin(null, new Collect(reports), "a.sql", "b.sql");

        record.Start(0);
        var ended = record.End(new TimeoutException("The screen did not answer."));

        Assert.Equal([[ScriptStatus.Running, ScriptStatus.Queued]], reports.Select(r => r.Scripts.Select(s => s.Status)));
        Assert.Equal((Start, (TimeSpan?)null), (reports[0].Scripts[0].StartedAt, reports[0].Scripts[0].Duration));
        Assert.Equal([(ScriptStatus.Failed, FailReason.Error, "The screen did not answer."), (ScriptStatus.Cancelled, null, null)],
            Saved(ended.Id).Scripts.Select(s => (s.Status, s.Reason, s.Error)));
        Assert.Equal((ExecutionResult.Failed, ExecutionResult.Failed), (Saved(ended.Id).Result, Saved(ended.Id).LatestPass.Result));
        Assert.Null(store.LastError(job.Id)); // the caller keeps the unexpected error: see Keep_error
    }

    [Fact]
    public void The_next_pass_adds_an_attempt_for_each_chosen_script_and_the_execution_result_counts_every_script()
    {
        var first = Begin(new Settings(StopOnFailure: false), null, "a.sql", "b.sql", "c.sql");
        first.Start(0);
        first.Finish(0, "", (FailReason.Error, "Deploy check failed"));
        first.Start(1);
        first.Finish(1, "", (FailReason.Error, "Deploy check failed"));
        first.Start(2);
        first.Finish(2, "", null);
        var execution = first.End();

        var rerun = Ledger().Begin(execution, [1], Pass(PassKind.RerunSelected), null);

        var saved = Saved(execution.Id);
        Assert.Equal(Head(rerun.Execution), Head(saved));
        Assert.Equal(Rows(rerun.Execution), Rows(saved));
        Assert.Equal([(1, ScriptStatus.Failed), (2, ScriptStatus.Queued), (1, ScriptStatus.Succeeded)], saved.Scripts.Select(s => (s.Pass, s.Status)));
        Assert.Equal([(1, ScriptStatus.Failed, "Deploy check failed")], saved.Scripts[1].EarlierAttempts.Select(a => (a.Pass, a.Status, a.Error)));
        Assert.Equal([(1, ExecutionResult.Failed), (2, (ExecutionResult?)null)], saved.Passes.Select(p => (p.Number, p.Result)));
        Assert.Null(saved.Result);

        rerun.Start(1);
        rerun.Finish(1, "", null);
        var ended = rerun.End();

        Assert.Equal((ExecutionResult.Succeeded, ExecutionResult.Failed), (ended.LatestPass.Result, ended.Result)); // a.sql still failed
        Assert.Equal((ended.Result, ended.LatestPass), (Saved(ended.Id).Result, Saved(ended.Id).LatestPass));
    }

    [Fact]
    public void A_later_execution_that_succeeds_clears_the_jobs_error()
    {
        var failed = Begin(null, null, "a.sql");
        failed.Start(0);
        failed.Finish(0, "", (FailReason.Error, "Deploy check failed"));
        failed.End();

        var next = Begin(null, null, "a.sql");
        next.Start(0);
        next.Finish(0, "", null);
        var ended = next.End();

        Assert.Equal((2, ExecutionResult.Succeeded), (ended.Number, ended.Result));
        Assert.Null(store.LastError(job.Id));
    }

    [Fact]
    public void A_resume_that_leaves_the_execution_succeeded_clears_the_jobs_error()
    {
        var first = Begin(null, null, "a.sql");
        first.Start(0);
        first.Finish(0, "", (FailReason.Error, "Deploy check failed"));
        var execution = first.End();

        var resume = Ledger().Begin(execution, [0], Pass(PassKind.Resume), null);
        resume.Start(0);
        resume.Finish(0, "", null);
        var ended = resume.End();

        Assert.Equal((1, ExecutionResult.Succeeded), (ended.Number, ended.Result));
        Assert.Null(store.LastError(job.Id));
    }

    [Fact]
    public void A_cancelled_pass_after_a_failed_one_keeps_the_jobs_error()
    {
        var first = Begin(null, null, "a.sql", "b.sql");
        first.Start(0);
        first.Finish(0, "", (FailReason.Error, "Deploy check failed"));
        first.Start(1);
        first.Finish(1, "", null);
        var execution = first.End();

        var resume = Ledger().Begin(execution, [0], Pass(PassKind.Resume), null);
        resume.CancelQueued();
        var ended = resume.End();

        Assert.Equal(ExecutionResult.Cancelled, ended.LatestPass.Result);
        Assert.Equal("Pass 1 of Execution 1 failed: 1 Script failed. First: a.sql", store.LastError(job.Id));
    }

    [Fact]
    public void A_pass_cancelled_after_its_last_script_started_keeps_the_jobs_error_even_when_it_succeeds()
    {
        var first = Begin(null, null, "a.sql");
        first.Start(0);
        first.Finish(0, "", (FailReason.Error, "Deploy check failed"));
        var execution = first.End();

        var resume = Ledger().Begin(execution, [0], Pass(PassKind.Resume), null);
        resume.Start(0);
        resume.CancelQueued(); // nothing is left Queued: the Script finishes
        resume.Finish(0, "", null);
        var ended = resume.End();

        Assert.Equal(ExecutionResult.Succeeded, ended.Result);
        Assert.Equal("Pass 1 of Execution 1 failed: 1 Script failed. First: a.sql", store.LastError(job.Id));
    }

    [Fact]
    public void End_interrupted_fails_running_scripts_cancels_queued_ones_ends_the_pass_and_warns()
    {
        var record = Begin(null, null, "a.sql", "b.sql", "c.sql");
        record.Start(0); // then the app closes unexpectedly

        var warning = new ExecutionLedger(new Store(workspace.DatabasePath), clock).EndInterrupted();

        var saved = Saved(record.Execution.Id);
        Assert.Equal([(ScriptStatus.Failed, FailReason.Interrupted, "Interrupted"), (ScriptStatus.Cancelled, null, null), (ScriptStatus.Cancelled, null, null)],
            saved.Scripts.Select(s => (s.Status, s.Reason, s.Error)));
        Assert.Equal((ExecutionResult.Failed, ExecutionResult.Failed), (saved.Result, saved.LatestPass.Result));
        Assert.Equal("1 Script was interrupted and may be partly applied. SQL Script Runner closed unexpectedly last time. In Release 43 on " +
            "SQL01, 1 Script was marked Failed (Interrupted) and 2 Scripts were marked Cancelled.", warning);
        Assert.Equal("Pass 1 of Execution 1 failed: 1 Script failed. First: a.sql", store.LastError(job.Id));
        Assert.Null(Ledger().EndInterrupted()); // nothing left in progress
    }

    [Fact]
    public void End_interrupted_that_only_cancels_queued_scripts_keeps_an_error_on_the_job()
    {
        Begin(null, null, "a.sql", "b.sql");

        var warning = Ledger().EndInterrupted();

        Assert.Equal("2 Scripts were marked Cancelled. SQL Script Runner closed unexpectedly last time. In Release 43 on SQL01, 0 Scripts " +
            "were marked Failed (Interrupted) and 2 Scripts were marked Cancelled.", warning);
        Assert.Equal("Pass 1 of Execution 1 was interrupted: 2 Scripts were marked Cancelled.", store.LastError(job.Id));
    }

    [Fact]
    public void End_interrupted_does_nothing_when_no_pass_is_in_progress()
    {
        var record = Begin(null, null, "a.sql");
        record.Start(0);
        record.Finish(0, "", null);
        record.End();

        Assert.Null(Ledger().EndInterrupted());
        Assert.Equal(ScriptStatus.Succeeded, Saved(record.Execution.Id).Scripts[0].Status);
    }

    [Theory]
    [InlineData("connection", "Nothing ran: the connection failed. Login failed.")]
    [InlineData("invalid", "Nothing ran. Login failed.")]
    [InlineData("io", "Nothing ran. Login failed.")]
    [InlineData("other", "The Pass stopped on an unexpected error. Login failed.")]
    public void Keep_error_keeps_the_text_for_the_kind_of_error_until_it_is_dismissed(string kind, string error)
    {
        var ledger = Ledger();

        ledger.KeepError(job.Id, kind switch
        {
            "connection" => new TargetConnectionException("Login failed."),
            "invalid" => new InvalidOperationException("Login failed."),
            "io" => new DirectoryNotFoundException("Login failed."),
            _ => new TimeoutException("Login failed."),
        }, recorded: false);

        Assert.Equal(error, store.LastError(job.Id));
        ledger.DismissError(job.Id);
        Assert.Null(store.LastError(job.Id));
    }

    private sealed class Collect(List<Execution> reports) : IProgress<Execution>
    {
        public void Report(Execution value) => reports.Add(value);
    }
}

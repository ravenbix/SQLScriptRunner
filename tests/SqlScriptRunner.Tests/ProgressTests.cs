using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;
using static SqlScriptRunner.Tests.TempWorkspace;

namespace SqlScriptRunner.Tests;

/// <summary>Parallel threads and live progress (US-3, US-4).</summary>
public sealed class ProgressTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public void The_global_default_thread_count_is_initially_4_and_can_be_changed()
    {
        var runner = workspace.Runner(target);
        Assert.Equal(4, runner.GlobalDefaults().Threads);

        runner.SaveGlobalDefaults(runner.GlobalDefaults() with { Threads = 32 });

        Assert.Equal(32, workspace.Runner(target).GlobalDefaults().Threads);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(33)]
    public void A_thread_count_outside_1_to_32_is_refused(int threads)
    {
        var runner = workspace.Runner(target);

        Assert.Throws<ArgumentOutOfRangeException>(() => runner.SaveGlobalDefaults(runner.GlobalDefaults() with { Threads = threads }));
        Assert.Equal(4, runner.GlobalDefaults().Threads);
    }

    [Fact]
    public async Task Scripts_run_as_many_at_a_time_as_the_thread_count_and_start_in_run_order()
    {
        foreach (var name in new[] { "a", "b", "c", "d", "e", "f" })
            workspace.Script($"{name}.sql", $"select '{name}'");
        var active = 0;
        var threeRunning = new TaskCompletionSource();
        target.WhileRunning = async _ =>
        {
            if (Interlocked.Increment(ref active) == 3) threeRunning.TrySetResult();
            await threeRunning.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Interlocked.Decrement(ref active);
        };
        var (runner, job) = DevJob(threads: 3);
        var progress = new Reports();

        var execution = await runner.StartAsync(job.Id, Password("pw"), progress);

        Assert.Equal(ExecutionResult.Succeeded, execution!.Result);
        Assert.Equal(3, progress.Snapshots.Max(e => e.Scripts.Count(s => s.Status == ScriptStatus.Running)));
        // Started Scripts always form a prefix of the run order.
        Assert.All(progress.Snapshots, e =>
            Assert.Equal(e.Scripts.Count(s => s.Status != ScriptStatus.Queued),
                e.Scripts.TakeWhile(s => s.Status != ScriptStatus.Queued).Count()));
    }

    [Fact]
    public async Task Each_running_script_uses_its_own_database_session()
    {
        foreach (var name in new[] { "a", "b", "c", "d" })
            workspace.Script($"{name}.sql", $"select '{name}'");
        var fourRunning = new TaskCompletionSource();
        var active = 0;
        target.WhileRunning = async _ =>
        {
            if (Interlocked.Increment(ref active) == 4) fourRunning.TrySetResult();
            await fourRunning.Task.WaitAsync(TimeSpan.FromSeconds(10));
        };
        var (runner, job) = DevJob(threads: 4);

        await runner.StartAsync(job.Id, Password("pw"));

        Assert.Equal(4, target.Executed.Select(e => e.Session).Distinct().Count());
        // The session that read the Target for the Pass runs no Script.
        Assert.DoesNotContain(1, target.Executed.Select(e => e.Session));
    }

    [Fact]
    public async Task An_execution_records_the_thread_count_it_started_with()
    {
        workspace.Script("a.sql", "select 1");
        var (runner, job) = DevJob(threads: 7);

        var execution = await runner.StartAsync(job.Id, Password("pw"));
        runner.SaveGlobalDefaults(runner.GlobalDefaults() with { Threads = 2 });

        Assert.Equal(7, execution!.Settings.Threads);
        Assert.Equal(7, workspace.Runner(target).GetExecution(execution.Id)!.Settings.Threads);
    }

    [Fact]
    public async Task A_running_script_has_a_start_time_and_a_finished_script_its_duration()
    {
        workspace.Script("a.sql", "select 1");
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        target.WhileRunning = _ =>
        {
            clock.Now += TimeSpan.FromSeconds(90);
            return Task.CompletedTask;
        };
        var (runner, job) = DevJob(time: clock);
        var progress = new Reports();

        var execution = await runner.StartAsync(job.Id, Password("pw"), progress);

        var running = progress.Snapshots.Single(e => e.Scripts[0].Status == ScriptStatus.Running).Scripts[0];
        Assert.Equal((new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), (TimeSpan?)null), (running.StartedAt, running.Duration));
        Assert.Equal(TimeSpan.FromSeconds(90), execution!.Scripts[0].Duration);
        Assert.Equal(TimeSpan.FromSeconds(90), workspace.Runner(target).GetExecution(execution.Id)!.Scripts[0].Duration);
    }

    [Fact]
    public async Task Each_script_keeps_its_messages_with_the_execution()
    {
        workspace.Script("a.sql", "print 'Step 1'");
        workspace.Script("b.sql", "select 2");
        target.Messages = sql => sql.StartsWith("print") ? ["Step 1", "(3 rows affected)"] : [];
        var (runner, job) = DevJob();

        var execution = await runner.StartAsync(job.Id, Password("pw"));

        Assert.Equal(["Step 1\n(3 rows affected)\n", ""], execution!.Scripts.Select(s => s.Messages));
        Assert.Equal(["Step 1\n(3 rows affected)\n", ""], workspace.Runner(target).GetExecution(execution.Id)!.Scripts.Select(s => s.Messages));
    }

    [Fact]
    public async Task A_running_scripts_messages_can_be_read_while_it_runs()
    {
        workspace.Script("a.sql", "print 'Step 1'");
        target.Messages = _ => ["Step 1"];
        var (runner, job) = DevJob();
        var progress = new Reports();
        string? whileRunning = null;
        target.WhileRunning = _ =>
        {
            lock (progress.Snapshots) whileRunning = runner.RunningMessages(progress.Snapshots[0].Id, "a.sql");
            return Task.CompletedTask;
        };

        var execution = await runner.StartAsync(job.Id, Password("pw"), progress);

        Assert.Equal("Step 1\n", whileRunning);
        Assert.Null(runner.RunningMessages(execution!.Id, "a.sql"));
    }

    [Fact]
    public async Task Messages_after_the_first_megabyte_are_replaced_by_one_truncation_line()
    {
        workspace.Script("a.sql", "select 1");
        var line = new string('x', 999);
        target.Messages = _ => Enumerable.Repeat(line, 1100);
        var (runner, job) = DevJob();

        var execution = await runner.StartAsync(job.Id, Password("pw"));

        // Each line takes 1000 bytes with its line break, so 1048 lines fit in 1 MB (1,048,576 bytes).
        var expected = string.Concat(Enumerable.Repeat(line + "\n", 1048)) + "…output truncated\n";
        Assert.Equal(expected, execution!.Scripts[0].Messages);
        Assert.Equal(expected, workspace.Runner(target).GetExecution(execution.Id)!.Scripts[0].Messages);
    }

    private (ScriptRunner Runner, Job Job) DevJob(int threads = 4, TimeProvider? time = null)
    {
        var runner = workspace.Runner(target, time: time);
        runner.SaveGlobalDefaults(runner.GlobalDefaults() with { Threads = threads });
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        return (runner, runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder));
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Collects progress reports in order. Reports can come from several threads.</summary>
    private sealed class Reports : IProgress<Execution>
    {
        public List<Execution> Snapshots { get; } = [];

        public void Report(Execution value)
        {
            lock (Snapshots) Snapshots.Add(value);
        }
    }
}

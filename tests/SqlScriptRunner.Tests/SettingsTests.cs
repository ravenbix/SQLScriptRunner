using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;
using static SqlScriptRunner.Tests.TempWorkspace;

namespace SqlScriptRunner.Tests;

/// <summary>US-11, US-12: a setting comes from the Job's Override, else its Connection's Override, else the Global default.</summary>
public sealed class SettingsTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();
    private readonly ScriptRunner runner;
    private readonly Connection dev;
    private readonly Job job;

    public SettingsTests()
    {
        workspace.Script("a.sql", "select 1");
        runner = workspace.Runner(target);
        dev = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        job = runner.AddJob("Release 43", dev.Id, "AppDb", workspace.ScriptFolder);
    }

    public void Dispose() => workspace.Dispose();

    [Fact]
    public void The_original_defaults_are_4_threads_stop_on_first_failure_on_and_validate_before_running_on()
    {
        Assert.Equal(new Settings(4, true, true), runner.GlobalDefaults());
        Assert.Equal(runner.GlobalDefaults(), Settings.Original);
    }

    [Fact]
    public async Task Without_overrides_an_execution_records_the_global_defaults_saved_when_it_starts()
    {
        runner.SaveGlobalDefaults(new Settings(6, false, false));

        var execution = await runner.StartAsync(job.Id, Password("pw"));

        Assert.Equal(new Settings(6, false, false), execution!.Settings);
    }

    [Fact]
    public async Task A_connection_override_replaces_the_global_default_and_a_job_override_replaces_both()
    {
        runner.SaveGlobalDefaults(new Settings(6, false, false));
        runner.UpdateConnection(dev with { Overrides = new Overrides(Threads: 8, StopOnFailure: true) });
        runner.UpdateJob(job with { Overrides = new Overrides(Threads: 2) });

        var execution = await runner.StartAsync(job.Id, Password("pw"));

        Assert.Equal(new Settings(2, true, false), execution!.Settings);
    }

    [Fact]
    public void Overrides_are_saved_with_the_connection_and_the_job_and_a_copy_keeps_them()
    {
        runner.UpdateConnection(dev with { Overrides = new Overrides(ValidateBeforeRunning: false) });
        runner.UpdateJob(job with { Overrides = new Overrides(Threads: 3, StopOnFailure: false) });

        var copy = runner.CopyJob(job.Id, "Copy");

        Assert.Equal(new Overrides(ValidateBeforeRunning: false), runner.Connections().Single().Overrides);
        Assert.Equal(new Overrides(Threads: 3, StopOnFailure: false), runner.Jobs().Single(j => j.Id == job.Id).Overrides);
        Assert.Equal(new Overrides(Threads: 3, StopOnFailure: false), copy.Overrides);
        Assert.Equal(2, copy.Overrides.Count);
    }

    [Fact]
    public void A_threads_override_outside_1_to_32_is_not_saved()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => runner.UpdateConnection(dev with { Overrides = new Overrides(Threads: 0) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => runner.UpdateJob(job with { Overrides = new Overrides(Threads: 33) }));
        Assert.Equal(Overrides.None, runner.Connections().Single().Overrides);
        Assert.Equal(Overrides.None, runner.Jobs().Single().Overrides);
    }

    [Fact]
    public void Appearance_follows_the_system_until_it_is_set()
    {
        Assert.Equal(Appearance.System, runner.Appearance());

        runner.SaveAppearance(Appearance.Dark);

        Assert.Equal(Appearance.Dark, workspace.Runner(target).Appearance());
    }

    [Fact]
    public void The_database_file_is_the_path_the_runner_opened()
    {
        Assert.Equal(workspace.DatabasePath, runner.DatabaseFile);
    }
}

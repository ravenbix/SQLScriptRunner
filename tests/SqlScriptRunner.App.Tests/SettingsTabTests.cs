using SqlScriptRunner.Core;
using SqlScriptRunner.Tests;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.App.Tests;

/// <summary>US-11, US-12: the Settings tab, the Connection's settings and the Setup Settings pane. Plain C#, without Avalonia.</summary>
public sealed class SettingsTabTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly ScriptRunner runner;
    private readonly Connection dev;
    private readonly List<string> asked = [];
    private readonly List<Appearance> applied = [];

    public SettingsTabTests()
    {
        runner = workspace.Runner(new FakeTargetDatabase());
        dev = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        runner.AddJob("Hotfix", dev.Id, "AppDb", workspace.ScriptFolder);
    }

    public void Dispose() => workspace.Dispose();

    private MainViewModel ViewModel(UnsavedChoice answer = UnsavedChoice.Cancel) => new(runner)
    {
        AskUnsaved = () =>
        {
            asked.Add("unsaved");
            return Task.FromResult(answer);
        },
        ApplyAppearance = applied.Add,
    };

    [Fact]
    public void The_settings_tab_saves_the_global_defaults_only_on_save()
    {
        var settings = ViewModel().SettingsTab;

        Assert.Equal((4m, true, true), (settings.EditThreads, settings.EditStopOnFailure, settings.EditValidateBeforeRunning));
        Assert.Equal("All changes saved", settings.SaveStateText);
        settings.EditThreads = 6;
        settings.EditStopOnFailure = false;

        Assert.Equal("Unsaved changes", settings.SaveStateText);
        Assert.Equal(new Settings(4, true, true), runner.GlobalDefaults());
        settings.SaveCommand.Execute(null);

        Assert.Equal(new Settings(6, false, true), runner.GlobalDefaults());
        Assert.False(settings.IsDirty);
    }

    [Fact]
    public void Restore_original_defaults_sets_4_threads_and_both_switches_on_as_unsaved_changes()
    {
        runner.SaveGlobalDefaults(new Settings(9, false, false));
        var settings = ViewModel().SettingsTab;

        settings.RestoreCommand.Execute(null);

        Assert.Equal((4m, true, true), (settings.EditThreads, settings.EditStopOnFailure, settings.EditValidateBeforeRunning));
        Assert.True(settings.IsDirty);
        Assert.Equal("Original defaults: 4 threads, stop on first failure on, validate before running on", settings.OriginalText);
    }

    [Fact]
    public void Appearance_applies_at_once_and_is_not_part_of_save()
    {
        var viewModel = ViewModel();

        viewModel.SettingsTab.AppearanceIndex = 2;

        Assert.Equal([Appearance.Dark], applied);
        Assert.Equal(Appearance.Dark, runner.Appearance());
        Assert.False(viewModel.SettingsTab.IsDirty);
        Assert.Equal(2, ViewModel().SettingsTab.AppearanceIndex);
    }

    [Fact]
    public void Local_data_shows_the_database_file()
    {
        Assert.Equal(workspace.DatabasePath, ViewModel().SettingsTab.DatabaseFile);
    }

    [Fact]
    public async Task Leaving_the_settings_tab_with_unsaved_changes_asks()
    {
        var viewModel = ViewModel();
        await viewModel.GoCommand.ExecuteAsync(Section.Settings);
        viewModel.SettingsTab.EditThreads = 2;

        await viewModel.GoCommand.ExecuteAsync(Section.Jobs);

        Assert.Equal(["unsaved"], asked);
        Assert.True(viewModel.IsSettings);
    }

    [Fact]
    public void A_connection_override_shows_overridden_with_the_global_default_to_go_back_to()
    {
        var connection = ViewModel().SelectedConnection!;
        var threads = connection.EditSettings.Threads;
        Assert.Equal((4m, "Global default", false), (threads.Value, threads.Source, threads.Overridden));

        threads.Value = 8;

        Assert.Equal(("Overridden", true, "Use global default (4)"), (threads.Source, threads.Overridden, threads.FallbackText));
        Assert.True(connection.IsDirty);
        connection.SaveCommand.Execute(null);
        Assert.Equal(new Overrides(Threads: 8), runner.Connections().Single().Overrides);

        threads.ResetCommand.Execute(null);

        Assert.Equal((4m, "Global default", false), (threads.Value, threads.Source, threads.Overridden));
        Assert.True(connection.IsDirty);
    }

    [Fact]
    public void The_setup_settings_pane_shows_where_each_value_comes_from_and_removes_all_overrides()
    {
        runner.UpdateConnection(dev with { Overrides = new Overrides(Threads: 8) });
        var job = ViewModel().SelectedJob!;
        var settings = job.SetupSettings;

        Assert.Equal(("From connection", "Use connection (8)"), (settings.Threads.Source, settings.Threads.FallbackText));
        Assert.Equal("Global default", settings.StopOnFailure.Source);
        Assert.Equal("8 threads, stop on first failure on, validate before running on", settings.Summary);
        Assert.False(settings.HasOverrides);

        settings.Threads.Value = 2;
        settings.StopOnFailure.Value = false;

        Assert.Equal("2 threads, stop on first failure off, validate before running on", settings.Summary);
        Assert.Equal("2 overrides", settings.OverrideCountText);
        Assert.Equal("Use global default (on)", settings.StopOnFailure.FallbackText);
        Assert.True(job.IsDirty);
        settings.RemoveAllCommand.Execute(null);

        Assert.Equal("8 threads, stop on first failure on, validate before running on", settings.Summary);
        Assert.False(job.IsDirty);
    }

    [Fact]
    public void A_saved_global_default_shows_on_every_job_that_does_not_override_it()
    {
        var viewModel = ViewModel();
        var job = viewModel.SelectedJob!;

        viewModel.SettingsTab.EditThreads = 12;
        Assert.Equal(4m, job.SetupSettings.Threads.Value); // not saved yet
        viewModel.SettingsTab.SaveCommand.Execute(null);

        Assert.Equal(12m, job.SetupSettings.Threads.Value);
        Assert.Equal("Use global default (12)", viewModel.SelectedConnection!.EditSettings.Threads.FallbackText);
    }

    [Fact]
    public void A_saved_connection_override_shows_on_its_jobs()
    {
        var viewModel = ViewModel();
        var connection = viewModel.SelectedConnection!;

        connection.EditSettings.ValidateBeforeRunning.Value = false;
        connection.SaveCommand.Execute(null);

        var validate = viewModel.SelectedJob!.SetupSettings.ValidateBeforeRunning;
        Assert.Equal((false, "From connection"), ((bool)validate.Value, validate.Source));
    }
}

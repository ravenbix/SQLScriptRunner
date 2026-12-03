using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.App.Tests;

public sealed class JobsTests : IDisposable
{
    private readonly Screens screens = new();

    public void Dispose() => screens.Dispose();

    private MainViewModel ViewModel(string? password = "pw")
    {
        var folder = screens.Folder("release-44", ("01_tables.sql", "create table t (x int)"), ("02_views.sql", "select * from missing"));
        var connection = screens.Runner.AddConnection("SQL01 test", "sql01", "deploy_svc", "Sales");
        screens.Runner.AddJob("Release 44", connection.Id, "Sales", folder);
        return new MainViewModel(screens.Runner) { AskPassword = _ => Task.FromResult(password) };
    }

    [AvaloniaFact]
    public void Each_job_shows_its_database_its_connection_and_a_status_pill()
    {
        var job = Assert.Single(ViewModel().Jobs);

        Assert.Equal(("Sales on SQL01 test", "Not executed yet", "Never"), (job.ListTarget, job.ListStatus, job.ListKey));
    }

    [AvaloniaFact]
    public async Task Start_asks_for_the_password_then_shows_each_script_status_and_the_target_the_server_reported()
    {
        screens.Target.ServerName = _ => "SQL01";
        screens.Target.BatchError = sql => sql.Contains("missing") ? "Invalid object name 'missing'." : null;
        var viewModel = ViewModel();
        var job = viewModel.SelectedJob!;

        await job.StartCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal([("01_tables.sql", "Succeeded"), ("02_views.sql", "Failed")], job.Scripts.Select(s => (s.Path, s.StatusKey)));
        Assert.Equal("Line 1 (batch 1): Invalid object name 'missing'.", job.Scripts[1].Error);
        Assert.Equal(("Failed", "Failed", "Execution 1", "SQL01, Sales"), (job.ListStatus, job.ListKey, job.Shown.ExecutionTitle, job.Shown.TargetText));
        Assert.True(job.StartCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task Start_after_save_and_continue_opens_the_execution_tab_and_runs_the_saved_folder()
    {
        var viewModel = ViewModel();
        viewModel.AskUnsaved = () => Task.FromResult(UnsavedChoice.SaveAndContinue);
        var job = viewModel.SelectedJob!;
        job.SetupFolder = screens.Folder("release-45", ("10_new.sql", "select 1"));

        await job.StartCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(MainViewModel.ExecutionTab, viewModel.JobTab);
        Assert.Equal(["10_new.sql"], job.Scripts.Select(s => s.Path));
        Assert.False(job.IsDirty);
    }

    [AvaloniaFact]
    public void Closing_the_window_with_unsaved_changes_asks_and_cancel_keeps_it_open()
    {
        var window = screens.MainWindow(ViewModel());
        var viewModel = (MainViewModel)window.DataContext!;
        var asked = 0;
        viewModel.AskUnsaved = () =>
        {
            asked++;
            return Task.FromResult(asked == 1 ? UnsavedChoice.Cancel : UnsavedChoice.DiscardChanges);
        };
        viewModel.SelectedJob!.SetupName = "Release 45";

        window.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, asked);
        Assert.True(window.IsVisible);

        window.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, asked);
        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public async Task When_the_connection_fails_at_start_no_script_runs_and_the_user_sees_the_reason()
    {
        screens.Target.ConnectError = _ => "Login failed for user 'deploy_svc'.";
        var job = ViewModel().SelectedJob!;

        await job.StartCommand.ExecuteAsync(null);

        Assert.Equal("Nothing ran: the connection failed. Login failed for user 'deploy_svc'.", job.LastError);
        Assert.Empty(screens.Target.Executed);
        Assert.False(job.Shown.HasExecution);
    }

    [AvaloniaFact]
    public async Task Cancelling_the_sign_in_runs_nothing()
    {
        var job = ViewModel(password: null).SelectedJob!;

        await job.StartCommand.ExecuteAsync(null);

        Assert.Empty(screens.Target.Executed);
        Assert.Null(job.LastError);
    }

    [AvaloniaFact]
    public async Task A_restart_shows_each_jobs_most_recent_execution()
    {
        ViewModel();
        var job = screens.Runner.Jobs().Single();
        await screens.Runner.Start(job.Id, new FakePassPrompts()).Completion;
        await screens.Runner.Start(job.Id, new FakePassPrompts()).Completion;

        var reopened = new MainViewModel(screens.Runner).SelectedJob!;

        Assert.Equal(("Execution 2", "Succeeded"), (reopened.Shown.ExecutionTitle, reopened.ListStatus));
        Assert.Equal(2, reopened.Scripts.Count);
    }
}

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace SqlScriptRunner.App.Tests;

/// <summary>US-9: the user finds and manages Jobs in the job list.</summary>
public sealed class ManageJobsTests : IDisposable
{
    private readonly Screens screens = new();
    private readonly List<string> asked = [];

    public void Dispose() => screens.Dispose();

    /// <summary>Three Jobs on two Connections; Release 44 is added last, so it is first and selected.</summary>
    private MainViewModel ViewModel(bool confirm = true)
    {
        var folder = screens.Folder("release-44", ("01_tables.sql", "create table t (x int)"));
        var test = screens.Runner.AddConnection("SQL01 test", "sql01", "deploy_svc", "Sales");
        var docker = screens.Runner.AddConnection("Local Docker", "localhost", "sa", "Sales_Dev");
        screens.Runner.AddJob("Nightly maintenance", test.Id, "Reporting", folder);
        screens.Runner.AddJob("Hotfix 43.2", docker.Id, "Sales_Dev", folder);
        screens.Runner.AddJob("Release 44", test.Id, "Sales", folder);
        return new MainViewModel(screens.Runner)
        {
            AskPassword = _ => Task.FromResult<string?>("pw"),
            AskConfirm = question =>
            {
                asked.Add($"{question.Question} [{question.Act} / {question.Keep}]");
                return Task.FromResult(confirm);
            },
        };
    }

    private static JobItem Job(MainViewModel viewModel, string name) => viewModel.Jobs.Single(j => j.Name == name);

    [AvaloniaFact]
    public void The_search_box_finds_jobs_by_name_database_or_connection_and_ignores_case()
    {
        var viewModel = ViewModel();
        Assert.Equal("3", viewModel.JobCountText);

        string[] Found() => viewModel.Jobs.Where(j => j.InSearch).Select(j => j.Name).ToArray();
        viewModel.JobSearch = "hotfix";
        Assert.Equal(["Hotfix 43.2"], Found());
        Assert.Equal("1 of 3", viewModel.JobCountText);
        viewModel.JobSearch = "REPORTING";
        Assert.Equal(["Nightly maintenance"], Found());
        viewModel.JobSearch = "sql01 ";
        Assert.Equal(["Release 44", "Nightly maintenance"], Found());
        viewModel.JobSearch = "";
        Assert.Equal(["Release 44", "Hotfix 43.2", "Nightly maintenance"], Found());
        Assert.Equal("3", viewModel.JobCountText);
    }

    [AvaloniaFact]
    public void A_search_hides_the_other_jobs_in_the_list_and_keeps_the_selected_job_open()
    {
        var window = screens.MainWindow(ViewModel());
        var viewModel = (MainViewModel)window.DataContext!;
        var selected = viewModel.SelectedJob;

        viewModel.JobSearch = "docker";
        Dispatcher.UIThread.RunJobs();

        var shown = window.GetVisualDescendants().OfType<ListBoxItem>().Where(i => i.DataContext is JobItem && i.IsVisible)
            .Select(i => ((JobItem)i.DataContext!).Name);
        Assert.Equal(["Hotfix 43.2"], shown);
        Assert.Same(selected, viewModel.SelectedJob);
    }

    [AvaloniaFact]
    public async Task Copy_adds_the_same_job_under_a_new_name_first_in_the_list_and_opens_it_on_setup()
    {
        var viewModel = ViewModel();
        viewModel.JobTab = MainViewModel.ExecutionTab;

        await Job(viewModel, "Hotfix 43.2").CopyCommand.ExecuteAsync(null);

        Assert.Equal(["Hotfix 43.2 (copy)", "Release 44", "Hotfix 43.2", "Nightly maintenance"], viewModel.Jobs.Select(j => j.Name));
        Assert.Equal("4", viewModel.JobCountText);
        Assert.Same(viewModel.Jobs[0], viewModel.SelectedJob);
        Assert.Equal(("Sales_Dev on Local Docker", MainViewModel.SetupTab), (viewModel.SelectedJob!.ListTarget, viewModel.JobTab));
        Assert.Equal("Hotfix 43.2 (copy)", screens.Runner.Jobs()[0].Name);
    }

    [AvaloniaFact]
    public void Rename_on_setup_renames_the_job_in_the_list_after_save()
    {
        var job = ViewModel().SelectedJob!;

        job.SetupName = "Release 45";
        Assert.Equal("Release 44", job.Name);
        job.SaveCommand.Execute(null);

        Assert.Equal("Release 45", job.Name);
        Assert.Equal("Release 45", screens.Runner.Jobs()[0].Name);
    }

    [AvaloniaFact]
    public async Task Save_and_a_pass_move_the_job_to_the_top_of_the_list_and_keep_it_selected()
    {
        var viewModel = ViewModel();
        screens.MainWindow(viewModel);
        // After the window, which sets the real dialogs.
        var unsavedAsked = 0;
        viewModel.AskUnsaved = () =>
        {
            unsavedAsked++;
            return Task.FromResult(UnsavedChoice.Cancel);
        };
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw");
        var nightly = Job(viewModel, "Nightly maintenance");
        viewModel.SelectedJob = nightly;

        nightly.SetupName = "Nightly";
        nightly.SaveCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(["Nightly", "Release 44", "Hotfix 43.2"], viewModel.Jobs.Select(j => j.Name));
        Assert.Same(nightly, viewModel.SelectedJob);

        var hotfix = Job(viewModel, "Hotfix 43.2");
        viewModel.SelectedJob = hotfix;
        await hotfix.StartCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(["Hotfix 43.2", "Nightly", "Release 44"], viewModel.Jobs.Select(j => j.Name));
        Assert.Same(hotfix, viewModel.SelectedJob);
        Assert.Equal(viewModel.Jobs.Select(j => j.Job.Id), screens.Runner.Jobs().Select(j => j.Id));
        Assert.Equal(0, unsavedAsked); // moving a row does not look like a change of Job
    }

    [AvaloniaFact]
    public async Task Delete_asks_first_then_deletes_the_job_with_its_history_and_opens_the_next_job()
    {
        var viewModel = ViewModel();
        var job = viewModel.SelectedJob!;
        await job.StartCommand.ExecuteAsync(null);
        var execution = job.Shown.Execution!.Id;

        await job.DeleteCommand.ExecuteAsync(null);

        Assert.Equal(["Delete the Job 'Release 44' and all of its Execution history? This cannot be undone. [Delete / Keep]"], asked);
        Assert.Equal(["Hotfix 43.2", "Nightly maintenance"], viewModel.Jobs.Select(j => j.Name));
        Assert.Equal(("2", "Hotfix 43.2"), (viewModel.JobCountText, viewModel.SelectedJob?.Name));
        Assert.Null(screens.Runner.GetExecution(execution));
    }

    [AvaloniaFact]
    public async Task Delete_that_is_not_confirmed_deletes_nothing()
    {
        var viewModel = ViewModel(confirm: false);

        await viewModel.SelectedJob!.DeleteCommand.ExecuteAsync(null);

        Assert.Single(asked);
        Assert.Equal(3, viewModel.Jobs.Count);
        Assert.Equal(3, screens.Runner.Jobs().Count);
    }

    [AvaloniaFact]
    public async Task Delete_is_unavailable_while_a_pass_is_in_progress()
    {
        var viewModel = ViewModel();
        var job = viewModel.SelectedJob!;
        bool? during = null;
        screens.Target.BatchError = _ =>
        {
            during = Dispatcher.UIThread.Invoke(() => job.DeleteCommand.CanExecute(null));
            return null;
        };

        await job.StartCommand.ExecuteAsync(null);

        Assert.False(during);
        Assert.True(job.DeleteCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task A_pass_that_fails_to_start_marks_the_job_until_the_user_dismisses_the_error()
    {
        screens.Target.ConnectError = _ => "Login failed for user 'deploy_svc'.";
        var viewModel = ViewModel();
        var job = viewModel.SelectedJob!;

        await job.StartCommand.ExecuteAsync(null);
        viewModel.SelectedJob = Job(viewModel, "Hotfix 43.2");

        Assert.True(job.HasError);
        Assert.Equal("Nothing ran: the connection failed. Login failed for user 'deploy_svc'.", job.LastError);
        var reopened = Job(new MainViewModel(screens.Runner), "Release 44");
        Assert.Equal(job.LastError, reopened.LastError); // the mark survives a restart

        reopened.DismissErrorCommand.Execute(null);

        Assert.False(reopened.HasError);
        Assert.Null(Job(new MainViewModel(screens.Runner), "Release 44").LastError);
    }

    [AvaloniaFact]
    public async Task An_unexpected_error_marks_the_job_and_the_app_goes_on()
    {
        var viewModel = ViewModel();
        viewModel.AskPassword = _ => throw new TimeoutException("The Sign in dialog did not answer.");
        var job = viewModel.SelectedJob!;

        await job.StartCommand.ExecuteAsync(null);

        Assert.Equal("The Pass stopped on an unexpected error. The Sign in dialog did not answer.", job.LastError);
        Assert.False(job.Starting);
        Assert.True(job.StartCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task A_pass_that_ends_with_an_error_marks_the_job()
    {
        screens.Target.BatchError = _ => "Invalid object name 'missing'.";
        var job = ViewModel().SelectedJob!;

        await job.StartCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Pass 1 of Execution 1 failed: 1 Script failed. First: 01_tables.sql", job.LastError);
    }

    [AvaloniaFact]
    public async Task A_later_pass_that_leaves_its_execution_succeeded_removes_the_error_banner_and_the_mark()
    {
        screens.Target.BatchError = _ => "Invalid object name 'missing'.";
        var viewModel = ViewModel();
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = _ => Task.FromResult<string?>("pw"); // the window set the Sign in dialog
        var job = viewModel.SelectedJob!;
        await job.StartCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Border[] Shown() => window.GetVisualDescendants().OfType<Border>()
            .Where(b => b.IsEffectivelyVisible && (b.Classes.Contains("error") || b.Child is TextBlock { Text: "Error to review" })).ToArray();
        Assert.Equal(2, Shown().Length);

        screens.Target.BatchError = _ => null;
        await job.StartCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Null(job.LastError);
        Assert.Empty(Shown());
    }
}

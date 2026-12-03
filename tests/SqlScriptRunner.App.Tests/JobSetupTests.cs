using SqlScriptRunner.Core;
using SqlScriptRunner.Tests;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.App.Tests;

/// <summary>US-14 on the Setup tab: edits show at once and take effect only on Save. Plain C#, without Avalonia.</summary>
public sealed class JobSetupTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly ScriptRunner runner;
    private readonly Connection dev, docker;
    private readonly List<string> asked = [];

    public JobSetupTests()
    {
        runner = workspace.Runner(new FakeTargetDatabase());
        dev = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        docker = runner.AddConnection("Docker", "localhost,1433", "sa", "Sales_Dev");
        runner.AddJob("Hotfix", dev.Id, "AppDb", workspace.ScriptFolder);
        runner.AddJob("Release 44", dev.Id, "AppDb", workspace.ScriptFolder);
    }

    public void Dispose() => workspace.Dispose();

    /// <summary>The Jobs tab with Release 44 selected. The unsaved changes question gives the answer.</summary>
    private MainViewModel ViewModel(UnsavedChoice answer = UnsavedChoice.Cancel) => new(runner)
    {
        AskUnsaved = () =>
        {
            asked.Add("unsaved");
            return Task.FromResult(answer);
        },
    };

    private Job Saved(string name) => runner.Jobs().Single(j => j.Name == name);

    [Fact]
    public void A_job_opens_with_its_saved_values_and_no_changes()
    {
        var job = ViewModel().SelectedJob!;

        Assert.Equal(("Release 44", dev, "AppDb", workspace.ScriptFolder, "*.sql", true),
            (job.SetupName, job.SetupConnection, job.SetupDatabase, job.SetupFolder, job.SetupPattern, job.SetupIncludeSubfolders));
        Assert.Equal("sql01, SQL login deployer", job.SetupServerText);
        Assert.Equal(("All changes saved", false), (job.SaveStateText, job.IsDirty));
        Assert.False(job.SaveCommand.CanExecute(null));
        Assert.False(job.DiscardCommand.CanExecute(null));
        Assert.Equal("Unavailable: there are no unsaved changes.", job.SaveTip);
    }

    [Fact]
    public void An_edit_shows_at_once_and_is_not_saved()
    {
        var job = ViewModel().SelectedJob!;

        job.SetupName = "Release 45";

        Assert.Equal(("Unsaved changes", true), (job.SaveStateText, job.IsDirty));
        Assert.True(job.SaveCommand.CanExecute(null));
        Assert.True(job.DiscardCommand.CanExecute(null));
        Assert.Equal("Release 44", job.Name);
        Assert.Equal("Release 44", runner.Jobs()[0].Name);
    }

    [Fact]
    public void Undoing_an_edit_by_hand_leaves_no_changes()
    {
        var job = ViewModel().SelectedJob!;

        job.SetupPattern = "0*.sql";
        job.SetupPattern = "*.sql";

        Assert.False(job.IsDirty);
    }

    [Fact]
    public void Choosing_another_connection_shows_its_server_and_sign_in_and_fills_its_default_database()
    {
        var job = ViewModel().SelectedJob!;

        job.SetupConnection = docker;

        Assert.Equal(("Sales_Dev", "localhost,1433, SQL login sa"), (job.SetupDatabase, job.SetupServerText));
        Assert.Equal(dev, job.Connection);
    }

    [Fact]
    public void Save_stores_every_field_and_the_job_uses_them()
    {
        var job = ViewModel().SelectedJob!;
        var id = job.Job.Id;
        var other = Path.Combine(workspace.ScriptFolder, "other");
        Directory.CreateDirectory(other);

        (job.SetupName, job.SetupConnection) = ("Release 45", docker);
        (job.SetupDatabase, job.SetupFolder, job.SetupPattern, job.SetupIncludeSubfolders) = ("Sales", other, "0*.sql", false);
        job.SaveCommand.Execute(null);

        Assert.Equal(new Job(id, "Release 45", docker.Id, "Sales", other, "0*.sql", false), Saved("Release 45"));
        Assert.Equal(("Release 45", docker, "Sales"), (job.Name, job.Connection, job.Database));
        Assert.Equal(("All changes saved", false), (job.SaveStateText, job.IsDirty));
    }

    [Fact]
    public void Save_with_an_empty_name_keeps_the_edits_and_says_why()
    {
        var job = ViewModel().SelectedJob!;

        job.SetupName = " ";
        job.SaveCommand.Execute(null);

        Assert.Equal("Enter a name, a database, a folder and a file pattern, and choose a Connection.", job.SaveError);
        Assert.True(job.IsDirty);
        Assert.Equal("Release 44", Saved("Release 44").Name);
    }

    [Fact]
    public void Discard_returns_to_the_last_saved_state()
    {
        var job = ViewModel().SelectedJob!;
        (job.SetupName, job.SetupConnection, job.SetupIncludeSubfolders) = ("Release 45", docker, false);

        job.DiscardCommand.Execute(null);

        Assert.Equal(("Release 44", dev, "AppDb", true), (job.SetupName, job.SetupConnection, job.SetupDatabase, job.SetupIncludeSubfolders));
        Assert.False(job.IsDirty);
    }

    [Fact]
    public async Task Browse_puts_the_chosen_folder_in_the_form()
    {
        var viewModel = ViewModel();
        viewModel.AskFolder = () => Task.FromResult<string?>("/deploy/release-45");

        await viewModel.SelectedJob!.BrowseCommand.ExecuteAsync(null);

        Assert.Equal("/deploy/release-45", viewModel.SelectedJob.SetupFolder);
    }

    // The question: Save and continue, Discard changes or Cancel.

    [Fact]
    public async Task Selecting_another_job_with_unsaved_changes_asks_and_cancel_keeps_the_edits()
    {
        var viewModel = ViewModel(UnsavedChoice.Cancel);
        var release = viewModel.SelectedJob!;
        release.SetupName = "Release 45";

        viewModel.SelectedJob = viewModel.Jobs[1];
        await viewModel.Switching;

        Assert.Equal(["unsaved"], asked);
        Assert.Same(release, viewModel.SelectedJob);
        Assert.Equal("Release 45", release.SetupName);
    }

    [Fact]
    public async Task Selecting_another_job_after_save_and_continue_saves_then_opens_it()
    {
        var viewModel = ViewModel(UnsavedChoice.SaveAndContinue);
        viewModel.SelectedJob!.SetupName = "Release 45";

        viewModel.SelectedJob = viewModel.Jobs[1];
        await viewModel.Switching;

        Assert.Equal("Hotfix", viewModel.SelectedJob!.Name);
        Assert.Equal("Release 45", viewModel.Jobs[0].Name);
        Assert.Single(runner.Jobs(), j => j.Name == "Release 45");
    }

    [Fact]
    public async Task Selecting_another_job_after_discard_changes_drops_the_edits_then_opens_it()
    {
        var viewModel = ViewModel(UnsavedChoice.DiscardChanges);
        var release = viewModel.SelectedJob!;
        release.SetupName = "Release 45";

        viewModel.SelectedJob = viewModel.Jobs[1];
        await viewModel.Switching;

        Assert.Equal("Hotfix", viewModel.SelectedJob!.Name);
        Assert.Equal(("Release 44", false), (release.SetupName, release.IsDirty));
    }

    [Fact]
    public async Task Selecting_another_job_without_changes_does_not_ask()
    {
        var viewModel = ViewModel();

        viewModel.SelectedJob = viewModel.Jobs[1];
        await viewModel.Switching;

        Assert.Empty(asked);
        Assert.Equal("Hotfix", viewModel.SelectedJob!.Name);
    }

    [Fact]
    public async Task Leaving_the_jobs_tab_with_unsaved_changes_asks()
    {
        var viewModel = ViewModel(UnsavedChoice.Cancel);
        viewModel.SelectedJob!.SetupName = "Release 45";

        await viewModel.GoCommand.ExecuteAsync(Section.Settings);

        Assert.Equal(["unsaved"], asked);
        Assert.True(viewModel.IsJobs);
    }

    [Fact]
    public async Task Leaving_the_jobs_tab_without_changes_does_not_ask()
    {
        var viewModel = ViewModel();

        await viewModel.GoCommand.ExecuteAsync(Section.Connections);

        Assert.Empty(asked);
        Assert.True(viewModel.IsConnections);
    }

    [Fact]
    public async Task Opening_add_job_with_unsaved_changes_asks_first()
    {
        var viewModel = ViewModel(UnsavedChoice.Cancel);
        var opened = false;
        viewModel.AskAddJob = () =>
        {
            opened = true;
            return Task.FromResult<Job?>(null);
        };
        viewModel.SelectedJob!.SetupName = "Release 45";

        await viewModel.AddJobCommand.ExecuteAsync(null);

        Assert.Equal(["unsaved"], asked);
        Assert.False(opened);
    }

    [Fact]
    public async Task Starting_a_pass_with_unsaved_changes_asks_and_cancel_runs_nothing()
    {
        var viewModel = ViewModel(UnsavedChoice.Cancel);
        var job = viewModel.SelectedJob!;
        viewModel.AskPassword = _ => throw new InvalidOperationException("Start asked for the password.");
        job.SetupName = "Release 45";

        await job.StartCommand.ExecuteAsync(null);

        Assert.Equal(["unsaved"], asked);
        Assert.Null(runner.LastExecution(job.Job.Id));
        Assert.Equal(MainViewModel.SetupTab, viewModel.JobTab);
    }

    [Fact]
    public async Task Closing_the_app_with_unsaved_changes_asks()
    {
        var viewModel = ViewModel(UnsavedChoice.Cancel);
        Assert.True(await viewModel.ConfirmUnsavedAsync());
        viewModel.SelectedJob!.SetupName = "Release 45";

        Assert.True(viewModel.HasUnsavedChanges);
        Assert.False(await viewModel.ConfirmUnsavedAsync());
        Assert.Equal(["unsaved"], asked);
    }

    [Fact]
    public async Task Save_and_continue_that_is_not_valid_does_not_continue_and_opens_setup()
    {
        var viewModel = ViewModel(UnsavedChoice.SaveAndContinue);
        viewModel.JobTab = MainViewModel.ExecutionTab;
        viewModel.SelectedJob!.SetupDatabase = "";

        await viewModel.GoCommand.ExecuteAsync(Section.Settings);

        Assert.True(viewModel.IsJobs);
        Assert.Equal(MainViewModel.SetupTab, viewModel.JobTab);
        Assert.NotNull(viewModel.SelectedJob.SaveError);
    }

    // Folder not found.

    [Fact]
    public void A_job_whose_folder_is_not_found_cannot_start_but_can_be_edited_and_saved()
    {
        var missing = Path.Combine(workspace.ScriptFolder, "missing");
        workspace.Script("a.sql", "select 1");
        runner.UpdateJob(Saved("Release 44") with { Folder = missing });
        var job = ViewModel().SelectedJob!;

        Assert.True(job.FolderMissing);
        Assert.Equal(("Folder not found", "Warning"), (job.ListStatus, job.ListKey));
        Assert.False(job.StartCommand.CanExecute(null));
        Assert.Equal("Unavailable: the folder is not found. Change the folder on Setup and save.", job.StartTip);

        job.SetupName = "Release 45";
        job.SaveCommand.Execute(null);
        Assert.Equal(missing, Saved("Release 45").Folder);
        Assert.True(job.FolderMissing);

        job.SetupFolder = workspace.ScriptFolder;
        job.SaveCommand.Execute(null);
        Assert.False(job.FolderMissing);
        Assert.True(job.StartCommand.CanExecute(null));
    }

    [Fact]
    public void The_folder_state_updates_on_refresh_and_window_focus_and_not_before()
    {
        var folder = Path.Combine(workspace.ScriptFolder, "later");
        runner.UpdateJob(Saved("Release 44") with { Folder = folder });
        var viewModel = ViewModel();
        var job = viewModel.SelectedJob!;

        Directory.CreateDirectory(folder);
        Assert.True(job.FolderMissing); // no file-system watcher

        job.RefreshFolderCommand.Execute(null);
        Assert.False(job.FolderMissing);

        Directory.Delete(folder);
        viewModel.RefreshFolders();
        Assert.True(job.FolderMissing);
    }

    [Fact]
    public async Task The_folder_state_updates_when_the_job_opens()
    {
        var folder = Path.Combine(workspace.ScriptFolder, "later");
        runner.UpdateJob(Saved("Release 44") with { Folder = folder });
        var viewModel = ViewModel();
        var release = viewModel.SelectedJob!;
        viewModel.SelectedJob = viewModel.Jobs[1];
        await viewModel.Switching;

        Directory.CreateDirectory(folder);
        viewModel.SelectedJob = release;
        await viewModel.Switching;

        Assert.False(release.FolderMissing);
    }
}

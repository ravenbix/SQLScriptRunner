using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>The main window: the app header sections and the Jobs tab.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    /// <summary>The Job tabs in order: Setup, Validate, Execution, History.</summary>
    public const int SetupTab = 0, ExecutionTab = 2;

    public MainViewModel(ScriptRunner runner)
    {
        Runner = runner;
        Connections = runner.Connections();
        foreach (var job in runner.Jobs())
            Jobs.Add(new JobItem(job, Connections.Single(c => c.Id == job.ConnectionId), runner.LastExecution(job.Id), this));
        SelectedJob = Jobs.FirstOrDefault();
    }

    public ScriptRunner Runner { get; }

    /// <summary>Shows the Add job dialog. Returns the added Job, or null when cancelled. Set by the window.</summary>
    public Func<Task<Job?>> AskAddJob { get; set; } = () => Task.FromResult<Job?>(null);

    /// <summary>Shows the Sign in dialog. Returns the password, or null when cancelled. Set by the window.</summary>
    public Func<Connection, Task<string?>> AskPassword { get; set; } = _ => Task.FromResult<string?>(null);

    /// <summary>Asks Save and continue, Discard changes or Cancel. Set by the window.</summary>
    public Func<Task<UnsavedChoice>> AskUnsaved { get; set; } = () => Task.FromResult(UnsavedChoice.Cancel);

    /// <summary>Shows the folder picker. Returns the chosen folder, or null when cancelled. Set by the window.</summary>
    public Func<Task<string?>> AskFolder { get; set; } = () => Task.FromResult<string?>(null);

    /// <summary>Every Connection, by name, for the Connection box on Setup.</summary>
    [ObservableProperty] public partial IReadOnlyList<Connection> Connections { get; private set; }

    /// <summary>Asks to confirm a deletion. True to go ahead. Set by the window.</summary>
    public Func<string, Task<bool>> AskConfirm { get; set; } = _ => Task.FromResult(false);

    public ObservableCollection<JobItem> Jobs { get; } = [];

    public string JobCountText => $"{Jobs.Count}";

    /// <summary>The job list search: name, database or Connection. The list hides each Job that is not <see cref="JobItem.InSearch"/>.</summary>
    [ObservableProperty] public partial string JobSearch { get; set; } = "";

    partial void OnJobSearchChanged(string value)
    {
        foreach (var job in Jobs) job.SearchChanged();
    }

    [ObservableProperty] public partial JobItem? SelectedJob { get; set; }

    /// <summary>The selected Job tab; it stays when another Job opens.</summary>
    [ObservableProperty] public partial int JobTab { get; set; } = SetupTab;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsJobs), nameof(IsConnections), nameof(IsSettings))]
    public partial string Section { get; set; } = "jobs";

    public bool IsJobs => Section == "jobs";
    public bool IsConnections => Section == "connections";
    public bool IsSettings => Section == "settings";

    public bool HasUnsavedChanges => Jobs.Any(j => j.IsDirty);

    /// <summary>True when the action can continue: nothing is unsaved, or the user saved or discarded it.</summary>
    public Task<bool> ConfirmUnsavedAsync() => Unsaved.ConfirmAsync(Jobs.Select(j => j.Editor), AskUnsaved);

    /// <summary>Reads every Job's folder state again, for example when the window gets focus. There is no file-system watcher.</summary>
    public void RefreshFolders()
    {
        foreach (var job in Jobs) job.RefreshFolder();
    }

    /// <summary>Completes when the question for the last change of Job is answered. Tests await it.</summary>
    public Task Switching { get; private set; } = Task.CompletedTask;

    // True while the guard puts back the Job that has unsaved changes.
    private bool switching;

    partial void OnSelectedJobChanged(JobItem? oldValue, JobItem? newValue)
    {
        if (switching) return;
        if (oldValue is { IsDirty: true } && oldValue != newValue)
        {
            Switching = SwitchAsync(oldValue, newValue);
            return;
        }
        newValue?.RefreshFolder();
    }

    /// <summary>Shows the edited Job again, then asks before it opens the other one.</summary>
    private async Task SwitchAsync(JobItem edited, JobItem? next)
    {
        // On the UI thread this posts, so the job list finishes its selection change before it is put back.
        await Task.Yield();
        switching = true;
        SelectedJob = edited;
        switching = false;
        if (await ConfirmUnsavedAsync()) SelectedJob = next;
    }

    [RelayCommand]
    private async Task Go(string section)
    {
        if (IsJobs && section != "jobs" && !await ConfirmUnsavedAsync()) return;
        Section = section;
    }

    [RelayCommand]
    private async Task AddJob()
    {
        if (!await ConfirmUnsavedAsync() || await AskAddJob() is not { } job) return;
        Connections = Runner.Connections(); // the dialog can add a Connection
        Open(job);
    }

    /// <summary>Copies the saved Job as "name (copy)" and opens the copy on Setup, so the user can rename it.</summary>
    internal async Task CopyAsync(JobItem job)
    {
        if (!await ConfirmUnsavedAsync()) return;
        Open(Runner.CopyJob(job.Job.Id, $"{job.Name} (copy)"));
        JobTab = SetupTab;
    }

    // A new Job has the most recent activity, so it goes first.
    private void Open(Job job)
    {
        Jobs.Insert(0, new JobItem(job, Connections.Single(c => c.Id == job.ConnectionId), null, this));
        OnPropertyChanged(nameof(JobCountText));
        SelectedJob = Jobs[0];
    }

    /// <summary>Asks, then deletes the Job and its history and opens the Job that took its place in the list.</summary>
    internal async Task DeleteAsync(JobItem job)
    {
        if (!await AskConfirm($"Delete the Job {job.Name} and all of its Execution history? This cannot be undone.")) return;
        try
        {
            Runner.DeleteJob(job.Job.Id);
        }
        catch (InvalidOperationException ex)
        {
            job.ShowDeleteError(ex.Message);
            return;
        }
        job.Editor.Discard(); // its unsaved edits go with it, so removing it does not ask
        var i = Jobs.IndexOf(job);
        Jobs.Remove(job);
        OnPropertyChanged(nameof(JobCountText));
        if (SelectedJob == job || SelectedJob is null) SelectedJob = Jobs.Count == 0 ? null : Jobs[Math.Min(i, Jobs.Count - 1)];
    }
}

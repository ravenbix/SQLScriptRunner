using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>The main window: the app header sections and the Jobs tab.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    public MainViewModel(ScriptRunner runner)
    {
        Runner = runner;
        var connections = runner.Connections().ToDictionary(c => c.Id);
        foreach (var job in runner.Jobs())
            Jobs.Add(new JobItem(job, connections[job.ConnectionId], runner.LastExecution(job.Id), this));
        SelectedJob = Jobs.FirstOrDefault();
    }

    public ScriptRunner Runner { get; }

    /// <summary>Shows the Add job dialog. Returns the added Job, or null when cancelled. Set by the window.</summary>
    public Func<Task<Job?>> AskAddJob { get; set; } = () => Task.FromResult<Job?>(null);

    /// <summary>Shows the Sign in dialog. Returns the password, or null when cancelled. Set by the window.</summary>
    public Func<Connection, Task<string?>> AskPassword { get; set; } = _ => Task.FromResult<string?>(null);

    public ObservableCollection<JobItem> Jobs { get; } = [];

    public string JobCountText => $"{Jobs.Count}";

    [ObservableProperty] public partial JobItem? SelectedJob { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsJobs), nameof(IsConnections), nameof(IsSettings))]
    public partial string Section { get; set; } = "jobs";

    public bool IsJobs => Section == "jobs";
    public bool IsConnections => Section == "connections";
    public bool IsSettings => Section == "settings";

    [RelayCommand]
    private void Go(string section) => Section = section;

    [RelayCommand]
    private async Task AddJob()
    {
        if (await AskAddJob() is not { } job) return;
        var connection = Runner.Connections().Single(c => c.Id == job.ConnectionId);
        // A new Job has the most recent activity, so it goes first.
        Jobs.Insert(0, new JobItem(job, connection, null, this));
        OnPropertyChanged(nameof(JobCountText));
        SelectedJob = Jobs[0];
    }
}

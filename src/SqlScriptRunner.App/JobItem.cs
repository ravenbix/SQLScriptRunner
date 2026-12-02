using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>A Job in the job list, with its Setup form and its most recent Execution.</summary>
public sealed partial class JobItem : ObservableObject
{
    private readonly MainViewModel owner;
    private readonly Editor<Job> editor;

    public JobItem(Job job, Connection connection, Execution? execution, MainViewModel owner)
    {
        (Job, Connection, this.owner) = (job, connection, owner);
        editor = new(Draft, SaveDraft, Show);
        editor.Load(job);
        RefreshFolder();
        if (execution is not null) Show(execution);
    }

    /// <summary>The saved Job. Start and the header use it; the Setup form shows the edits.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Database), nameof(ListTarget))]
    public partial Job Job { get; private set; }

    /// <summary>The saved Job's Connection.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SignInText), nameof(ListTarget))]
    public partial Connection Connection { get; private set; }

    public string Name => Job.Name;
    public string Database => Job.Database;
    public string SignInText => SignIn(Connection);

    internal static string SignIn(Connection connection) => $"SQL login {connection.Login}";

    /// <summary>Shows the saved Job with the Connections as they are saved now. Callers ask about unsaved changes first.</summary>
    public void Reload()
    {
        Connection = owner.Connections.Single(c => c.Id == Job.ConnectionId);
        editor.Load(Job);
    }

    // Setup: edits show at once and take effect only on Save (US-14).

    public IEditor Editor => editor;

    [ObservableProperty] public partial string SetupName { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SetupServerText))]
    public partial Connection? SetupConnection { get; set; }

    [ObservableProperty] public partial string SetupDatabase { get; set; } = "";
    [ObservableProperty] public partial string SetupFolder { get; set; } = "";
    [ObservableProperty] public partial string SetupPattern { get; set; } = "";
    [ObservableProperty] public partial bool SetupIncludeSubfolders { get; set; }

    /// <summary>The server and sign-in of the chosen Connection.</summary>
    public string SetupServerText => SetupConnection is { } c ? $"{c.Server}, {SignIn(c)}" : "";

    // A Connection fills in its default database; the user can change it.
    partial void OnSetupConnectionChanged(Connection? value) => SetupDatabase = value?.DefaultDatabase ?? "";

    public bool IsDirty => editor.HasChanges;
    public string SaveStateText => editor.Status;

    /// <summary>Why the last Save did not save; else null.</summary>
    [ObservableProperty] public partial string? SaveError { get; private set; }

    public string SaveTip => IsDirty ? "Save the changes. Validate and the next Pass use them." : "Unavailable: there are no unsaved changes.";
    public string DiscardTip => IsDirty ? "Return every field to its last saved value." : "Unavailable: there are no unsaved changes.";

    // Any edit on the form can change whether there are unsaved changes.
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName?.StartsWith("Setup", StringComparison.Ordinal) != true) return;
        foreach (var name in new[] { nameof(IsDirty), nameof(SaveStateText), nameof(SaveTip), nameof(DiscardTip) }) OnPropertyChanged(name);
        SaveCommand.NotifyCanExecuteChanged();
        DiscardCommand.NotifyCanExecuteChanged();
    }

    // No Connection chosen is ConnectionId 0, so it differs from the saved Job and Save reports it.
    private Job Draft() => Job with
    {
        Name = SetupName.Trim(), ConnectionId = SetupConnection?.Id ?? 0, Database = SetupDatabase.Trim(), Folder = SetupFolder,
        FilePattern = SetupPattern.Trim(), IncludeSubfolders = SetupIncludeSubfolders,
    };

    private Job? SaveDraft(Job draft)
    {
        if (draft is { Name: "" } or { ConnectionId: 0 } or { Database: "" } or { FilePattern: "" } || draft.Folder.Trim() == "")
        {
            SaveError = "Enter a name, a database, a folder and a file pattern, and choose a Connection.";
            owner.JobTab = MainViewModel.SetupTab;
            return null;
        }
        SaveError = null;
        Job = owner.Runner.UpdateJob(draft);
        Connection = owner.Connections.Single(c => c.Id == draft.ConnectionId);
        RefreshFolder();
        return Job;
    }

    private void Show(Job? job)
    {
        SaveError = null;
        if (job is null) return;
        SetupName = job.Name;
        SetupConnection = owner.Connections.FirstOrDefault(c => c.Id == job.ConnectionId);
        (SetupDatabase, SetupFolder, SetupPattern, SetupIncludeSubfolders) = (job.Database, job.Folder, job.FilePattern, job.IncludeSubfolders);
    }

    [RelayCommand(CanExecute = nameof(IsDirty))]
    private void Save() => editor.Save();

    [RelayCommand(CanExecute = nameof(IsDirty))]
    private void Discard() => editor.Discard();

    [RelayCommand]
    private async Task Browse()
    {
        if (await owner.AskFolder() is { } folder) SetupFolder = folder;
    }

    /// <summary>True when the saved folder was not found the last time it was read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ListStatus), nameof(ListKey), nameof(StartTip))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial bool FolderMissing { get; private set; }

    /// <summary>Reads the folder state again: when the Job opens, when the window gets focus and on Refresh.</summary>
    [RelayCommand]
    public void RefreshFolder() => FolderMissing = !Directory.Exists(Job.Folder);

    /// <summary>The Job's most recent Execution, live while its Pass runs; null before its first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExecution), nameof(ExecutionTitle), nameof(TargetText), nameof(InProgress),
        nameof(ListStatus), nameof(ListKey), nameof(ListWhen), nameof(StartTip))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial Execution? Execution { get; private set; }

    public ObservableCollection<ScriptItem> Scripts { get; } = [];

    /// <summary>Why the last Start ran nothing, such as the reason the connection failed; else null.</summary>
    [ObservableProperty] public partial string? StartError { get; private set; }

    /// <summary>True from Start until the Pass ends, including while the password is asked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartTip))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial bool Starting { get; private set; }

    public bool HasExecution => Execution is not null;
    public string ExecutionTitle => $"Execution {Execution?.Number}";
    public bool InProgress => Execution is { Result: null };

    /// <summary>The Target as the server reported it when the latest Pass connected.</summary>
    public string TargetText => Execution?.Passes is [.., var pass] ? $"{pass.ServerName}, {pass.DatabaseName}" : "";

    // Job list line.
    public string ListTarget => $"{Database} on {Connection.Name}";

    public string ListStatus => FolderMissing ? "Folder not found" : Execution switch
    {
        null => "Not executed yet",
        { Result: { } result } => $"{result}",
        { } running => $"Pass {running.Passes.Count}, {100 * running.Scripts.Count(s => s.Status is ScriptStatus.Succeeded or ScriptStatus.Failed) / running.Scripts.Count}%",
    };

    public string ListKey => FolderMissing ? "Warning" : Execution switch { null => "Never", { Result: { } result } => $"{result}", _ => "Running" };

    public string ListWhen => Execution?.Passes is not [var first, ..] ? ""
        : InProgress ? "Now"
        : first.StartedAt.ToLocalTime().Date == DateTime.Today ? first.StartedAt.ToLocalTime().ToString("HH:mm")
        : first.StartedAt.ToLocalTime().ToString("d MMM");

    public string StartTip => Starting || InProgress
        ? "Unavailable while a Pass is in progress."
        : FolderMissing ? "Unavailable: the folder is not found. Change the folder on Setup and save."
        : "Start a new Execution with the saved values. It runs every Script in the folder as it is on disk now.";

    private bool CanStart() => !Starting && !InProgress && !FolderMissing;

    /// <summary>Asks about unsaved changes first, then opens the Execution tab and starts.</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task Start()
    {
        if (!await owner.ConfirmUnsavedAsync() || !CanStart()) return; // a saved folder can be missing
        owner.JobTab = MainViewModel.ExecutionTab;
        StartError = null;
        Starting = true;
        try
        {
            // Created on the UI thread, so reports arrive on the UI thread.
            var progress = new Progress<Execution>(Show);
            // The core's file and database work runs off the UI thread; the Sign in dialog comes back to it.
            var execution = await Task.Run(() => owner.Runner.StartAsync(Job.Id,
                connection => Dispatcher.UIThread.InvokeAsync(() => owner.AskPassword(connection)), progress));
            if (execution is not null) Show(execution);
        }
        catch (TargetConnectionException ex)
        {
            StartError = $"Nothing ran: the connection failed. {ex.Message}";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            StartError = $"Nothing ran. {ex.Message}";
        }
        finally
        {
            Starting = false;
        }
    }

    private void Show(Execution execution)
    {
        // A snapshot can arrive after the final result; keep the one with the most progress.
        if (Execution is { } shown && shown.Id == execution.Id && shown.Result is not null && execution.Result is null) return;
        Execution = execution;
        if (Scripts.Count != execution.Scripts.Count || Scripts.Where((s, i) => s.Script.Path != execution.Scripts[i].Path).Any())
        {
            Scripts.Clear();
            for (var i = 0; i < execution.Scripts.Count; i++) Scripts.Add(new ScriptItem(i + 1, execution.Scripts[i]));
        }
        else
            for (var i = 0; i < execution.Scripts.Count; i++) Scripts[i].Script = execution.Scripts[i];
        OnPropertyChanged(nameof(ListStatus));
    }
}

/// <summary>A Script of the shown Execution, with its latest Attempt.</summary>
public sealed partial class ScriptItem(int number, Script script) : ObservableObject
{
    public int Number { get; } = number;
    // Stored with /, shown with the platform separator.
    public string Path { get; } = script.Path.Replace('/', System.IO.Path.DirectorySeparatorChar);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusKey), nameof(Error), nameof(HasError))]
    public partial Script Script { get; set; } = script;

    /// <summary>The status as text. Status styles use it as their tag.</summary>
    public string StatusKey => $"{Script.Status}";
    public string? Error => Script.Error;
    public bool HasError => Script.Error is not null;
}

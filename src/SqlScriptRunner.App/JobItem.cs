using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>A Job in the job list, with its Setup form, the Execution that the Execution tab shows, and its History.</summary>
public sealed partial class JobItem : ObservableObject
{
    private readonly MainViewModel owner;
    private readonly Editor<Job> editor;

    // Shows the newest progress report and the running times. Under 1 s, so the screen updates at least once a second.
    // Made on first Start, so a JobItem built off the UI thread does not tie the dispatcher to that thread.
    private DispatcherTimer? clock;

    // The newest progress report that is not shown yet. The core writes it from its threads; the clock takes it.
    private Execution? latest;

    private int running, queued, succeeded, failed, cancelled;

    public JobItem(Job job, Connection connection, Execution? execution, MainViewModel owner)
    {
        (Job, Connection, this.owner) = (job, connection, owner);
        SetupSettings = new(() => owner.GlobalDefaults, () => SetupConnection?.Overrides ?? Overrides.None, "Job");
        SetupSettings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OverridesForm.Value)) OnPropertyChanged(nameof(SetupSettings));
        };
        editor = new(Draft, SaveDraft, Show);
        FolderMissing = !Directory.Exists(job.Folder);
        current = execution; // before the folder is read, for the New marks
        editor.Load(job); // reads the folder's files
        if (execution is not null) Show(execution);
        LastError = owner.Runner.LastError(job.Id);
    }

    /// <summary>The saved Job. Start and the header use it; the Setup form shows the edits.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Database), nameof(ListTarget), nameof(InSearch), nameof(ValidatePatternNotices))]
    public partial Job Job { get; private set; }

    /// <summary>The saved Job's Connection.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SignInText), nameof(ListTarget), nameof(InSearch), nameof(StartTip))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial Connection Connection { get; private set; }

    /// <summary>True when the job list search is empty or the name, database or Connection contains it, ignoring case.</summary>
    public bool InSearch => owner.JobSearch.Trim() is not { Length: > 0 } search ||
        new[] { Name, Database, Connection.Name }.Any(text => text.Contains(search, StringComparison.OrdinalIgnoreCase));

    internal void SearchChanged() => OnPropertyChanged(nameof(InSearch));

    /// <summary>The error of the last Pass that failed to start or ended with an error. It stays until the user dismisses it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? LastError { get; private set; }

    public bool HasError => LastError is not null;

    [RelayCommand]
    private void DismissError()
    {
        owner.Runner.DismissError(Job.Id);
        LastError = null;
    }

    public string CopyTip => "Add a Job with the saved values of this Job under a new name. The history is not copied.";

    public string DeleteTip => Starting || InProgress
        ? "Unavailable while a Pass is in progress."
        : "Delete this Job and all of its Execution history, after you confirm.";

    [RelayCommand]
    private Task Copy() => owner.CopyAsync(this);

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private Task Delete() => owner.DeleteAsync(this);

    private bool CanDelete() => !Starting && !InProgress;

    /// <summary>Shows why the Job was not deleted, on the Setup tab where Delete is.</summary>
    internal void ShowDeleteError(string reason) => SaveError = reason;

    public string Name => Job.Name;
    public string Database => Job.Database;
    public string SignInText => SignIn(Connection);

    internal static string SignIn(Connection connection) =>
        connection.SignIn == Core.SignIn.Windows ? "Windows sign-in" : $"SQL login {connection.Login}";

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

    /// <summary>The Exclusions on the form: relative paths with '/'. They stay when the pattern changes.</summary>
    [ObservableProperty] public partial IReadOnlyList<string> SetupExclusions { get; private set; } = [];

    partial void OnSetupPatternChanged(string value) => ShowFiles();
    partial void OnSetupIncludeSubfoldersChanged(bool value) => ShowFiles();

    /// <summary>The server and sign-in of the chosen Connection.</summary>
    public string SetupServerText => SetupConnection is { } c ? $"{c.Server}, {SignIn(c)}" : "";

    /// <summary>The Settings pane: the Job's Overrides over its Connection's and the Global defaults.</summary>
    public OverridesForm SetupSettings { get; }

    // A Connection fills in its default database; the user can change it. Its Overrides show under the Job's.
    partial void OnSetupConnectionChanged(Connection? value)
    {
        SetupDatabase = value?.DefaultDatabase ?? "";
        SetupSettings.Refresh();
    }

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
        // Validate is unavailable for the same Connection, folder and file reasons as Start, which notifies StartTip on each change.
        if (e.PropertyName == nameof(StartTip))
        {
            OnPropertyChanged(nameof(ValidateTip));
            ValidateCommand.NotifyCanExecuteChanged();
        }
        if (e.PropertyName?.StartsWith("Setup", StringComparison.Ordinal) != true) return;
        foreach (var name in new[] { nameof(IsDirty), nameof(SaveStateText), nameof(SaveTip), nameof(DiscardTip) }) OnPropertyChanged(name);
        SaveCommand.NotifyCanExecuteChanged();
        DiscardCommand.NotifyCanExecuteChanged();
    }

    // No Connection chosen is ConnectionId 0, so it differs from the saved Job and Save reports it.
    private Job Draft() => Job with
    {
        Name = SetupName.Trim(), ConnectionId = SetupConnection?.Id ?? 0, Database = SetupDatabase.Trim(), Folder = SetupFolder,
        FilePattern = SetupPattern.Trim(), IncludeSubfolders = SetupIncludeSubfolders, Exclusions = SetupExclusions,
        Overrides = SetupSettings.Value,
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
        owner.SortJobs();
        return Job;
    }

    private void Show(Job? job)
    {
        SaveError = null;
        if (job is null) return;
        SetupName = job.Name;
        SetupConnection = owner.Connections.FirstOrDefault(c => c.Id == job.ConnectionId);
        showing = true; // read the folder once, after every field is set
        SetupExclusions = job.Exclusions;
        SetupSettings.Value = job.Overrides;
        (SetupDatabase, SetupFolder, SetupPattern, SetupIncludeSubfolders) = (job.Database, job.Folder, job.FilePattern, job.IncludeSubfolders);
        showing = false;
        ShowFiles();
    }

    private bool showing;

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

    /// <summary>Reads the folder state and the Setup list again: when the Job opens, when the window gets focus and on Refresh.</summary>
    [RelayCommand]
    public void RefreshFolder()
    {
        // shortcut: window focus reads the files of every Job, not only the selected one; limit it if many Jobs make focus slow.
        FolderMissing = !Directory.Exists(Job.Folder);
        ShowFiles();
    }

    // Setup right pane: the files that match the edits, in run order.

    /// <summary>Every file that matches the pattern on the form, Exclusions included.</summary>
    public ObservableCollection<SetupFileItem> SetupFiles { get; } = [];

    /// <summary>The files the chosen filter shows.</summary>
    public IReadOnlyList<SetupFileItem> VisibleSetupFiles => SetupFilter switch
    {
        "New" => SetupFiles.Where(f => f.IsNew).ToList(),
        "Excluded" => SetupFiles.Where(f => f.IsExcluded).ToList(),
        _ => SetupFiles,
    };

    /// <summary>All, New or Excluded.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleSetupFiles), nameof(FilterSetupAll), nameof(FilterSetupNew), nameof(FilterSetupExcluded))]
    public partial string SetupFilter { get; private set; } = "All";

    public bool FilterSetupAll => SetupFilter == "All";
    public bool FilterSetupNew => SetupFilter == "New";
    public bool FilterSetupExcluded => SetupFilter == "Excluded";

    public string SetupCountText => SetupFiles.Count == 0 ? "No files match the pattern"
        : SetupFiles.Count(f => f.IsIncluded) is var n && n == 1 ? "1 Script in run order" : $"{n} Scripts in run order";

    public string AllFilterText => $"All {SetupFiles.Count}";
    public string ExcludedFilterText => $"Excluded {SetupFiles.Count(f => f.IsExcluded)}";
    public string NewFilterText => $"New {SetupFiles.Count(f => f.IsNew)}";

    /// <summary>How the pattern and Include subfolders on the form differ from what the most recent Execution used.</summary>
    public IReadOnlyList<string> SetupPatternNotices => ScriptRunner.PatternNotices(Draft(), current);

    /// <summary>Why the list has no Script to run; else null. The folder not found notice covers a missing folder.</summary>
    [ObservableProperty] public partial string? SetupMessage { get; private set; }

    /// <summary>A pattern names a folder but Include subfolders is off, so that pattern matches nothing.</summary>
    public bool PatternNamesFolder => ScriptRunner.PatternNamesFolderWithoutSubfolders(Draft());

    private bool HasScripts => SetupFiles.Any(f => f.IsIncluded);

    [RelayCommand]
    private void ShowSetupFiles(string filter) => SetupFilter = filter;

    private void ShowFiles()
    {
        if (showing) return;
        // The saved folder, so typing a folder does not read every folder on the way. The pattern and Exclusions are the edits.
        var draft = Draft() with { Folder = Job.Folder };
        SetupFiles.Clear();
        string? error = null;
        try
        {
            if (!FolderMissing)
            {
                var files = ScriptRunner.MatchingFiles(draft);
                var notInLast = ScriptRunner.NewScripts(files, current);
                foreach (var path in files)
                    SetupFiles.Add(new SetupFileItem(path, !draft.Exclusions.Contains(path, StringComparer.OrdinalIgnoreCase), OnIncludedChanged,
                        notInLast.Contains(path)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            error = $"Cannot read the folder. {ex.Message}";
        }
        ShowSummary(error);
    }

    private void OnIncludedChanged(SetupFileItem file)
    {
        var others = SetupExclusions.Where(e => !e.Equals(file.RelativePath, StringComparison.OrdinalIgnoreCase));
        SetupExclusions = file.IsIncluded ? [.. others] : [.. others, file.RelativePath];
        ShowSummary(null);
    }

    private void ShowSummary(string? error)
    {
        SetupMessage = error ?? (FolderMissing || HasScripts ? null
            : SetupFiles.Count == 0 ? $"No file matches the file pattern {SetupPattern.Trim()}. Start is unavailable."
            : "Every matching file is excluded. Start is unavailable.");
        foreach (var name in new[] { nameof(VisibleSetupFiles), nameof(SetupCountText), nameof(AllFilterText), nameof(ExcludedFilterText),
                     nameof(NewFilterText), nameof(SetupPatternNotices), nameof(PatternNamesFolder), nameof(StartTip) })
            OnPropertyChanged(name);
        StartCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// The Execution that the Execution tab shows: the Job's most recent, live while its Pass runs, or a past one opened from History
    /// (see <see cref="IsPast"/>); null before the first.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExecution), nameof(ExecutionTitle), nameof(TargetText), nameof(InProgress),
        nameof(ListStatus), nameof(ListKey), nameof(ListWhen), nameof(StartTip), nameof(DeleteTip), nameof(PassText),
        nameof(SettingsText), nameof(ThreadsTip), nameof(CancelTip), nameof(ForceStopTip), nameof(ResumeTip), nameof(RerunSelectedTip))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(DeleteCommand), nameof(CancelCommand), nameof(ForceStopCommand),
        nameof(ResumeCommand), nameof(RerunSelectedCommand))]
    public partial Execution? Execution { get; private set; }

    /// <summary>
    /// Every Script of the Execution, in run order. Replaced as a whole for a new Execution, so the rows and cells are built in
    /// one pass; 500 single adds block the UI thread for seconds.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleScripts))]
    public partial IReadOnlyList<ScriptItem> Scripts { get; private set; } = [];

    /// <summary>True from Start, Resume or Rerun selected until the Pass ends, including while the password is asked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartTip), nameof(DeleteTip), nameof(ResumeTip), nameof(RerunSelectedTip), nameof(CancelTip),
        nameof(ForceStopTip))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(DeleteCommand), nameof(ResumeCommand), nameof(RerunSelectedCommand),
        nameof(CancelCommand), nameof(ForceStopCommand))]
    public partial bool Starting { get; private set; }

    public bool HasExecution => Execution is not null;
    public string ExecutionTitle => $"Execution {Execution?.Number}";
    public bool InProgress => current is { Result: null };

    /// <summary>The Target as the server reported it when the latest Pass connected.</summary>
    public string TargetText => Execution?.Passes is [.., var pass] ? $"{pass.ServerName}, {pass.DatabaseName}" : "";

    // Job list line.
    public string ListTarget => $"{Database} on {Connection.Name}";

    public string ListStatus => FolderMissing ? "Folder not found" : current switch
    {
        null => "Not executed yet",
        { Result: { } result } => $"{result}",
        { } running => $"Pass {running.Passes.Count}, {ProgressPercentText}",
    };

    public string ListKey => FolderMissing ? "Warning" : KeyOf(current);

    public string ListWhen => current?.Passes is not [var first, ..] ? ""
        : InProgress ? "Now"
        : first.StartedAt.ToLocalTime().Date == DateTime.Today ? first.StartedAt.ToLocalTime().ToString("HH:mm")
        : first.StartedAt.ToLocalTime().ToString("d MMM");

    public string StartTip => Starting || InProgress
        ? "Unavailable while a Pass is in progress."
        : SetupUnavailable ?? "Start a new Execution with the saved values. It runs the Scripts in run order as they are on disk now.";

    /// <summary>Why Validate and Start cannot use the saved Job; else null.</summary>
    private string? SetupUnavailable =>
        Connection.Warning is { } warning ? $"Unavailable: {warning}. Change the Connection to a SQL login."
        : FolderMissing ? "Unavailable: the folder is not found. Change the folder on Setup and save."
        : !HasScripts ? "Unavailable: no Script matches the file pattern. Change the pattern or the Exclusions on Setup."
        : null;

    // Progress band.
    public string ResultText => Execution?.Result is { } result ? $"{result}" : "In progress";
    public string ResultKey => KeyOf(Execution);

    /// <summary>The status style tag of an Execution's result: Never, Running, or the result.</summary>
    internal static string KeyOf(Execution? execution) =>
        execution switch { null => "Never", { Result: { } result } => $"{result}", _ => "Running" };

    /// <summary>Goes up on each progress report, so the Script strip draws again.</summary>
    public int StripVersion { get; private set; }

    public int Running => running;
    public int Queued => queued;
    public int Succeeded => succeeded;
    public int Failed => failed;
    public int Cancelled => cancelled;
    private int Finished => succeeded + failed + cancelled;

    /// <summary>
    /// The stopping notice while a Pass ends after Cancel, Force stop, or a failure with Stop on first failure; else empty.
    /// </summary>
    public string StoppingText =>
        Execution is not { Result: null } execution ? ""
        : StopRequest ?? (execution.Settings.StopOnFailure
            && execution.Scripts.FirstOrDefault(s => s.Status == ScriptStatus.Failed && s.Pass == execution.Passes[^1].Number) is { } failure
                ? $"Stopping because {failure.Path} failed…"
                : "");

    public bool IsStopping => StoppingText.Length > 0;

    /// <summary>The status colour of the stopping notice: Cancelled after Cancel, else Failed.</summary>
    public string StoppingKey => StopRequest == Cancelling ? nameof(ScriptStatus.Cancelled) : nameof(ScriptStatus.Failed);

    public string StoppingTip => StopRequest switch
    {
        Cancelling => "You cancelled the Pass: no new Script starts, running Scripts finish and queued Scripts are Cancelled",
        ForceStopping => "You force stopped the Pass: running Scripts are cancelled on the server and fail, and queued Scripts are Cancelled",
        _ => "Stop on first failure is on: no new Script starts, running Scripts finish and queued Scripts are Cancelled",
    };

    // The stopping notices of a Pass that the user stops.
    public const string Cancelling = "Cancelling…", ForceStopping = "Force stopping…";

    public const string CancelQuestion = "Cancel the Pass? No new Script starts. Running Scripts finish, and queued Scripts are Cancelled.";

    public const string ForceStopQuestion = "Force stop the Pass? Running Scripts are stopped part-way and may be partly applied. " +
        "Their open transactions are rolled back and they are marked Failed. Queued Scripts are Cancelled.";

    /// <summary><see cref="Cancelling"/> or <see cref="ForceStopping"/> after the user stops the Pass in progress; else null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StoppingText), nameof(IsStopping), nameof(StoppingKey), nameof(StoppingTip), nameof(CancelTip),
        nameof(ForceStopTip))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand), nameof(ForceStopCommand))]
    public partial string? StopRequest { get; private set; }

    // Also while the Pass signs in, validates or asks about the same Target: then it stops before it records anything.
    private bool CanCancel() => !IsPast && (Starting || InProgress) && StopRequest is null;

    private bool CanForceStop() => !IsPast && (Starting || InProgress) && StopRequest != ForceStopping;

    public string CancelTip => IsPast ? PastUnavailable
        : !Starting && !InProgress ? "Unavailable: no Pass is in progress."
        : StopRequest is not null ? "Unavailable: the Pass is already stopping."
        : "Stop the Pass after you confirm: no new Script starts, running Scripts finish and queued Scripts are Cancelled.";

    public string ForceStopTip => IsPast ? PastUnavailable
        : !Starting && !InProgress ? "Unavailable: no Pass is in progress."
        : StopRequest == ForceStopping ? "Unavailable: the Pass is already force stopping."
        : "Stop the Pass now, after you confirm: running Scripts are cancelled part-way and fail, and queued Scripts are Cancelled.";

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private async Task Cancel()
    {
        if (!await owner.AskConfirm(CancelQuestion) || !CanCancel()) return;
        StopRequest = Cancelling;
        var stop = passStop;
        await Task.Run(() => stop?.Cancel()); // the core cancels a recorded Pass like Cancel
    }

    [RelayCommand(CanExecute = nameof(CanForceStop))]
    private async Task ForceStop()
    {
        if (!await owner.AskConfirm(ForceStopQuestion) || !CanForceStop()) return;
        await ForceStopNowAsync();
    }

    /// <summary>Stops a Pass that has not recorded its Execution yet, so no Script starts; else force stops it.</summary>
    private async Task ForceStopNowAsync()
    {
        StopRequest = ForceStopping;
        var stop = passStop;
        await Task.Run(() => stop?.Cancel());
        // Read after the stop: a Pass recorded before it has reported its Execution by then, and one recorded after it starts no Script.
        if ((Volatile.Read(ref latest) ?? current) is { Result: null } execution) await Task.Run(() => owner.Runner.ForceStop(execution.Id));
    }

    /// <summary>Force stops the Pass, also one that is still signing in, and completes when it has ended. For closing the app.</summary>
    internal async Task ForceStopForCloseAsync()
    {
        await ForceStopNowAsync();
        if (passTask is { } pass) await ((Task)pass).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>Stops the Validation in progress, if any. For closing the app: a Validation changes nothing, so it stops without a question.</summary>
    internal void StopValidate() => validateStop?.Cancel();

    public double Progress => Scripts.Count == 0 ? 0 : 100.0 * Finished / Scripts.Count;
    public string ProgressPercentText => $"{Progress:0}%";
    public string ProgressText => $"{Finished} of {Scripts.Count} Scripts finished";

    public string PassText => Execution?.Passes is [.., var pass]
        ? $"Pass {pass.Number}: {(pass.Kind == PassKind.RerunSelected ? "Rerun selected" : pass.Kind)}, " +
          $"started {pass.StartedAt.ToLocalTime():HH:mm:ss} by {pass.OsUser} as {pass.ServerLogin}"
        : "";

    public string SettingsText => Execution?.Settings is { } s
        ? $"Recorded at start: {SettingsTab.Summary(s)}" : "";

    public string ThreadsTip => $"Scripts start in run order. With {Execution?.Settings.Threads} threads, a later Script can start before an earlier one finishes.";

    /// <summary>How long the latest Pass has run, or how long it took.</summary>
    public string PassTimeText => Execution?.Passes is [.., var pass] ? ScriptItem.Format(End(Execution) - pass.StartedAt) : "";

    /// <summary>Time from the start of the first Pass to now, or to the end of the latest Pass.</summary>
    public string ExecutionTimeText => Execution?.Passes is [var first, ..] ? ScriptItem.Format(End(Execution) - first.StartedAt) : "";

    // Scripts pane filters.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleScripts), nameof(FilterAll), nameof(FilterRunning), nameof(FilterQueued),
        nameof(FilterSucceeded), nameof(FilterFailed), nameof(FilterCancelled))]
    public partial string ScriptFilter { get; set; } = "All";

    /// <summary>
    /// The Script that the Selected Script pane shows. It stays selected when a filter hides it, for example when a Queued Script
    /// starts.
    /// </summary>
    [ObservableProperty] public partial ScriptItem? SelectedScript { get; set; }

    /// <summary>Every Script selected in the list, with Ctrl or Shift for more than one. Rerun selected runs the Failed and Cancelled ones.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RerunSelectedTip))]
    [NotifyCanExecuteChangedFor(nameof(RerunSelectedCommand))]
    public partial IReadOnlyList<ScriptItem> SelectedScripts { get; set; } = [];

    partial void OnSelectedScriptChanged(ScriptItem? value) => ShowRunningMessages();

    /// <summary>Selects a Script from the Script strip. When the filter hides it, the filter goes back to All.</summary>
    public void SelectScript(ScriptItem script)
    {
        if (!FilterAll && ScriptFilter != $"{script.Script.Status}") ScriptFilter = "All";
        SelectedScript = script;
    }

    /// <summary>Shows the messages so far of the selected Script while it runs.</summary>
    private void ShowRunningMessages()
    {
        if (Execution is { } execution && SelectedScript is { Script.Status: ScriptStatus.Running } script
            && owner.Runner.RunningMessages(execution.Id, script.Script.Path) is { } messages)
            script.Messages = messages;
    }

    public IEnumerable<ScriptItem> VisibleScripts => ScriptFilter == "All" ? Scripts : Scripts.Where(s => $"{s.Script.Status}" == ScriptFilter).ToList();

    public bool FilterAll => ScriptFilter == "All";
    public bool FilterRunning => ScriptFilter == nameof(ScriptStatus.Running);
    public bool FilterQueued => ScriptFilter == nameof(ScriptStatus.Queued);
    public bool FilterSucceeded => ScriptFilter == nameof(ScriptStatus.Succeeded);
    public bool FilterFailed => ScriptFilter == nameof(ScriptStatus.Failed);
    public bool FilterCancelled => ScriptFilter == "Cancelled";

    public string AllText => $"All {Scripts.Count}";
    public string RunningText => $"Running {Running}";
    public string QueuedText => $"Queued {Queued}";
    public string SucceededText => $"Succeeded {Succeeded}";
    public string FailedText => $"Failed {Failed}";
    public string CancelledText => $"Cancelled {Cancelled}";

    [RelayCommand]
    private void ShowScripts(string status) => ScriptFilter = status;

    private bool CanStart() => !Starting && !InProgress && SetupUnavailable is null;

    /// <summary>Asks about unsaved changes first, then opens the Execution tab and starts.</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task Start()
    {
        if (!await owner.ConfirmUnsavedAsync() || !CanStart()) return; // a saved folder can be missing
        await RunPassAsync((askPassword, progress, confirm, stop) => owner.Runner.StartAsync(Job.Id, askPassword, progress, confirm, stop));
    }

    // Resume and Rerun selected: only on the most recent Execution, which is the one shown, after it has Failed or Cancelled Scripts.

    private bool CanRerun() => RerunUnavailable is null;

    private static bool IsRerunnable(Script script) => script.Status is ScriptStatus.Failed or ScriptStatus.Cancelled;

    private string? RerunUnavailable => IsPast ? PastUnavailable
        : Starting || InProgress ? "Unavailable while a Pass is in progress."
        : Execution is null ? "Unavailable: the Job has not been executed yet."
        : !Execution.Scripts.Any(IsRerunnable) ? "Unavailable: no Script of the most recent Execution failed or was cancelled."
        : null;

    public string ResumeTip => RerunUnavailable ??
        "Run the Failed and Cancelled Scripts again in a new Pass, with the script list, Connection, database and settings that this " +
        "Execution recorded. Succeeded Scripts do not run again.";

    private List<string> RerunPaths => SelectedScripts.Where(s => IsRerunnable(s.Script)).Select(s => s.Script.Path).ToList();

    private bool CanRerunSelected() => CanRerun() && RerunPaths.Count > 0;

    public string RerunSelectedTip => RerunUnavailable ?? (RerunPaths.Count is var n && n == 0
        ? "Unavailable: select one or more Failed or Cancelled Scripts. Use Ctrl or Shift to select more than one."
        : $"Run the {n} selected Failed or Cancelled Script{(n == 1 ? "" : "s")} again in a new Pass, with the values that this Execution recorded.");

    /// <summary>Asks about unsaved changes first (US-14), then resumes.</summary>
    [RelayCommand(CanExecute = nameof(CanRerun))]
    private async Task Resume()
    {
        if (!await owner.ConfirmUnsavedAsync() || !CanRerun()) return;
        var id = Execution!.Id;
        await RunPassAsync((askPassword, progress, confirm, stop) => owner.Runner.ResumeAsync(id, askPassword, progress, confirm, stop));
    }

    /// <summary>Asks about unsaved changes first (US-14), then reruns the selected Failed and Cancelled Scripts.</summary>
    [RelayCommand(CanExecute = nameof(CanRerunSelected))]
    private async Task RerunSelected()
    {
        if (!await owner.ConfirmUnsavedAsync() || !CanRerunSelected()) return;
        var (id, paths) = (Execution!.Id, RerunPaths);
        await RunPassAsync((askPassword, progress, confirm, stop) => owner.Runner.RerunSelectedAsync(id, paths, askPassword, progress, confirm, stop));
    }

    // The Pass that runs now, from its start until it ends; else null or completed.
    private Task<Execution?>? passTask;

    // Stops the Pass that runs now: see ScriptRunner.StartAsync. Not disposed: it has no timer, and a stop can come at any moment.
    private CancellationTokenSource? passStop;

    /// <summary>Asks to continue a Pass on the Target of another Job's Active pass.</summary>
    internal static string SameTargetQuestion(string warning) =>
        $"{warning} Scripts of both Jobs can change the database at the same time. Continue this Pass?";

    /// <summary>Opens the Execution tab and runs a Pass, showing its progress.</summary>
    private async Task RunPassAsync(
        Func<Func<Connection, Task<string?>>, IProgress<Execution>, Func<string, Task<bool>>, CancellationToken, Task<Execution?>> run)
    {
        owner.JobTab = MainViewModel.ExecutionTab;
        StopRequest = null;
        latest = null;
        var stop = passStop = new CancellationTokenSource();
        Starting = true;
        clock ??= new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => Refresh());
        clock.Start();
        string? unexpected = null;
        try
        {
            // The core's file and database work runs off the UI thread; the Sign in and same-Target dialogs come back to it.
            passTask = Task.Run(() => run(connection => Dispatcher.UIThread.InvokeAsync(() => owner.AskPassword(connection)), new Latest(this),
                warning => Dispatcher.UIThread.InvokeAsync(() => owner.AskConfirm(SameTargetQuestion(warning))), stop.Token));
            var execution = await passTask;
            latest = null;
            if (execution is not null) Show(execution);
        }
        catch (Exception ex)
        {
            // The core keeps the reason on the Job, also of an unexpected error; the Job header shows it below. Invalid Scripts show on
            // the Validate tab.
            unexpected = ex.Message;
            if (ex is ValidationFailedException failed)
            {
                Show(failed.Validation);
                owner.JobTab = MainViewModel.ValidateTab;
            }
        }
        finally
        {
            clock?.Stop();
            Starting = false;
            LastError = owner.Runner.LastError(Job.Id) ?? unexpected;
            owner.SortJobs(); // a recorded Pass is activity
        }
    }

    /// <summary>Keeps only the newest report, so the UI thread does one update per tick however fast Scripts finish.</summary>
    private sealed class Latest(JobItem job) : IProgress<Execution>
    {
        public void Report(Execution value) => Interlocked.Exchange(ref job.latest, value);
    }

    private void Refresh()
    {
        if (Interlocked.Exchange(ref latest, null) is { } execution) Show(execution);
        var now = DateTimeOffset.UtcNow;
        foreach (var script in Scripts)
            if (script.Script.Status == ScriptStatus.Running) script.Tick(now);
        ShowRunningMessages();
        OnPropertyChanged(nameof(PassTimeText));
        OnPropertyChanged(nameof(ExecutionTimeText));
    }

    /// <summary>Shows the most recent Execution: a progress report, the end of a Pass, or the Execution loaded at start.</summary>
    private void Show(Execution execution)
    {
        // A snapshot can arrive after the final result of its Pass; keep the one with the most progress.
        if (current is { } shown && shown.Id == execution.Id && shown.Result is not null && execution.Result is null
            && shown.Passes.Count == execution.Passes.Count) return;
        var newList = current?.Id != execution.Id;
        current = execution;
        IsPast = false;
        Display(execution);
        if (newList) ShowNewMarks();
    }

    /// <summary>Shows the Execution on the Execution tab: the most recent, or a past one from History.</summary>
    private void Display(Execution execution)
    {
        Execution = execution;
        var latestPass = execution.Passes[^1].Number;
        if (Scripts.Count != execution.Scripts.Count || Scripts.Where((s, i) => s.Script.Path != execution.Scripts[i].Path).Any())
        {
            SelectedScript = null; // a Script of the previous list
            SelectedScripts = [];
            Scripts = execution.Scripts.Select((s, i) => new ScriptItem(i + 1, s, latestPass)).ToList();
        }
        else
            // An unchanged Script is the same instance, so only changed rows update.
            for (var i = 0; i < execution.Scripts.Count; i++)
            {
                Scripts[i].LatestPass = latestPass;
                Scripts[i].Script = execution.Scripts[i];
            }
        OnPropertyChanged(nameof(RerunSelectedTip));
        RerunSelectedCommand.NotifyCanExecuteChanged();
        (running, queued, succeeded, failed, cancelled) = (0, 0, 0, 0, 0);
        foreach (var script in execution.Scripts)
            switch (script.Status)
            {
                case ScriptStatus.Running: running++; break;
                case ScriptStatus.Queued: queued++; break;
                case ScriptStatus.Succeeded: succeeded++; break;
                case ScriptStatus.Failed: failed++; break;
                case ScriptStatus.Cancelled: cancelled++; break;
            }
        StripVersion++;
        foreach (var name in (string[])[nameof(StripVersion), nameof(Running), nameof(Queued), nameof(Succeeded), nameof(Failed), nameof(Cancelled),
            nameof(Progress), nameof(ProgressPercentText), nameof(ProgressText), nameof(ResultText), nameof(ResultKey), nameof(ListStatus),
            nameof(PassTimeText), nameof(ExecutionTimeText), nameof(AllText), nameof(RunningText), nameof(QueuedText),
            nameof(SucceededText), nameof(FailedText), nameof(CancelledText), nameof(StoppingText), nameof(IsStopping), nameof(StoppingKey),
            nameof(SummaryText), nameof(HasSummary)])
            OnPropertyChanged(name);
        if (!FilterAll) OnPropertyChanged(nameof(VisibleScripts));
    }

    /// <summary>Now while the Pass runs; else when the last Script of the latest Pass finished.</summary>
    private static DateTimeOffset End(Execution execution) => execution.Result is null
        ? DateTimeOffset.UtcNow
        : execution.Scripts.Where(s => s.Pass == execution.Passes[^1].Number && s is { StartedAt: not null, Duration: not null })
            .Select(s => s.StartedAt!.Value + s.Duration!.Value)
            .DefaultIfEmpty(execution.Passes[^1].StartedAt).Max();
}

/// <summary>A file in the Setup list: it matches the pattern on the form. Clearing <see cref="IsIncluded"/> makes an Exclusion.</summary>
/// <param name="notInLast">The Job has an Execution and the file is not in its script list.</param>
public sealed partial class SetupFileItem(string relativePath, bool included, Action<SetupFileItem> includedChanged, bool notInLast = false)
    : ObservableObject
{
    /// <summary>The path relative to the Job's folder, with '/'.</summary>
    public string RelativePath { get; } = relativePath;

    public string Path { get; } = relativePath.Replace('/', System.IO.Path.DirectorySeparatorChar);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExcluded), nameof(IsNew))]
    public partial bool IsIncluded { get; set; } = included;

    public bool IsExcluded => !IsIncluded;

    /// <summary>The Job has an Execution and the file is not in its script list.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNew))]
    public partial bool NotInLast { get; set; } = notInLast;

    /// <summary>In the Job's script list now but not in the most recent Execution's (US-2).</summary>
    public bool IsNew => IsIncluded && NotInLast;

    public const string NewTip = "New: this Script was not in the script list of the most recent Execution. The marks clear when the next Execution starts.";

    partial void OnIsIncludedChanged(bool value) => includedChanged(this);
}

/// <summary>A Script of the shown Execution, with its latest Attempt.</summary>
public sealed partial class ScriptItem : ObservableObject
{
    /// <param name="latestPass">The number of the Execution's latest Pass.</param>
    public ScriptItem(int number, Script script, int latestPass = 1)
    {
        Number = number;
        LatestPass = latestPass;
        // Stored with /, shown with the platform separator.
        Path = script.Path.Replace('/', System.IO.Path.DirectorySeparatorChar);
        Script = script;
    }

    public int Number { get; }
    public string Path { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusKey), nameof(StatusLabel), nameof(CellTip), nameof(AttemptsText), nameof(Attempts), nameof(Error),
        nameof(HasError))]
    public partial Script Script { get; set; }

    /// <summary>The number of the Execution's latest Pass. A Script that succeeded in an earlier Pass shows "Succeeded earlier".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusKey), nameof(StatusLabel), nameof(CellTip))]
    public partial int LatestPass { get; set; }

    private bool SucceededEarlier => Script.Status == ScriptStatus.Succeeded && Script.Pass < LatestPass;

    partial void OnScriptChanged(Script value)
    {
        Tick(DateTimeOffset.UtcNow);
        // Empty when an Attempt starts; all of them when it finishes. The Job shows the ones in between.
        Messages = value.Messages;
    }

    /// <summary>The messages of the latest Attempt: so far while it runs, then all of them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessages), nameof(CopyTip))]
    public partial string Messages { get; set; } = "";

    public bool HasMessages => Messages.Length > 0;

    public string CopyTip => HasMessages ? "Copy the messages of this Attempt to the clipboard" : "Unavailable: this Attempt has no messages.";

    /// <summary>The status as text, or Earlier for Succeeded earlier. Status styles use it as their tag.</summary>
    public string StatusKey => SucceededEarlier ? "Earlier" : $"{Script.Status}";
    public string StatusLabel => SucceededEarlier ? "Succeeded earlier" : StatusKey;
    public string CellTip => $"{Number}. {Path}\n{StatusLabel}";

    /// <summary>The Attempts that started, over all Passes. A Queued Attempt has not started yet.</summary>
    public string AttemptsText => $"{Script.EarlierAttempts.Count + (Script.Status == ScriptStatus.Queued ? 0 : 1)}";

    /// <summary>Every Attempt, oldest first, as a pill such as "Pass 1: Cancelled".</summary>
    public IReadOnlyList<AttemptItem> Attempts => [.. Script.EarlierAttempts.Append(Script).Select(a => new AttemptItem(a))];
    public string? Error => Script.Error;
    public bool HasError => Script.Error is not null;

    /// <summary>Elapsed time while running; duration when finished; empty while Queued.</summary>
    [ObservableProperty] public partial string TimeText { get; private set; } = "";

    public void Tick(DateTimeOffset now) => TimeText = Script switch
    {
        { Duration: { } duration } => Format(duration),
        { Status: ScriptStatus.Running, StartedAt: { } started } => Format(now - started),
        _ => "",
    };

    // Hours are not cut at 24, so a long duration shows in full.
    internal static string Format(TimeSpan time)
    {
        if (time < TimeSpan.Zero) time = TimeSpan.Zero;
        return time.TotalHours >= 1 ? $@"{(int)time.TotalHours}:{time:mm\:ss}" : time.ToString(@"m\:ss\.f");
    }
}

/// <summary>One Attempt at a Script as a pill: its Pass and status, with the start, the time and the error as its tooltip.</summary>
public sealed class AttemptItem(Script attempt)
{
    public string Text => $"Pass {attempt.Pass}: {attempt.Status}";
    public string Key => $"{attempt.Status}";

    public string Tip => string.Join("\n", new[]
    {
        attempt.StartedAt is { } started ? $"Started {started.ToLocalTime():HH:mm:ss}" : "Not started",
        attempt.Duration is { } duration ? $"Took {ScriptItem.Format(duration)}" : null,
        attempt.Error,
    }.OfType<string>());
}

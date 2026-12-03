using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>A Job in the job list, with its Setup form, the Execution that the Execution tab shows, and its History.</summary>
public sealed partial class JobItem : SaveBarScreen<Job>, IPassPrompts
{
    private readonly MainViewModel owner;
    private readonly Editor<Job> editor;

    // Shows the newest progress report and the running times. Under 1 s, so the screen updates at least once a second.
    // Made on first Start, so a JobItem built off the UI thread does not tie the dispatcher to that thread.
    private DispatcherTimer? timer;

    public JobItem(Job job, Connection connection, Execution? execution, MainViewModel owner)
    {
        this.owner = owner;
        Shown = new(owner.Clock); // first, as every action reads it
        (Job, Connection) = (job, connection);
        SetupBar.Items = SetupFiles;
        SetupSettings = new(() => owner.GlobalDefaults, () => SetupConnection?.Overrides ?? Overrides.None, OverrideLevel.Job);
        SetupSettings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OverridesForm.Value)) OnPropertyChanged(nameof(SetupSettings));
        };
        editor = new(Draft, SaveDraft, Show);
        FolderMissing = !Directory.Exists(job.Folder);
        if (execution is not null) Shown = Shown.Report(execution).Shown; // before the folder is read, for the New marks
        editor.Load(job); // reads the folder's files
        LastError = owner.Runner.LastError(job.Id);
    }

    /// <summary>The saved Job. Start and the header use it; the Setup form shows the edits.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Database), nameof(ListTarget), nameof(InSearch), nameof(ValidatePatternNotices))]
    public partial Job Job { get; private set; }

    /// <summary>The saved Job's Connection.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SignInText), nameof(ListTarget), nameof(InSearch))]
    public partial Connection Connection { get; private set; }

    partial void OnConnectionChanged(Connection value) => NotifyActions();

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

    [RelayCommand]
    private Task Copy() => owner.CopyAsync(this);

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private Task Delete() => owner.DeleteAsync(this);

    private bool CanDelete() => Actions.Delete is null;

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

    protected override Editor<Job> SaveBarEditor => editor;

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

    /// <summary>Why the last Save did not save; else null.</summary>
    [ObservableProperty] public partial string? SaveError { get; private set; }

    protected override string SaveAction => "Save the changes. Validate and the next Pass use them.";

    // Any edit on the form can change whether there are unsaved changes.
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName?.StartsWith("Setup", StringComparison.Ordinal) == true) ShowSaveState();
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

    [RelayCommand]
    private async Task Browse()
    {
        if (await owner.AskFolder() is { } folder) SetupFolder = folder;
    }

    /// <summary>True when the saved folder was not found the last time it was read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ListStatus), nameof(ListKey))]
    public partial bool FolderMissing { get; private set; }

    partial void OnFolderMissingChanged(bool value) => NotifyActions();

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

    /// <summary>The filters over <see cref="SetupFiles"/>.</summary>
    public FilterBar<SetupFileItem, SetupFilter> SetupBar { get; } = new((file, filter) => filter == SetupFilter.New ? file.IsNew : file.IsExcluded,
        (SetupFilter.All, "Show every file that matches the pattern"),
        (SetupFilter.New, "Show the Scripts that were not in the script list of the most recent Execution"),
        (SetupFilter.Excluded, "Show the files that match the pattern but that this Job must not run"));

    public string SetupCountText => SetupFiles.Count == 0 ? "No files match the pattern"
        : SetupFiles.Count(f => f.IsIncluded) is var n && n == 1 ? "1 Script in run order" : $"{n} Scripts in run order";

    /// <summary>How the pattern and Include subfolders on the form differ from what the most recent Execution used.</summary>
    public IReadOnlyList<string> SetupPatternNotices => ScriptRunner.PatternNotices(Draft(), Shown.Latest);

    /// <summary>Why the list has no Script to run; else null. The folder not found notice covers a missing folder.</summary>
    [ObservableProperty] public partial string? SetupMessage { get; private set; }

    /// <summary>A pattern names a folder but Include subfolders is off, so that pattern matches nothing.</summary>
    public bool PatternNamesFolder => ScriptRunner.PatternNamesFolderWithoutSubfolders(Draft());

    private bool HasScripts => SetupFiles.Any(f => f.IsIncluded);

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
                var notInLast = ScriptRunner.NewScripts(files, Shown.Latest);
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
        SetupBar.Refresh();
        foreach (var name in new[] { nameof(SetupCountText), nameof(SetupPatternNotices), nameof(PatternNamesFolder) }) OnPropertyChanged(name);
        NotifyActions();
    }

    /// <summary>The Execution that the Execution tab shows, the Job's most recent, the progress band and the stop request.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ListStatus), nameof(ListKey))]
    public partial ShownExecution Shown { get; private set; }

    /// <summary>Shows the new value. When the most recent Execution's script list is new, marks the New Scripts again.</summary>
    private void Apply((ShownExecution Shown, bool NewList) next)
    {
        Shown = next.Shown;
        if (next.NewList) ShowNewMarks();
    }

    partial void OnShownChanged(ShownExecution oldValue, ShownExecution newValue)
    {
        if (oldValue is null) return; // the first value, set first in the constructor: nothing to show yet
        if (ReferenceEquals(oldValue.Execution, newValue.Execution))
        {
            // A clock tick changes only the band.
            if (!ReferenceEquals(oldValue.Latest, newValue.Latest) || oldValue.StopRequest != newValue.StopRequest) NotifyActions();
            return;
        }
        Display(newValue.Execution);
        // A new Execution, or a Pass that starts or ends, changes the History.
        if (newValue.Execution is { } value
            && (History.FirstOrDefault(e => e.Execution.Id == value.Id) is not { } item || item.Execution.Result != value.Result))
            LoadHistory();
        NotifyActions();
    }

    /// <summary>
    /// Every Script of the Execution, in run order. Replaced as a whole for a new Execution, so the rows and cells are built in
    /// one pass; 500 single adds block the UI thread for seconds.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<ScriptItem> Scripts { get; private set; } = [];

    partial void OnScriptsChanged(IReadOnlyList<ScriptItem> value) => ScriptBar.Items = value;

    /// <summary>The Pass from Start, Resume or Rerun selected until it ends, including while the password is asked; else null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Starting))]
    internal partial ActivePass? Pass { get; private set; }

    partial void OnPassChanged(ActivePass? value) => NotifyActions();

    /// <summary>True from Start, Resume or Rerun selected until the Pass ends, including while the password is asked.</summary>
    public bool Starting => Pass is not null;

    // Job list line.
    public string ListTarget => $"{Database} on {Connection.Name}";

    public string ListStatus => FolderMissing ? "Folder not found" : Shown.ListStatus;

    public string ListKey => FolderMissing ? "Warning" : Shown.ListKey;

    /// <summary>Which actions are available now, why not, and their tooltips.</summary>
    [ObservableProperty] public partial ActionAvailability Actions { get; private set; } = new();

    /// <summary>An input of <see cref="Actions"/> changed: replaces it, and every button reads its state again.</summary>
    private void NotifyActions()
    {
        Actions = new()
        {
            Latest = Shown.Latest, IsPast = Shown.IsPast, Starting = Starting, StopRequest = Shown.StopRequest, ConnectionWarning = Connection.Warning,
            FolderMissing = FolderMissing, HasScripts = HasScripts, Validating = Validating,
            Selected = SelectedScripts.Select(s => s.Script), // lazy: the selected rows' Scripts change as a Pass runs
            SelectedHistory = SelectedHistory?.Execution, HistoryCount = History.Count,
        };
        foreach (var command in (IRelayCommand[])[StartCommand, DeleteCommand, ValidateCommand, CancelCommand, ForceStopCommand, ResumeCommand,
                     RerunSelectedCommand, OpenExecutionCommand, ExportCsvCommand, DeleteExecutionCommand, DeleteAllExecutionsCommand])
            command.NotifyCanExecuteChanged();
    }

    // The stopping notices of a Pass that the user stops.
    public const string Cancelling = "Cancelling…", ForceStopping = "Force stopping…";

    public static readonly Confirmation CancelQuestion = new("Cancel the Pass? No new Script starts. Running Scripts finish, and queued " +
        "Scripts are Cancelled.", "Cancel the Pass", "Keep running");

    public static readonly Confirmation ForceStopQuestion = new("Force stop the Pass? Running Scripts are stopped part-way and may be partly " +
        "applied. Their open transactions are rolled back and they are marked Failed. Queued Scripts are Cancelled.", "Force stop", "Keep running", Danger: true);

    private bool CanCancel() => Actions.Cancel is null;

    private bool CanForceStop() => Actions.ForceStop is null;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private async Task Cancel()
    {
        if (!await owner.AskConfirm(CancelQuestion) || !CanCancel()) return;
        Shown = Shown with { StopRequest = Cancelling };
        var pass = Pass;
        await Task.Run(() => pass?.Cancel());
    }

    [RelayCommand(CanExecute = nameof(CanForceStop))]
    private async Task ForceStop()
    {
        if (!await owner.AskConfirm(ForceStopQuestion) || !CanForceStop()) return;
        await ForceStopNowAsync();
    }

    /// <summary>Force stops the Pass: see <see cref="ActivePass.ForceStop"/>.</summary>
    private async Task ForceStopNowAsync()
    {
        Shown = Shown with { StopRequest = ForceStopping };
        var pass = Pass;
        await Task.Run(() => pass?.ForceStop());
    }

    /// <summary>Force stops the Pass, also one that is still signing in, and completes when it has ended. For closing the app.</summary>
    internal async Task ForceStopForCloseAsync()
    {
        var pass = Pass;
        await ForceStopNowAsync();
        if (pass is not null) await ((Task)pass.Completion).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>Stops the Validation in progress, if any. For closing the app: a Validation changes nothing, so it stops without a question.</summary>
    internal void StopValidate() => validateStop?.Cancel();

    /// <summary>The Scripts pane filters over <see cref="Scripts"/>.</summary>
    public FilterBar<ScriptItem, ScriptFilter> ScriptBar { get; } = new((script, filter) => script.Script.Status == (ScriptStatus)filter,
        (ScriptFilter.All, "Show every Script in run order"),
        (ScriptFilter.Running, "Show only Running Scripts"),
        (ScriptFilter.Queued, "Show only Queued Scripts"),
        (ScriptFilter.Succeeded, "Show only Succeeded Scripts"),
        (ScriptFilter.Failed, "Show only Failed Scripts"),
        (ScriptFilter.Cancelled, "Show only Cancelled Scripts"));

    /// <summary>
    /// The Script that the Selected Script pane shows. It stays selected when a filter hides it, for example when a Queued Script
    /// starts.
    /// </summary>
    [ObservableProperty] public partial ScriptItem? SelectedScript { get; set; }

    /// <summary>Every Script selected in the list, with Ctrl or Shift for more than one. Rerun selected runs the Failed and Cancelled ones.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ScriptItem> SelectedScripts { get; set; } = [];

    partial void OnSelectedScriptsChanged(IReadOnlyList<ScriptItem> value) => NotifyActions();

    partial void OnSelectedScriptChanged(ScriptItem? value) => ShowRunningMessages();

    /// <summary>Selects a Script from the Script strip. When the filter hides it, the filter goes back to All.</summary>
    public void SelectScript(ScriptItem script)
    {
        if (!ScriptBar.Shows(script)) ScriptBar.Value = ScriptFilter.All;
        SelectedScript = script;
    }

    /// <summary>Shows the messages so far of the selected Script while it runs.</summary>
    private void ShowRunningMessages()
    {
        if (SelectedScript is { Script.Status: ScriptStatus.Running } script && Pass?.Messages(script.Script.Path) is { } messages)
            script.Messages = messages;
    }

    private bool CanStart() => Actions.Start is null;

    /// <summary>Asks about unsaved changes first, then opens the Execution tab and starts.</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task Start()
    {
        if (!await owner.ConfirmUnsavedAsync() || !CanStart()) return; // a saved folder can be missing
        await RunPassAsync(() => owner.Runner.Start(Job.Id, this));
    }

    private bool CanRerun() => Actions.Resume is null;

    private bool CanRerunSelected() => Actions.RerunSelected is null;

    /// <summary>Asks about unsaved changes first (US-14), then resumes.</summary>
    [RelayCommand(CanExecute = nameof(CanRerun))]
    private async Task Resume()
    {
        if (!await owner.ConfirmUnsavedAsync() || !CanRerun()) return;
        var id = Shown.Execution!.Id;
        await RunPassAsync(() => owner.Runner.Resume(id, this));
    }

    /// <summary>Asks about unsaved changes first (US-14), then reruns the selected Failed and Cancelled Scripts.</summary>
    [RelayCommand(CanExecute = nameof(CanRerunSelected))]
    private async Task RerunSelected()
    {
        if (!await owner.ConfirmUnsavedAsync() || !CanRerunSelected()) return;
        var (id, paths) = (Shown.Execution!.Id, Actions.RerunPaths);
        await RunPassAsync(() => owner.Runner.RerunSelected(id, paths, this));
    }

    /// <summary>Asks to continue a Pass on the Target of another Job's Active pass.</summary>
    internal static Confirmation SameTargetQuestion(string warning) =>
        new($"{warning} Scripts of both Jobs can change the database at the same time. Continue this Pass?", "Continue this Pass", "Keep waiting");

    // The core calls the prompts from its threads; the Sign in and same-Target dialogs come back to the UI thread.
    Task<string?> IPassPrompts.AskPassword(Connection connection) => Dispatcher.UIThread.InvokeAsync(() => owner.AskPassword(connection));

    Task<bool> IPassPrompts.ConfirmSameTarget(string warning) => Dispatcher.UIThread.InvokeAsync(() => owner.AskConfirm(SameTargetQuestion(warning)));

    /// <summary>Opens the Execution tab and runs a Pass, showing its progress. The core runs it off the UI thread.</summary>
    private async Task RunPassAsync(Func<ActivePass> start)
    {
        owner.JobTab = MainViewModel.ExecutionTab;
        Shown = Shown with { StopRequest = null };
        var pass = Pass = start();
        timer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => Refresh());
        timer.Start();
        try
        {
            if (await pass.Completion is { } execution) Apply(Shown.Report(execution));
        }
        catch (Exception ex)
        {
            // The core keeps the reason on the Job, also of an unexpected error; the Job header shows it below. Invalid Scripts show on
            // the Validate tab.
            if (ex is ValidationFailedException failed)
            {
                Show(failed.Validation);
                owner.JobTab = MainViewModel.ValidateTab;
            }
        }
        finally
        {
            timer?.Stop();
            Pass = null;
            LastError = pass.Error;
            owner.SortJobs(); // a recorded Pass is activity
        }
    }

    private void Refresh()
    {
        // The newest report once a tick, however fast Scripts finish, and one change for the report and the running times.
        var (shown, newList) = Pass?.Execution is { } report ? Shown.Report(report) : (Shown, false);
        Apply((shown.Tick(), newList));
        foreach (var script in Scripts)
            if (script.Script.Status == ScriptStatus.Running) script.Tick(Shown.Now);
        ShowRunningMessages();
    }

    /// <summary>Shows the Scripts of the Execution on show. An unchanged Script is the same instance, so only changed rows update.</summary>
    private void Display(Execution? execution)
    {
        var scripts = execution?.Scripts ?? [];
        var latestPass = execution?.LatestPass.Number ?? 0;
        if (Scripts.Count != scripts.Count || Scripts.Where((s, i) => s.Script.Path != scripts[i].Path).Any())
        {
            SelectedScript = null; // a Script of the previous list
            SelectedScripts = [];
            Scripts = scripts.Select((s, i) => new ScriptItem(i + 1, s, latestPass, owner.Clock)).ToList();
        }
        else
            for (var i = 0; i < scripts.Count; i++)
            {
                Scripts[i].LatestPass = latestPass;
                Scripts[i].Script = scripts[i];
            }
        ScriptBar.Refresh();
    }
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
    private readonly TimeProvider clock;

    /// <param name="latestPass">The number of the Execution's latest Pass.</param>
    /// <param name="clock">For the time of a running Script.</param>
    public ScriptItem(int number, Script script, int latestPass, TimeProvider clock)
    {
        this.clock = clock;
        Number = number;
        LatestPass = latestPass;
        // Stored with /, shown with the platform separator.
        Path = script.Path.Replace('/', System.IO.Path.DirectorySeparatorChar);
        Script = script;
    }

    public int Number { get; }
    public string Path { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusKey), nameof(StatusLabel), nameof(StatusTip), nameof(CellTip), nameof(AttemptsText), nameof(Attempts), nameof(Error),
        nameof(HasError))]
    public partial Script Script { get; set; }

    /// <summary>The number of the Execution's latest Pass. A Script that succeeded in an earlier Pass shows "Succeeded earlier".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusKey), nameof(StatusLabel), nameof(StatusTip), nameof(CellTip))]
    public partial int LatestPass { get; set; }

    private bool SucceededEarlier => Script.Status == ScriptStatus.Succeeded && Script.Pass < LatestPass;

    partial void OnScriptChanged(Script value)
    {
        Tick(clock.GetUtcNow());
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
    public string StatusTip => SucceededEarlier ? $"Succeeded in Pass {Script.Pass}. It did not run in this Pass." : Script.Error ?? "The status of the latest Attempt";
    public string CellTip => $"{Number}. {Path}\n{StatusLabel}";

    /// <summary>The Attempts that started, over all Passes. A Queued Attempt has not started yet.</summary>
    public string AttemptsText => $"{Script.EarlierAttempts.Count + (Script.Status == ScriptStatus.Queued ? 0 : 1)}";

    /// <summary>Every Attempt, oldest first, as a pill such as "Pass 1: Cancelled".</summary>
    public IReadOnlyList<AttemptItem> Attempts => [.. Script.EarlierAttempts.Append(Script).Select(a => new AttemptItem(a, clock))];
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

    // HH:MM:SS with the part of a second cut off; hours are not cut at 24, so a long duration shows in full.
    internal static string Format(TimeSpan time)
    {
        if (time < TimeSpan.Zero) time = TimeSpan.Zero;
        return $@"{(int)time.TotalHours:00}:{time:mm\:ss}";
    }
}

/// <summary>One Attempt at a Script as a pill: its Pass and status, with the start, the time and the error as its tooltip.</summary>
public sealed class AttemptItem(Script attempt, TimeProvider clock)
{
    public string Text => $"Pass {attempt.Pass}: {attempt.Status}";
    public string Key => $"{attempt.Status}";

    public string Tip => string.Join("\n", new[]
    {
        attempt.StartedAt is { } started ? $"Started {clock.Local(started):HH:mm:ss}" : "Not started",
        attempt.Duration is { } duration ? $"Took {ScriptItem.Format(duration)}" : null,
        attempt.Error,
    }.OfType<string>());
}

internal static class Clocks
{
    /// <summary>The time in the clock's local time zone.</summary>
    public static DateTimeOffset Local(this TimeProvider clock, DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, clock.LocalTimeZone);
}

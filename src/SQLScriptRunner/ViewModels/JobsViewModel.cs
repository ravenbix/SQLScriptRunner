using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SQLScriptRunner.Engine;

namespace SQLScriptRunner.ViewModels;

/// <summary>
/// The Jobs view: the left list, the band, the Run view and the Job editor (a page in place of the Run view).
/// The editor changes the Workspace only with Save. The events of the Run engine come to the UI thread here.
/// </summary>
public partial class JobsViewModel : ViewModelBase
{
    private static readonly Job Defaults = new(0, "", "", 0);

    private readonly Workspace _workspace;
    private readonly MainViewModel _main;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    // The last result of Validate of each Job, by Job ID. It lives for this app session only: it is not in the Workspace.
    private readonly Dictionary<long, ValidateViewModel> _validated = [];
    private Job? _beforeNew;
    // An older Run of the selected Job in the Run view, or null. In memory only.
    private JobRow? _older;
    private bool _listing;
    private bool _raising;

    public JobsViewModel(Workspace workspace, MainViewModel main)
    {
        _workspace = workspace;
        _main = main;
        ConnectionOptions = main.InWorkspace(w => w.Connections());
        Reload(select: null);

        // The engine raises its events on worker threads.
        main.Engine!.RunStateChanged += change => Dispatcher.UIThread.Post(() => OnRunStateChanged(change));
        main.Engine.ScriptStateChanged += change => Dispatcher.UIThread.Post(() => OnScriptStateChanged(change));
        _clock.Tick += (_, _) =>
        {
            foreach (var row in Rows)
            {
                if (row.IsActive)
                    row.Tick(Now());
            }
        };
    }

    /// <summary>The local phase of Validate. A test can replace it.</summary>
    public Func<Job, Action<int, int>, CancellationToken, IReadOnlyList<string>?, ValidateReport> LocalPhase { get; set; } = Validate.Local;

    /// <summary>The Executor of the server phase of Validate, for a Connection and its password. A test can replace it.</summary>
    public Func<Connection, string?, IExecutor> Executor { get; set; } = (connection, password) =>
        new SqlClientExecutor(_ => SqlSignIn.ConnectionString(connection, password, OperatingSystem.IsWindows()));

    public IReadOnlyList<string> Encodings => ScriptFileReader.FallbackEncodings;

    /// <summary>The Jobs of the Workspace, as they are saved.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Job> Items { get; private set; } = [];

    /// <summary>The rows of the left list: one for each Job of <see cref="Items"/>, with its Run.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<JobRow> Rows { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<Connection> ConnectionOptions { get; private set; }

    /// <summary>The Job of the Run view, of the editor and of the band. Null for a new Job and for an empty list.</summary>
    [ObservableProperty]
    public partial Job? Selected { get; set; }

    /// <summary>The editor holds a Job that is not in the Workspace.</summary>
    [ObservableProperty]
    public partial bool IsNew { get; private set; }

    /// <summary>The Job editor shows in place of the Run view.</summary>
    [ObservableProperty]
    public partial bool IsEditorOpen { get; private set; }

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial string ScriptFolder { get; set; } = "";

    [ObservableProperty]
    public partial Connection? Connection { get; set; }

    /// <summary>Empty uses the Connection default.</summary>
    [ObservableProperty]
    public partial string Parallelism { get; set; } = "";

    [ObservableProperty]
    public partial bool FolderByFolder { get; set; }

    [ObservableProperty]
    public partial bool ContinueOnFailure { get; set; }

    [ObservableProperty]
    public partial string DeadlockRetryCount { get; set; } = "";

    /// <summary>Minutes for each Script. Empty is no time limit.</summary>
    [ObservableProperty]
    public partial string TimeLimit { get; set; } = "";

    [ObservableProperty]
    public partial string FileSizeLimit { get; set; } = "";

    [ObservableProperty]
    public partial string? FallbackEncoding { get; set; }

    public bool IsEditing => Selected is not null || IsNew;

    public bool IsRunViewOpen => Selected is not null && !IsEditorOpen;

    public bool IsDirty => IsNew || (IsEditorOpen && Selected is not null && Form != Selected);

    /// <summary>The Run in view: the row of the selected Job, or an older Run of it. A set from the Run selector shows that Run.</summary>
    public JobRow? SelectedRow
    {
        get => _older ?? LatestRow;
        set
        {
            if (value is null || value == SelectedRow)
                return;
            if (value != LatestRow && value is { Scripts: null, RunId: { } runId })
                value.LoadScripts(_main.InWorkspace(w => w.RunScripts(runId)));
            _older = value == LatestRow ? null : value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// The selection of the Run selector: <see cref="SelectedRow"/>, or null while <see cref="RunList"/> changes. The selector clears
    /// its selection when its list changes, and a binding gives a value again only when it is a different value.
    /// </summary>
    public JobRow? RunSelectorItem
    {
        get => _listing ? null : SelectedRow;
        set => SelectedRow = value;
    }

    /// <summary>The row of the selected Job in the left list: its Active Run or its Latest Run.</summary>
    private JobRow? LatestRow => Rows.FirstOrDefault(row => row.Job.Id == Selected?.Id);

    /// <summary>The Runs of the selected Job, newest first, for the Run selector. The first is <see cref="LatestRow"/>.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<JobRow> RunList { get; private set; } = [];

    /// <summary>An older Run is in view: it is view-only.</summary>
    public bool IsOlderRun => _older is not null;

    /// <summary>The tooltip of the commands that an older Run disables, or null.</summary>
    public string? OlderTip => IsOlderRun ? "Only the latest Run of a Job can change. Select Go to newest." : null;

    /// <summary>Resume and Rerun failed only show for an Unfinished Latest Run. On an older Run they show disabled.</summary>
    public bool ShowsResume => IsOlderRun || LatestRow is { IsUnfinished: true };

    public bool HasRuns => SelectedRow?.HasRuns == true;

    /// <summary>A row has the unseen dot. The Jobs entry of the top bar shows it while the Jobs view is not open.</summary>
    public bool HasUnseen => Rows.Any(row => row.IsUnseen);

    /// <summary>The selected Job has an Active Run: the Job is read-only (section 7 of the spec).</summary>
    public bool HasActiveRun => LatestRow?.IsActive == true;

    public string? ReadOnlyLine => HasActiveRun ? "Read-only: this Job has an Active Run" : null;

    public string DeleteTip => ReadOnlyLine ?? "Delete this Job and all its Runs";

    public string RunTip => OlderTip ?? (HasActiveRun ? "This Job has an Active Run" : "Start a new Run of this Job");

    /// <summary>The settings of the selected Job, as it is saved: order, parallelism, failure mode.</summary>
    public string SettingsLine => Selected is { } job
        ? string.Create(CultureInfo.CurrentCulture, $"{OrderText(job)} · Parallelism {ParallelismOf(job)} · {FailureModeText(job)}")
        : "";

    public static string OrderText(Job job) => job.FolderByFolder ? "Folder by folder" : "All in parallel";

    public static string FailureModeText(Job job) =>
        job.FailureMode == FailureMode.Continue ? "Continue and collect failures" : "Stop on first failure";

    // The cascade: the Job, then the Connection, then the Workspace setting.
    private int ParallelismOf(Job job) =>
        job.Parallelism ?? ConnectionOptions.FirstOrDefault(c => c.Id == job.ConnectionId)?.DefaultParallelism ?? _workspace.DefaultParallelism;

    public string ParallelismHelp => Connection is null
        ? ""
        : string.Create(CultureInfo.CurrentCulture, $"Connection default: {Connection.DefaultParallelism ?? _workspace.DefaultParallelism}");

    // shortcut: an ordinal compare of the full paths, so a different spelling of the same folder gets no warning.
    public string? DuplicateLine =>
        Connection is not null && FormFolder.Length > 0
        && Items.FirstOrDefault(j => j.Id != Selected?.Id && j.ConnectionId == Connection.Id && j.ScriptFolder == FormFolder) is { } other
            ? $"Duplicate Job: \"{other.Name}\" has the same script folder and Connection."
            : null;

    /// <summary>The Connection of the selected Job, as it is saved. The band shows it.</summary>
    public Connection? BandConnection => ConnectionOptions.FirstOrDefault(c => c.Id == Selected?.ConnectionId);

    public string BandAuthentication => ConnectionsViewModel.AuthenticationText(BandConnection);

    public string BandLogin => ConnectionsViewModel.LoginText(BandConnection);

    /// <summary>The status line of the last Validate of the selected Job in this app session, or null.</summary>
    public string? ValidateStatus => Selected is null ? null : _validated.GetValueOrDefault(Selected.Id)?.StatusLine;

    public string ValidateTip => OlderTip ?? (HasActiveRun ? "This Job has an Active Run" : "Check all Scripts of this Job. Executes nothing.");

    private string FormFolder => string.IsNullOrWhiteSpace(ScriptFolder) ? "" : _workspace.ScriptFolderPath(ScriptFolder.Trim());

    // Null: a value is not valid.
    private Job? Form
    {
        get
        {
            if (Connection is null || FallbackEncoding is null
                || !IsWholeNumber(Parallelism, 1, optional: true, out var parallelism)
                || !IsWholeNumber(DeadlockRetryCount, 0, optional: false, out var retries)
                || !IsWholeNumber(TimeLimit, 1, optional: true, out var timeLimit)
                || !IsWholeNumber(FileSizeLimit, 1, optional: false, out var fileSizeLimit))
            {
                return null;
            }

            return new(
                Selected?.Id ?? 0, Name.Trim(), FormFolder, Connection.Id, parallelism, FolderByFolder,
                ContinueOnFailure ? FailureMode.Continue : FailureMode.Stop, retries!.Value, timeLimit, fileSizeLimit!.Value,
                FallbackEncoding);
        }
    }

    /// <summary>Shows the Run view of the Job with the ID. Not while the editor has changes.</summary>
    public void Show(long jobId)
    {
        if (!IsDirty && Items.FirstOrDefault(j => j.Id == jobId) is { } job)
        {
            Selected = job;
            IsEditorOpen = false;
            GoToNewest();
        }
    }

    /// <summary>Reads the Connections again. The editor keeps its changes.</summary>
    public void ConnectionsChanged()
    {
        var id = Connection?.Id;
        ConnectionOptions = _main.InWorkspace(w => w.Connections());
        Connection = ConnectionOptions.FirstOrDefault(c => c.Id == id);
        foreach (var row in Rows)
            row.Update(row.Job, HasDisplayWarning(row.Job));
    }

    private bool HasDisplayWarning(Job job) => ConnectionOptions.Any(c => c.Id == job.ConnectionId && c.DisplayWarning);

    [RelayCommand(CanExecute = nameof(CanLeave))]
    private void New()
    {
        _beforeNew = Selected;
        Selected = null;
        Load(null);
        IsNew = true;
        IsEditorOpen = true;
    }

    private bool CanLeave() => !IsDirty;

    [RelayCommand(CanExecute = nameof(IsRunViewOpen))]
    private void Edit() => IsEditorOpen = true;

    [RelayCommand(CanExecute = nameof(CanValidate))]
    private void OpenValidate()
    {
        var validate = NewValidate(Selected!, BandConnection);
        _main.Dialog = validate;
        validate.CheckCommand.Execute(null);
    }

    /// <summary>The Validate panel of the full script folder. Its result is the status line of the Job.</summary>
    private ValidateViewModel NewValidate(Job job, Connection? connection) =>
        new(job, connection, _main, LocalPhase, Executor, completed: result =>
        {
            _validated[job.Id] = result;
            OnPropertyChanged(nameof(ValidateStatus));
        });

    private bool CanValidate() => IsRunViewOpen && !HasActiveRun && !IsOlderRun;

    [RelayCommand]
    private void ShowValidateResult() => _main.Dialog = _validated.GetValueOrDefault(Selected?.Id ?? 0);

    [RelayCommand(CanExecute = nameof(CanLeave))]
    private void Back() => IsEditorOpen = false;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        try
        {
            var form = Form!;
            var id = _main.InWorkspace(w => w.SaveJob(form));
            _validated.Remove(id); // the result was for the settings before this change
            Reload(id);
        }
        catch (Exception e)
        {
            // The editor keeps the changes.
            _main.Dialog = new MessageDialog("The Job was not saved", e.Message, [_main.Button("Close", isCancel: true)]);
        }
    }

    private bool CanSave() => IsDirty && !HasActiveRun && Form is { Name.Length: > 0, ScriptFolder.Length: > 0 };

    [RelayCommand(CanExecute = nameof(IsDirty))]
    private void Discard()
    {
        if (IsNew)
        {
            IsNew = false;
            IsEditorOpen = false;
            Selected = _beforeNew;
        }

        Load(Selected);
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void Delete()
    {
        var job = Selected!;
        _main.Dialog = new MessageDialog(
            "Delete this Job?",
            $"The Job \"{job.Name}\" and all its Runs go from the Workspace.",
            [
                _main.Button("Cancel", isCancel: true),
                _main.Button("Delete", isDanger: true, action: () =>
                {
                    try
                    {
                        _main.InWorkspace(w => w.DeleteJob(job.Id));
                        _validated.Remove(job.Id);
                    }
                    catch (Exception e)
                    {
                        _main.Dialog = new MessageDialog("The Job was not deleted", e.Message, [_main.Button("Close", isCancel: true)]);
                    }

                    IsEditorOpen = false;
                    Reload(select: null);
                }),
            ]);
    }

    private bool CanDelete() => Selected is not null && !HasActiveRun;

    /// <summary>Opens the pre-run summary. Start Run in it starts the Run.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private void Run()
    {
        var job = Selected!;
        var unfinished = LatestRow is { IsUnfinished: true } row
            ? $"The Run from {row.StartTime} is Unfinished. After this start you cannot Resume it."
            : null;
        _main.Dialog = new PreRunViewModel(
            _main, job, BandConnection!, ParallelismOf(job), DuplicateLine, password => StartRunAsync(job, password),
            NewValidate(job, BandConnection), unfinishedLine: unfinished);
    }

    private bool CanRun() => IsRunViewOpen && !HasActiveRun && !IsOlderRun && BandConnection is not null;

    [RelayCommand(CanExecute = nameof(CanResume))]
    private void Resume() => OpenContinue(failedOnly: false);

    private bool CanResume() => IsRunViewOpen && !IsOlderRun && SelectedRow is { IsUnfinished: true } row && row.Pending + row.FailedOrInterrupted > 0;

    [RelayCommand(CanExecute = nameof(CanRerunFailed))]
    private void RerunFailed() => OpenContinue(failedOnly: true);

    private bool CanRerunFailed() => IsRunViewOpen && !IsOlderRun && SelectedRow is { IsUnfinished: true, FailedOrInterrupted: > 0 };

    /// <summary>The pre-run summary of a Resume or a rerun-failed-only of the Latest Run. The target comes from the Run.</summary>
    private void OpenContinue(bool failedOnly)
    {
        var row = SelectedRow!;
        var runId = row.RunId!.Value;
        var (snapshot, scripts) = _main.InWorkspace(w => (w.Snapshot(runId), w.RunScripts(runId)));
        if (ConnectionOptions.FirstOrDefault(c => c.Id == snapshot.Target.ConnectionId) is not { } connection)
        {
            _main.Dialog = new MessageDialog(
                "The Run cannot continue", "The Connection of this Run was deleted.", [_main.Button("Close", isCancel: true)]);
            return;
        }

        // The Job of this start: Folder-by-folder mode, the script folder and the Connection come from the Run.
        // shortcut: when the Job now uses a different Connection, the end of the Run does not forget the sign-in of the
        // Connection of the Run; it stays in memory until the Workspace closes.
        var job = row.Job with
        {
            FolderByFolder = snapshot.FolderByFolder, ScriptFolder = snapshot.ScriptFolder, ConnectionId = connection.Id,
        };
        string[] toRun =
        [
            .. scripts.Where(script =>
                    script.State is ScriptState.Failed or ScriptState.Interrupted || (!failedOnly && script.State == ScriptState.Pending))
                .Select(script => script.Path),
        ];
        var target = connection with { Server = snapshot.Target.Server, Database = snapshot.Target.Database };
        // Validate only the Scripts that will run. The result is not the status line: that is for the full script folder.
        void OpenSummary() => _main.Dialog = new PreRunViewModel(
            _main, job, target, job.Parallelism ?? connection.DefaultParallelism ?? _workspace.DefaultParallelism, DuplicateLine,
            password => StartRunAsync(job, password, engine => engine.ResumeAsync(runId, failedOnly)),
            new ValidateViewModel(job, target, _main, LocalPhase, Executor, completed: _ => { }, toRun),
            failedOnly ? "Rerun failed Scripts only" : $"Resume the Run from {row.StartTime}",
            resume: ([.. scripts.Select(script => script.Path)], toRun.Length));

        // Cross-machine Resume (section 11.10 of the spec): ask each time. The Resume records this machine in the Run.
        var here = Environment.MachineName;
        if (snapshot.MachineName == here)
        {
            OpenSummary();
            return;
        }

        var other = snapshot.MachineName;
        _main.Dialog = new MessageDialog(
            "This Run last ran on a different computer",
            $"This Run last ran on {other}. This computer is {here}. Make sure that SQL Script Runner does not still run this Run "
            + $"on {other}. Scripts that were running there are now Interrupted and will start again from their first Batch.",
            [_main.Button("Cancel", isCancel: true), _main.Button("Resume", OpenSummary)]);
    }

    /// <summary>
    /// Starts a new Run of the Job, or the <paramref name="start"/> of a Resume. The sign-in of the Connection of the Job
    /// works with the password.
    /// </summary>
    public async Task StartRunAsync(Job job, string? password, Func<RunEngine, Task>? start = null)
    {
        var row = Rows.First(r => r.Job.Id == job.Id);
        if (row.IsActive)
            return;

        // Active from this click, so that no second start and no change of the Job comes in between.
        row.SetActive(true);
        _validated.Remove(job.Id); // the Run can change what Validate found (section 12.8 of the spec)
        RunsChanged();
        _main.KeepSignIn(ConnectionOptions.First(c => c.Id == job.ConnectionId), password);
        try
        {
            await (start is null ? _main.Engine!.StartRunAsync(job.Id) : start(_main.Engine!));
        }
        catch (Exception e)
        {
            row.SetActive(false);
            ForgetSignIn(job.ConnectionId);
            RunsChanged();
            _main.Dialog = new MessageDialog("The Run did not start", e.Message, [_main.Button("Close", isCancel: true)]);
        }
    }

    private void OnRunStateChanged(RunStateChange change)
    {
        // An event can come after the close of the Workspace.
        if (_main.Jobs != this || Rows.FirstOrDefault(r => r.Job.Id == change.JobId) is not { } row)
            return;

        if (change.State == RunState.Running)
        {
            // This event comes before the first Script event of the Run, so the stored states are the states at this start.
            row.Start(change.RunId, _main.InWorkspace(w => w.RunScripts(change.RunId)), Now());
            _clock.Start();
            if (row == LatestRow)
            {
                _older = null; // the view goes to the Active Run (section 12.6 of the spec)
                ListRuns();
            }
        }
        else if (change.State == RunState.Stopping)
        {
            row.SetStopping();
        }
        else
        {
            // The stored state is the result: it also has the times of the engine.
            var (run, scripts) = _main.InWorkspace(w => (w.LatestRuns(change.JobId).FirstOrDefault(), w.RunScripts(change.RunId)));
            row.Load(run, scripts);
            ForgetSignIn(row.Job.ConnectionId);
            _main.Sound.Play();
            // No dialog and no change of the selection (section 12.11 of the spec): only a dot when it is not in view.
            row.IsUnseen = !InView(row);
            if (!Rows.Any(r => r.IsActive))
                _clock.Stop();
        }

        RunsChanged();
    }

    /// <summary>Stop: the Scripts in flight finish, and nothing new starts.</summary>
    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop() => _main.Engine!.Stop(SelectedRow!.RunId!.Value);

    private bool CanStop() => IsRunViewOpen && SelectedRow is { IsRunning: true, IsStopping: false };

    /// <summary>Force stop of the Active Run, after a confirmation.</summary>
    [RelayCommand(CanExecute = nameof(CanForceStop))]
    private void ForceStop()
    {
        var row = SelectedRow!;
        _main.Dialog = new MessageDialog(
            "Force stop this Run?",
            "The connection of each Script in flight closes, and the Script becomes Interrupted. Nothing new starts.",
            [
                _main.Button("Cancel", isCancel: true),
                _main.Button("Force stop", isDanger: true, action: () =>
                {
                    if (!row.IsActive)
                        return; // the Run ended while the dialog showed
                    row.SetForceStopped();
                    _main.Engine!.ForceStop(row.RunId!.Value);
                }),
            ]);
    }

    private bool CanForceStop() => IsRunViewOpen && SelectedRow is { IsRunning: true };

    private void OnScriptStateChanged(ScriptStateChange change) =>
        Rows.FirstOrDefault(row => row.IsActive && row.RunId == change.RunId)?.Apply(change, Now());

    private void ForgetSignIn(long connectionId)
    {
        if (!Rows.Any(row => row.IsActive && row.Job.ConnectionId == connectionId))
            _main.ForgetSignIn(connectionId);
    }

    /// <summary>A Run started or ended: the commands and the read-only lines of the two views can change.</summary>
    private void RunsChanged()
    {
        OnPropertyChanged(nameof(HasActiveRun));
        _main.Connections?.RunsChanged();
    }

    /// <summary>The Run view of the Job is on the screen.</summary>
    private bool InView(JobRow row) => _main.IsJobsViewOpen && IsRunViewOpen && SelectedRow == row;

    /// <summary>The view on the screen changed: the Run in view loses its dot.</summary>
    internal void Seen()
    {
        if (SelectedRow is { IsUnseen: true } row && InView(row))
            row.IsUnseen = false;
        OnPropertyChanged(nameof(HasUnseen));
    }

    partial void OnIsEditorOpenChanged(bool value) => Seen();

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [RelayCommand(CanExecute = nameof(CanGoToConnection))]
    private void GoToConnection() => _main.ShowConnection(BandConnection!.Id);

    private bool CanGoToConnection() => BandConnection is not null;

    /// <summary>"Go to newest", or the user selects the Job again: the Run view shows the Active Run or the Latest Run.</summary>
    [RelayCommand]
    public void GoToNewest()
    {
        _older = null;
        OnPropertyChanged(nameof(SelectedRow));
    }

    // Each row of the list is a JobRow: the Latest Run is the row of the left list, so that it stays live during a Run.
    private void ListRuns()
    {
        var latest = LatestRow;
        _listing = true;
        RunList = latest is { HasRuns: true }
            ?
            [
                .. _main.InWorkspace(w => w.Runs(latest.Job.Id)).Select(run =>
                {
                    if (run.RunId == latest.RunId)
                        return latest;
                    if (run.RunId == _older?.RunId)
                        return _older;
                    var row = new JobRow(latest.Job);
                    row.Load(run, scripts: null);
                    return row;
                }),
            ]
            : [];
        _listing = false;
        OnPropertyChanged(nameof(RunSelectorItem));
    }

    partial void OnSelectedChanged(Job? value)
    {
        _older = null; // the selection of a Run is not stored
        IsNew = false;
        IsEditorOpen = false; // a different Job shows its Run view
        Load(value);
        if (SelectedRow is { RunId: { } runId, Scripts: null } row)
            row.LoadScripts(_main.InWorkspace(w => w.RunScripts(runId)));
        ListRuns();
        Seen();
    }

    /// <summary>Reads the list again, then shows the Job with the ID, or the first one. The editor stays open.</summary>
    private void Reload(long? select)
    {
        var editorOpen = IsEditorOpen;
        Items = _main.InWorkspace(w => w.Jobs());
        // A row keeps its Run. A new row gets the Latest Run of its Job: only the first read finds one.
        var rows = Rows.ToDictionary(row => row.Job.Id);
        var runs = rows.Count == 0 ? _main.InWorkspace(w => w.LatestRuns()).ToDictionary(run => run.JobId) : new();
        Rows =
        [
            .. Items.Select(job =>
            {
                if (!rows.TryGetValue(job.Id, out var row))
                {
                    row = new JobRow(job);
                    row.Load(runs.GetValueOrDefault(job.Id), scripts: null);
                }

                row.Update(job, HasDisplayWarning(job));
                return row;
            }),
        ];
        IsNew = false;
        Selected = Items.FirstOrDefault(j => j.Id == select) ?? Items.FirstOrDefault();
        IsEditorOpen = editorOpen && Selected is not null;
        Load(Selected); // also when the selection did not change
        _main.Connections?.JobsChanged(Rows);
    }

    private void Load(Job? job)
    {
        job ??= Defaults;
        Name = job.Name;
        ScriptFolder = job.ScriptFolder;
        Connection = ConnectionOptions.FirstOrDefault(c => c.Id == job.ConnectionId);
        Parallelism = job.Parallelism?.ToString(CultureInfo.InvariantCulture) ?? "";
        FolderByFolder = job.FolderByFolder;
        ContinueOnFailure = job.FailureMode == FailureMode.Continue;
        DeadlockRetryCount = job.DeadlockRetryCount.ToString(CultureInfo.InvariantCulture);
        TimeLimit = job.TimeLimitMinutes?.ToString(CultureInfo.InvariantCulture) ?? "";
        FileSizeLimit = job.FileSizeLimitMb.ToString(CultureInfo.InvariantCulture);
        FallbackEncoding = job.FallbackEncoding;
    }

    // Digits only, with spaces permitted at the two ends. An optional value can be empty: that gives null.
    private static bool IsWholeNumber(string text, int minimum, bool optional, out int? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
            return optional;
        if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < minimum)
            return false;
        value = number;
        return true;
    }

    // Each change can change the derived values and the commands.
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_raising)
            return;
        _raising = true;
        foreach (var name in (string[])
                 [
                     nameof(IsEditing), nameof(IsRunViewOpen), nameof(IsDirty), nameof(ParallelismHelp), nameof(DuplicateLine),
                     nameof(BandConnection), nameof(BandAuthentication), nameof(BandLogin), nameof(SelectedRow), nameof(HasRuns),
                     nameof(HasActiveRun), nameof(ReadOnlyLine), nameof(DeleteTip), nameof(RunTip), nameof(SettingsLine),
                     nameof(ValidateStatus), nameof(ValidateTip), nameof(HasUnseen),
                     nameof(IsOlderRun), nameof(OlderTip), nameof(RunSelectorItem), nameof(ShowsResume),
                 ])
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(name));
        }

        _raising = false;
        NewCommand.NotifyCanExecuteChanged();
        EditCommand.NotifyCanExecuteChanged();
        OpenValidateCommand.NotifyCanExecuteChanged();
        BackCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        DiscardCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        RunCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        ForceStopCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        RerunFailedCommand.NotifyCanExecuteChanged();
        GoToConnectionCommand.NotifyCanExecuteChanged();
    }
}

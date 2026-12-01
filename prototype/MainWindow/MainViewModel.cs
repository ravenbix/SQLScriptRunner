// PROTOTYPE, throwaway. One view model shared by all variants: fake data plus a timer that simulates the Active pass.
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SqlScriptRunner.Prototype;

public sealed partial class MainViewModel : ObservableObject
{
    readonly Random _rng = new(43);
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    // Static so a ComboBox has its items before its SelectedItem binds.
    public static ObservableCollection<Connection> AllConnections { get; } = [];
    public ObservableCollection<Connection> Connections => AllConnections;
    public ObservableCollection<Job> Jobs { get; } = [];
    public SettingsEdit Settings { get; } = new();

    Job? _selectedJob;
    ScriptRow? _selectedScript;
    // Lists send null while their items are rebuilt; keep the selection and push it back afterwards.
    public Job? SelectedJob
    {
        get => _selectedJob;
        set { if (value is null || !SetProperty(ref _selectedJob, value)) return; OnPropertyChanged(nameof(Execution)); OnSelectedJobChanged(value); }
    }
    public ScriptRow? SelectedScript
    {
        get => _selectedScript;
        set { var old = _selectedScript; if (value is null || !SetProperty(ref _selectedScript, value)) return; OnSelectedScriptChanged(old, value); }
    }
    [ObservableProperty] private ExecutionRow? _selectedHistoryExecution;
    [ObservableProperty] private string? _crashWarning =
        "SQL Script Runner closed unexpectedly last time. In Nightly maintenance on SQL01, 1 Script was marked Failed (Interrupted) and 3 Scripts were marked Cancelled. The interrupted Script may be partly applied.";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsJobs), nameof(IsConnections), nameof(IsSettings))] private string _section = "jobs";
    [ObservableProperty] private string _jobSearch = "";
    [ObservableProperty] private string _scriptFilter = "All";
    [ObservableProperty] private IReadOnlyList<ScriptRow> _visibleScripts = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SelectedConnectionEdit))] private Connection? _selectedConnection;
    public IReadOnlyList<ScriptRow> SelectedScripts { get; set; } = [];

    // The Execution tab shows the most recent Execution, or a past one opened from History.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Execution), nameof(IsViewingPast))] private ExecutionRow? _viewedExecution;
    [ObservableProperty] private int _jobTab = 2;
    public ExecutionRow? Execution => ViewedExecution ?? SelectedJob?.Current;
    public bool IsViewingPast => ViewedExecution != null && ViewedExecution != SelectedJob?.Current;

    partial void OnViewedExecutionChanged(ExecutionRow? value)
    {
        ScriptFilter = "All";
        UpdateVisibleScripts();
        SelectedScript = Execution?.Scripts.FirstOrDefault(s => s.Status is ScriptStatus.Running or ScriptStatus.Failed) ?? Execution?.Scripts.FirstOrDefault();
        RefreshCommands();
    }

    [RelayCommand]
    void OpenExecution(ExecutionRow? ex)
    {
        if (ex is null) return;
        ViewedExecution = ex == SelectedJob?.Current ? null : ex;
        JobTab = 2;
    }

    [RelayCommand] void BackToCurrent() => ViewedExecution = null;
    public bool IsJobs => Section == "jobs";
    public bool IsConnections => Section == "connections";
    public bool IsSettings => Section == "settings";
    public IEnumerable<Job> VisibleJobs => JobSearch.Length == 0 ? Jobs
        : Jobs.Where(j => (j.Name + " " + j.Database + " " + j.Connection.Name).Contains(JobSearch, StringComparison.OrdinalIgnoreCase));

    readonly Dictionary<Connection, ConnectionEdit> _connectionEdits = [];
    public ConnectionEdit? SelectedConnectionEdit => SelectedConnection is null ? null
        : _connectionEdits.TryGetValue(SelectedConnection, out var e) ? e : _connectionEdits[SelectedConnection] = new ConnectionEdit(SelectedConnection, this);
    public string JobCountText => Jobs.Count.ToString();

    public MainViewModel()
    {
        BuildFakeData();
        Jobs.CollectionChanged += (_, _) => { OnJobSearchChanged(JobSearch); OnPropertyChanged(nameof(JobCountText)); };
        SelectedJob = Jobs[0];
        SelectedScript = Execution!.Scripts.First(s => s.Status == ScriptStatus.Running);
        SelectedConnection = Connections[0];
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    void OnSelectedJobChanged(Job? value)
    {
        ViewedExecution = null;
        OnPropertyChanged(nameof(IsViewingPast));
        ScriptFilter = "All";
        UpdateVisibleScripts();
        SelectedScript = value?.Current?.Scripts.FirstOrDefault(s => s.Status is ScriptStatus.Running or ScriptStatus.Failed);
        SelectedHistoryExecution = value?.Current;
        RefreshCommands();
    }

    void OnSelectedScriptChanged(ScriptRow? oldValue, ScriptRow? newValue)
    {
        if (oldValue != null) oldValue.IsSelected = false;
        if (newValue != null) newValue.IsSelected = true;
    }

    partial void OnJobSearchChanged(string value)
    {
        OnPropertyChanged(nameof(VisibleJobs));
        OnPropertyChanged(nameof(SelectedJob));
    }

    partial void OnVisibleScriptsChanged(IReadOnlyList<ScriptRow> value) => OnPropertyChanged(nameof(SelectedScript));

    partial void OnScriptFilterChanged(string value)
    {
        UpdateVisibleScripts();
        foreach (var p in (string[])[nameof(FilterAll), nameof(FilterRunning), nameof(FilterQueued), nameof(FilterSucceeded), nameof(FilterFailed), nameof(FilterCancelled)])
            OnPropertyChanged(p);
    }

    public bool FilterAll => ScriptFilter == "All";
    public bool FilterRunning => ScriptFilter == "Running";
    public bool FilterQueued => ScriptFilter == "Queued";
    public bool FilterSucceeded => ScriptFilter == "Succeeded";
    public bool FilterFailed => ScriptFilter == "Failed";
    public bool FilterCancelled => ScriptFilter == "Cancelled";
    [RelayCommand] void ShowScripts(string filter) => ScriptFilter = filter;

    // Rebuilds the filtered list only when its members change, so selection and scroll stay put.
    void UpdateVisibleScripts()
    {
        var all = Execution?.Scripts;
        if (all is null) { VisibleScripts = []; return; }
        if (ScriptFilter == "All") { if (!ReferenceEquals(VisibleScripts, all)) VisibleScripts = all; return; }
        var next = all.Where(s => s.Status.ToString() == ScriptFilter).ToList();
        if (!next.SequenceEqual(VisibleScripts)) VisibleScripts = next;
    }

    [RelayCommand] void DismissCrashWarning() => CrashWarning = null;

    [RelayCommand]
    async Task Go(string section)
    {
        if (section == Section) return;
        if (IsJobs && SelectedJob != null && !await Dialogs.ResolveUnsaved(SelectedJob)) return;
        Section = section;
    }

    // ---------- Tooltips: say what an action does, or why it is unavailable ----------

    public string ValidateTip => SelectedJob is { FolderMissing: true } ? "Unavailable: the folder is not found. Change the folder on Setup."
        : "Check the Connection, the files and the syntax with the saved values. Nothing in the database changes.";
    public string StartTip => SelectedJob switch
    {
        { InProgress: true } => "Unavailable while a Pass is in progress.",
        { FolderMissing: true } => "Unavailable: the folder is not found.",
        { SetupFiles.Count: 0 } => "Unavailable: no files match the pattern.",
        _ => "Start a new Execution. It runs every included Script as it is on disk now.",
    };
    public string ResumeTip => IsViewingPast ? "Unavailable: only the most recent Execution can be resumed."
        : SelectedJob is { InProgress: true } ? "Unavailable while a Pass is in progress."
        : CanResume() ? "Run only the Failed and Cancelled Scripts of the most recent Execution, in a new Pass."
        : "Unavailable: the most recent Execution has no Failed or Cancelled Scripts.";
    public string RerunTip => IsViewingPast ? "Unavailable: only the most recent Execution can be rerun."
        : SelectedJob is { InProgress: true } ? "Unavailable while a Pass is in progress."
        : "Run only the Failed or Cancelled Scripts that you select, in a new Pass. Use Ctrl or Shift to select more than one.";
    public string CancelTip => CanStop() ? "No new Scripts start. Running Scripts finish. Queued Scripts become Cancelled."
        : IsViewingPast ? "Unavailable while you look at a past Execution. Show the most recent Execution first." : "Available only while a Pass is in progress.";
    public string ForceStopTip => CanStop() ? "Cancel every running Script part-way. Changes it made may stay in the database."
        : IsViewingPast ? "Unavailable while you look at a past Execution. Show the most recent Execution first." : "Available only while a Pass is in progress.";

    // ---------- Actions ----------

    bool CanStart() => SelectedJob is { FolderMissing: false, InProgress: false } j && j.SetupFiles.Count > 0;
    bool CanValidate() => SelectedJob is { FolderMissing: false };
    bool CanResume() => !IsViewingPast && SelectedJob is { InProgress: false, Current: { } ex } && ex.Scripts.Any(s => s.Status is ScriptStatus.Failed or ScriptStatus.Cancelled);
    bool CanRerunSelected() => CanResume();
    bool CanStop() => !IsViewingPast && SelectedJob?.InProgress == true;

    [RelayCommand(CanExecute = nameof(CanValidate))]
    async Task Validate()
    {
        var job = SelectedJob!;
        if (!await Dialogs.ResolveUnsaved(job)) return;
        job.Validation.Clear();
        var files = job.SetupFiles.Where(f => !f.IsExcluded).ToList();
        for (var i = 0; i < files.Count; i++)
        {
            var bad = i == 41 || i == files.Count - 7;
            job.Validation.Add(new ValidationRow(files[i].Path, !bad,
                bad ? (i == 41 ? "Incorrect syntax near 'FROM'. Line 18 (batch 2)" : "SQLCMD syntax isn't supported. Line 3") : "", files[i].IsNew));
        }
        var invalid = job.Validation.Count(v => !v.Valid);
        job.ValidationSummary = $"Validated at {DateTime.Now:HH:mm:ss}, with saved values: {job.Validation.Count - invalid} Valid, {invalid} Invalid";
        job.ValidationFilter = "All";
        job.RefreshValidation();
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    async Task Start()
    {
        var job = SelectedJob!;
        if (!await Dialogs.ResolveUnsaved(job) || !await Dialogs.SignIn(job.Connection)) return;
        var files = job.SetupFiles.Where(f => !f.IsExcluded).ToList();
        var ex = NewExecution(job, (job.Current?.Number ?? 0) + 1, DateTime.Now);
        for (var i = 0; i < files.Count; i++) ex.Scripts.Add(new ScriptRow { Path = files[i].Path, Number = i + 1, Status = ScriptStatus.Queued });
        job.Executions.Insert(0, ex);
        // The New marks clear when the next Execution starts.
        var cleared = job.SetupFiles.Select(f => f with { IsNew = false }).ToList();
        job.SetupFiles.Clear();
        foreach (var f in cleared) job.SetupFiles.Add(f);
        job.RefreshSetupCounts();
        BeginPass(job, ex, "Start", ex.Scripts);
    }

    [RelayCommand(CanExecute = nameof(CanResume))]
    async Task Resume()
    {
        var job = SelectedJob!;
        if (!await Dialogs.ResolveUnsaved(job) || !await Dialogs.SignIn(job.Connection)) return;
        var ex = job.Current!;
        BeginPass(job, ex, "Resume", ex.Scripts.Where(s => s.Status is ScriptStatus.Failed or ScriptStatus.Cancelled).ToList());
    }

    [RelayCommand(CanExecute = nameof(CanRerunSelected))]
    async Task RerunSelected()
    {
        var job = SelectedJob!;
        var picked = SelectedScripts.Where(s => s.Status is ScriptStatus.Failed or ScriptStatus.Cancelled).ToList();
        if (picked.Count == 0) { await Dialogs.Info("Rerun selected", "Select one or more Failed or Cancelled Scripts first."); return; }
        if (!await Dialogs.ResolveUnsaved(job) || !await Dialogs.SignIn(job.Connection)) return;
        BeginPass(job, job.Current!, "Rerun selected", picked);
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    void Cancel()
    {
        var ex = SelectedJob!.Current!;
        ex.Stopping = true;
        ex.StoppingNotice = "Cancelling: no new Scripts start. Running Scripts finish.";
        foreach (var s in ex.Scripts.Where(s => s.Status == ScriptStatus.Queued)) Finish(s, ScriptStatus.Cancelled, null);
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    void ForceStop()
    {
        var ex = SelectedJob!.Current!;
        ex.Stopping = ex.ForceStopping = true;
        ex.StoppingNotice = "Force stopping: running Scripts are cancelled part-way.";
    }

    [RelayCommand] Task AddJob() => Dialogs.AddJob(this);
    [RelayCommand] Task NewConnection() => Dialogs.NewConnection(this);

    [RelayCommand]
    async Task EditConnection()
    {
        var c = SelectedJob?.Connection;
        await Go("connections");
        if (IsConnections && c != null) SelectedConnection = c;
    }

    [RelayCommand] void TestConnection() { /* shortcut: no server; the button shows where the action sits. */ }

    public void AddNewJob(string name, Connection c, string db, string folder, string pattern, bool subfolders)
    {
        var job = MakeJob(name, c, db, folder, pattern, subfolders, DateTime.Now, null);
        for (var i = 1; i <= 5; i++) job.SetupFiles.Add(new SetupFile($"0{i}_step.sql", false, false));
        job.MarkSaved();
        job.RefreshSetupCounts();
        Jobs.Insert(0, job);
        SelectedJob = job;
    }

    [RelayCommand]
    void Refresh(){ /* shortcut: the prototype has no file system; Refresh only shows where the action sits. */ }

    void RefreshCommands()
    {
        StartCommand.NotifyCanExecuteChanged();
        ValidateCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        RerunSelectedCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        ForceStopCommand.NotifyCanExecuteChanged();
        foreach (var p in (string[])[nameof(ValidateTip), nameof(StartTip), nameof(ResumeTip), nameof(RerunTip), nameof(CancelTip), nameof(ForceStopTip), nameof(IsViewingPast)])
            OnPropertyChanged(p);
    }

    // ---------- Simulation ----------

    void BeginPass(Job job, ExecutionRow ex, string kind, IReadOnlyList<ScriptRow> scripts)
    {
        var pass = new PassRow
        {
            Number = ex.Passes.Count + 1, Kind = kind, StartedAt = DateTime.Now,
            Login = job.Connection.Login is "" ? "CORP\\hank" : job.Connection.Login, ScriptCount = scripts.Count,
        };
        ex.Passes.Insert(0, pass);
        foreach (var s in ex.Scripts) s.SucceededEarlier = s.Status == ScriptStatus.Succeeded;
        foreach (var s in scripts)
        {
            s.Status = ScriptStatus.Queued;
            s.TimeText = "";
            s.Error = null;
            s.WillFail = _rng.NextDouble() < 0.01;
            s.AddAttempt(new AttemptRow { Pass = pass.Number, Started = DateTime.Now, Status = ScriptStatus.Queued });
        }
        ViewedExecution = null;
        ex.Stopping = ex.ForceStopping = false;
        ex.StoppingNotice = null;
        ex.Result = "In progress";
        ex.ActivePass = pass;
        job.LastActivity = DateTime.Now;
        MoveToTop(job);
        ex.Recount();
        job.RefreshListLine();
        OnPropertyChanged(nameof(Execution));
        UpdateVisibleScripts();
        SelectedHistoryExecution = ex;
        RefreshCommands();
    }

    void Tick()
    {
        var now = DateTime.Now;
        foreach (var job in Jobs)
        {
            var ex = job.Current;
            if (ex?.ActivePass is not { } pass) continue;
            var running = 0;
            foreach (var s in ex.Scripts)
            {
                if (s.Status != ScriptStatus.Running) continue;
                var elapsed = now - s.StartedAt!.Value;
                s.TimeText = Look.Time(elapsed);
                s.Attempts[^1].TimeText = s.TimeText;
                if (ex.ForceStopping) { Finish(s, ScriptStatus.Failed, "Force stopped by user"); continue; }
                if (_rng.NextDouble() < 0.3) s.AppendMessage(Message(s));
                if (elapsed.TotalSeconds < s.PlannedSeconds) { running++; continue; }
                if (s.WillFail)
                {
                    Finish(s, ScriptStatus.Failed, "Msg 208, Level 16: Invalid object name 'dbo.CustomerArchive'. Line 214 (batch 7)");
                    if (ex.StopOnFirstFailure && !ex.Stopping)
                    {
                        ex.Stopping = true;
                        ex.StoppingNotice = $"Stopping because {s.Path} failed. Running Scripts finish; no new Scripts start.";
                        foreach (var q in ex.Scripts.Where(q => q.Status == ScriptStatus.Queued)) Finish(q, ScriptStatus.Cancelled, null);
                    }
                }
                else Finish(s, ScriptStatus.Succeeded, null);
            }
            if (ex.ForceStopping)
                foreach (var q in ex.Scripts.Where(q => q.Status == ScriptStatus.Queued)) Finish(q, ScriptStatus.Cancelled, null);
            if (!ex.Stopping)
                foreach (var s in ex.Scripts)
                {
                    if (running >= ex.Threads) break;
                    if (s.Status != ScriptStatus.Queued) continue;
                    StartScript(s, now);
                    running++;
                }
            ex.Recount();
            pass.DurationText = Look.Time(now - pass.StartedAt);
            ex.DurationText = Look.Time(now - ex.StartedAt);
            if (ex.Running == 0 && ex.Queued == 0) EndPass(job, ex, pass);
            job.RefreshListLine();
        }
        if (ScriptFilter != "All") UpdateVisibleScripts();
    }

    void StartScript(ScriptRow s, DateTime now)
    {
        s.Status = ScriptStatus.Running;
        s.SucceededEarlier = false;
        s.StartedAt = now;
        s.PlannedSeconds = s.Number % 41 == 0 ? 14 : 1 + _rng.NextDouble() * 5;
        s.Messages = "";
        s.Attempts[^1].Status = ScriptStatus.Running;
    }

    static void Finish(ScriptRow s, ScriptStatus status, string? error)
    {
        s.Status = status;
        s.Error = error;
        if (error != null) s.AppendMessage(error);
        if (s.Attempts.Count > 0)
        {
            s.Attempts[^1].Status = status;
            s.Attempts[^1].Error = error;
            s.Attempts[^1].TimeText = s.TimeText;
        }
    }

    void EndPass(Job job, ExecutionRow ex, PassRow pass)
    {
        ex.Recount();
        var failedHard = ex.Scripts.Any(s => s.Status == ScriptStatus.Failed && s.Error != "Force stopped by user");
        ex.Result = failedHard ? "Failed" : ex.Failed + ex.Cancelled > 0 ? "Cancelled" : "Succeeded";
        pass.Outcome = ex.Result;
        ex.ActivePass = null;
        ex.StoppingNotice = null;
        if (failedHard) job.LastError = $"Pass {pass.Number} failed: {ex.Failed} Scripts failed. First: {ex.Scripts.First(s => s.Status == ScriptStatus.Failed).Path}";
        RefreshCommands();
    }

    void MoveToTop(Job job)
    {
        var i = Jobs.IndexOf(job);
        if (i > 0) Jobs.Move(i, 0);
    }

    string Message(ScriptRow s) => _rng.Next(5) switch
    {
        0 => $"({_rng.Next(1, 25000):N0} rows affected)",
        1 => $"Batch {s.Messages.Count(c => c == '\n') + 1} done",
        2 => $"Updating statistics on dbo.{System.IO.Path.GetFileNameWithoutExtension(s.Path)}",
        3 => $"{DateTime.Now:HH:mm:ss} Migrated {_rng.Next(100, 900)} rows",
        _ => "Caution: Changing any part of an object name could break scripts and stored procedures.",
    };

    // ---------- Fake data: 3 Connections, 6 Jobs, one Job with 500 Scripts and 3 Passes ----------

    static ExecutionRow NewExecution(Job job, int number, DateTime started) => new()
    {
        Number = number, StartedAt = started, TargetServer = job.Connection.Server.ToUpperInvariant().Split('.')[0] + "\\PROD",
        TargetDatabase = job.Database, Pattern = job.Pattern, Threads = job.Threads, StopOnFirstFailure = job.Stop, ValidateBeforeRunning = job.Validate,
    };

    void BuildFakeData()
    {
        var now = DateTime.Now;
        var prod = new Connection { Name = "SQL01 production", Server = "sql01.corp.local", SignInMethod = "SQL login", Login = "deploy_svc", DefaultDatabase = "Sales", Threads = 8, StopOnFirstFailure = false };
        var dev = new Connection { Name = "DEV-SQL02", Server = "dev-sql02.corp.local", SignInMethod = "Windows sign-in", DefaultDatabase = "ReportingDev" };
        var docker = new Connection { Name = "Local Docker", Server = "localhost,14333", SignInMethod = "SQL login", Login = "sa", DefaultDatabase = "Scratch", RememberPassword = true, TrustServerCertificate = true };
        foreach (var c in (Connection[])[prod, dev, docker]) Connections.Add(c);

        // Job 1: the Active pass.
        var release = MakeJob("Release 43 on SQL01", prod, "Sales", @"C:\deploy\release-43", "*.sql", true, now.AddSeconds(-50), "*.sql");
        release.ThreadsOverride = 6;
        release.MarkSaved();
        var paths = new List<string>();
        foreach (var (folder, prefix, count) in (ValueTuple<string, string, int>[])
                 [("01_Tables", "tbl", 80), ("02_Views", "vw", 60), ("03_Functions", "fn", 40), ("04_Procs", "usp", 220), ("05_Data", "data", 60), ("06_Permissions", "grant", 40)])
            for (var i = 1; i <= count; i++) paths.Add($"{folder}/{prefix}_{Word(i)}_{i:000}.sql");
        foreach (var p in paths) release.SetupFiles.Add(new SetupFile(p, false, p.EndsWith("_013.sql") && p.StartsWith("05")));
        foreach (var p in (string[])["04_Procs/usp_Refund_221.sql", "04_Procs/usp_Refund_222.sql", "05_Data/data_Currency_061.sql"])
            release.SetupFiles.Add(new SetupFile(p, true, false));
        foreach (var (n, d, r) in (ValueTuple<int, int, string>[])[(1, -9, "Succeeded"), (2, -3, "Failed"), (3, -1, "Succeeded")])
        {
            var old = NewExecution(release, n, now.AddDays(d).Date.AddHours(9 + n));
            old.Result = r;
            old.DurationText = $"{11 + n}:0{n}";
            old.Passes.Add(new PassRow { Number = 1, Kind = "Start", StartedAt = old.StartedAt, Login = "deploy_svc", ScriptCount = 497, Outcome = r, DurationText = old.DurationText });
            if (r == "Failed")
                old.Passes.Insert(0, new PassRow { Number = 2, Kind = "Rerun selected", StartedAt = old.StartedAt.AddMinutes(25), Login = "deploy_svc", ScriptCount = 2, Outcome = r, DurationText = "0:41" });
            Fill(old, paths.Take(497).ToList(), r == "Failed" ? [120, 288] : [], r == "Failed" ? [288] : []);
            release.Executions.Insert(0, old);
        }
        release.Executions.Insert(0, BuildActiveExecution(release, paths, now));
        Jobs.Add(release);

        // Job 1b: a run of 50 Scripts, the size that sets the window's minimum size. Its first Pass is active too.
        var weekly = MakeJob("Weekly reporting refresh", docker, "Scratch", @"C:\src\db\weekly", "*.sql", true, now.AddSeconds(-40), "*.sql");
        foreach (var (folder, count) in (ValueTuple<string, int>[])[("01_Staging", 12), ("02_Facts", 18), ("03_Views", 14), ("04_Grants", 6)])
            for (var i = 1; i <= count; i++) weekly.SetupFiles.Add(new SetupFile($"{folder}/{Word(i).ToLowerInvariant()}_{i:00}.sql", false, false));
        var wEx = NewExecution(weekly, 9, now.AddSeconds(-40));
        var wPass = new PassRow { Number = 1, Kind = "Start", StartedAt = wEx.StartedAt, Login = "sa", ScriptCount = 50 };
        wEx.Passes.Add(wPass);
        for (var i = 1; i <= 50; i++)
        {
            var s = new ScriptRow { Path = weekly.SetupFiles[i - 1].Path, Number = i, Status = i <= 18 ? ScriptStatus.Succeeded : i <= 22 ? ScriptStatus.Running : ScriptStatus.Queued };
            var a = new AttemptRow { Pass = 1, Started = wEx.StartedAt.AddSeconds(i), Status = s.Status };
            if (i <= 18) s.TimeText = a.TimeText = $"0:{_rng.Next(1, 6):00}";
            if (s.Status == ScriptStatus.Running) { s.StartedAt = now.AddSeconds(-_rng.Next(1, 5)); s.PlannedSeconds = 3 + _rng.NextDouble() * 6; }
            s.Messages = i <= 22 ? "(250 rows affected)" : "";
            s.WillFail = i == 31;
            s.AddAttempt(a);
            wEx.Scripts.Add(s);
        }
        wEx.ActivePass = wPass;
        wEx.Recount();
        weekly.Executions.Add(wEx);
        Jobs.Add(weekly);

        // Job 2: error marker, and the source of the crash-recovery warning.
        var nightly = MakeJob("Nightly maintenance on SQL01", prod, "Sales", @"C:\deploy\maintenance", "*.sql", true,now.AddHours(-7), "*.sql");
        foreach (var p in (string[])["01_Check_integrity.sql", "02_Rebuild_indexes.sql", "03_Update_statistics.sql", "04_Purge_audit.sql", "05_Shrink_log.sql"])
            nightly.SetupFiles.Add(new SetupFile(p, false, false));
        var nEx = NewExecution(nightly, 12, now.AddHours(-7));
        nEx.Result = "Failed";
        nEx.DurationText = "6:12";
        var np = new PassRow { Number = 1, Kind = "Start", StartedAt = nEx.StartedAt, Login = "deploy_svc", ScriptCount = 5, Outcome = "Failed", DurationText = "6:12" };
        nEx.Passes.Add(np);
        var nStatus = (ScriptStatus[])[ScriptStatus.Succeeded, ScriptStatus.Failed, ScriptStatus.Cancelled, ScriptStatus.Cancelled, ScriptStatus.Cancelled];
        for (var i = 0; i < 5; i++)
        {
            var s = new ScriptRow { Path = nightly.SetupFiles[i].Path, Number = i + 1, Status = nStatus[i], TimeText = i < 2 ? "3:0" + i : "" };
            s.Error = i == 1 ? "Interrupted" : null;
            s.AddAttempt(new AttemptRow { Pass = 1, Started = nEx.StartedAt, Status = nStatus[i], TimeText = s.TimeText, Error = s.Error });
            nEx.Scripts.Add(s);
        }
        nEx.Recount();
        nightly.Executions.Add(nEx);
        nightly.LastError = "Pass 1 failed: 02_Rebuild_indexes.sql was interrupted (the app closed unexpectedly). It may be partly applied.";
        Jobs.Add(nightly);

        // Job 3: folder not found.
        var reporting = MakeJob("Reporting views (dev)", dev, "ReportingDev", @"D:\repos\reporting\views", "*.sql", true, now.AddDays(-2), null);
        Jobs.Add(reporting);

        // Job 4: pattern names a folder, Include subfolders is off, and the pattern changed.
        var hotfix = MakeJob("Hotfix 42.1", prod, "Sales", @"C:\deploy\hotfix-42.1", "04_Procs/*.sql", false, now.AddDays(-4), "*.sql");
        hotfix.Executions.Add(Done(hotfix, 1, now.AddDays(-4), "Succeeded", "0:48",
            Enumerable.Range(1, 6).Select(i => $"04_Procs/usp_Hotfix_{i:00}.sql").ToList()));
        Jobs.Add(hotfix);

        // Job 5: clean history on the Docker Connection.
        var smoke = MakeJob("Local Docker smoke test", docker, "Scratch", @"C:\src\db\smoke", "*.sql", true, now.AddDays(-5), "*.sql");
        for (var i = 1; i <= 40; i++) smoke.SetupFiles.Add(new SetupFile($"smoke_{i:00}.sql", false, false));
        var smokePaths = smoke.SetupFiles.Select(f => f.Path).ToList();
        smoke.Executions.Add(Done(smoke, 7, now.AddDays(-5), "Succeeded", "1:12", smokePaths));
        smoke.Executions.Add(Done(smoke, 6, now.AddDays(-6), "Cancelled", "0:20", smokePaths, cancelFrom: 13));
        Jobs.Add(smoke);

        // Job 6: never executed, so nothing is marked New.
        var archive = MakeJob("Archive cleanup", dev, "ReportingDev", @"C:\deploy\archive-cleanup", "*.sql", true, now.AddDays(-12), null);
        for (var i = 1; i <= 8; i++) archive.SetupFiles.Add(new SetupFile($"0{i}_archive_step.sql", false, false));
        Jobs.Add(archive);

        foreach (var j in Jobs) { j.MarkSaved(); j.RefreshSetupCounts(); }
    }

    ExecutionRow BuildActiveExecution(Job job, List<string> paths, DateTime now)
    {
        // Pass 1 (Start): Script 231 failed, the user cancelled at 240.
        // Pass 2 (Resume): 231 succeeded, 302 failed, Force stop at 377 and 378.
        // Pass 3 (Resume): the Active pass, about 50 seconds old.
        var ex = NewExecution(job, 4, now.AddMinutes(-48));
        var p1 = ex.StartedAt;
        var p2 = now.AddMinutes(-21);
        var p3 = now.AddSeconds(-50);
        ex.Passes.Add(new PassRow { Number = 1, Kind = "Start", StartedAt = p1, Login = "deploy_svc", ScriptCount = 500, Outcome = "Failed", DurationText = "14:10" });
        ex.Passes.Insert(0, new PassRow { Number = 2, Kind = "Resume", StartedAt = p2, Login = "deploy_svc", ScriptCount = 261, Outcome = "Failed", DurationText = "9:47" });
        var pass3 = new PassRow { Number = 3, Kind = "Resume", StartedAt = p3, Login = "deploy_svc", ScriptCount = 125 };
        ex.Passes.Insert(0, pass3);

        for (var i = 1; i <= paths.Count; i++)
        {
            var s = new ScriptRow { Path = paths[i - 1], Number = i };
            AttemptRow A(int pass, DateTime t, ScriptStatus st, string? err = null) =>
                new() { Pass = pass, Started = t.AddSeconds(i % 60), Status = st, TimeText = st == ScriptStatus.Cancelled ? "" : $"0:{_rng.Next(1, 30):00}", Error = err };

            if (i <= 240) s.AddAttempt(A(1, p1, i == 231 ? ScriptStatus.Failed : ScriptStatus.Succeeded, i == 231 ? "Msg 2714, Level 16: There is already an object named 'PK_Orders'. Line 9 (batch 1)" : null));
            else s.AddAttempt(A(1, p1, ScriptStatus.Cancelled));

            if (i == 231 || i > 240)
            {
                var st = i == 302 ? ScriptStatus.Failed : i is 377 or 378 ? ScriptStatus.Failed : i > 378 ? ScriptStatus.Cancelled : ScriptStatus.Succeeded;
                var err = i == 302 ? "Msg 515, Level 16: Cannot insert the value NULL into column 'CurrencyCode'. Batch 3, in dbo.usp_SetDefaults, line 12"
                    : i is 377 or 378 ? "Force stopped by user" : null;
                s.AddAttempt(A(2, p2, st, err));
            }

            var a = s.Attempts[^1];
            if (i == 302 || i >= 377)
            {
                // In Pass 3. The first 30 have finished, the next 6 are running.
                var k = i == 302 ? 0 : i - 376;
                var att = new AttemptRow { Pass = 3, Started = p3.AddSeconds(k), Status = ScriptStatus.Queued };
                s.AddAttempt(att);
                if (k < 30) { s.Status = att.Status = ScriptStatus.Succeeded; s.TimeText = att.TimeText = $"0:{_rng.Next(1, 9):00}"; s.Messages = "(12 rows affected)\nBatch 2 done"; }
                else if (k < 36)
                {
                    s.Status = att.Status = ScriptStatus.Running;
                    s.StartedAt = now.AddSeconds(-_rng.Next(1, 6));
                    s.PlannedSeconds = 2 + _rng.NextDouble() * 5;
                    s.Messages = "Creating table dbo.Staging\n(4,120 rows affected)";
                }
                else s.Status = ScriptStatus.Queued;
                s.WillFail = i is 455 or 470;
            }
            else
            {
                s.Status = a.Status;
                s.SucceededEarlier = true;
                s.TimeText = a.TimeText;
                s.Messages = "(1 row affected)";
            }
            ex.Scripts.Add(s);
        }
        ex.ActivePass = pass3;
        ex.Recount();
        return ex;
    }

    ExecutionRow Done(Job job, int number, DateTime started, string result, string duration, List<string> paths, int cancelFrom = int.MaxValue)
    {
        var ex = NewExecution(job, number, started);
        ex.Result = result;
        ex.DurationText = duration;
        ex.Passes.Add(new PassRow { Number = 1, Kind = "Start", StartedAt = started, Login = job.Connection.Login, ScriptCount = paths.Count, Outcome = result, DurationText = duration });
        Fill(ex, paths, [], [], cancelFrom);
        return ex;
    }

    // Fills a finished Execution. Pass 1 runs every Script. When there is a Pass 2, it reruns the Scripts that failed in Pass 1.
    void Fill(ExecutionRow ex, List<string> paths, int[] failedInPass1, int[] stillFailed, int cancelFrom = int.MaxValue)
    {
        var p1 = ex.Passes[^1];
        var p2 = ex.Passes.Count > 1 ? ex.Passes[0] : null;
        for (var i = 1; i <= paths.Count; i++)
        {
            var s = new ScriptRow { Path = paths[i - 1], Number = i };
            var status = i >= cancelFrom ? ScriptStatus.Cancelled : failedInPass1.Contains(i) ? ScriptStatus.Failed : ScriptStatus.Succeeded;
            string? error = status == ScriptStatus.Failed ? "Msg 1205, Level 13: Transaction was deadlocked on lock resources. Line 31 (batch 2)" : null;
            var time = status == ScriptStatus.Cancelled ? "" : $"0:{_rng.Next(1, 40):00}";
            s.AddAttempt(new AttemptRow { Pass = 1, Started = p1.StartedAt.AddSeconds(i * 1.5), Status = status, TimeText = time, Error = error });
            if (p2 != null && status == ScriptStatus.Failed)
            {
                status = stillFailed.Contains(i) ? ScriptStatus.Failed : ScriptStatus.Succeeded;
                error = status == ScriptStatus.Failed ? "Msg 547, Level 16: The INSERT statement conflicted with the FOREIGN KEY constraint FK_Orders_Region. Line 12 (batch 3)" : null;
                time = $"0:{_rng.Next(1, 40):00}";
                s.AddAttempt(new AttemptRow { Pass = 2, Started = p2.StartedAt.AddSeconds(i % 30), Status = status, TimeText = time, Error = error });
            }
            s.Status = status;
            s.Error = error;
            s.TimeText = time;
            s.Messages = status == ScriptStatus.Cancelled ? "" : "(1 row affected)\nBatch 2 done" + (error is null ? "" : "\n" + error);
            ex.Scripts.Add(s);
        }
        ex.Recount();
    }

    static Job MakeJob(string name, Connection c, string db, string folder, string pattern, bool subfolders, DateTime activity, string? lastPattern) =>
        new()
        {
            Name = name, Connection = c, Database = db, Folder = folder, Pattern = pattern, IncludeSubfolders = subfolders,
            LastActivity = activity, LastExecutionPattern = lastPattern, LastExecutionIncludeSubfolders = lastPattern == null ? null : true,
        };

    static string Word(int i) => ((string[])["Orders", "Customer", "Invoice", "Product", "Ledger", "Shipment", "Price", "Region", "Audit", "Account"])[i % 10];
}

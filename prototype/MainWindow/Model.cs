// PROTOTYPE, throwaway. In-memory model for the main-window variants. No persistence.
using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SqlScriptRunner.Prototype;

public enum ScriptStatus { Queued, Running, Succeeded, Failed, Cancelled }

public static class GlobalDefaults
{
    public static int Threads = 4;
    public static bool StopOnFirstFailure = true;
    public static bool ValidateBeforeRunning = true;
}

// Status keys select theme-aware styles: Border.pill[Tag=Failed], Border.cell[Tag=Failed] and so on.
public static class Look
{
    public static string ResultKey(string result) => result == "In progress" ? "Running" : result;
    public static string Time(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    public static string OnOff(bool b) => b ? "on" : "off";
}

public sealed class Connection
{
    public required string Name { get; init; }
    public required string Server { get; init; }
    public required string SignInMethod { get; init; }
    public string Login { get; init; } = "";
    public required string DefaultDatabase { get; init; }
    public bool RememberPassword { get; init; }
    public bool TrustServerCertificate { get; init; }
    public int? Threads { get; init; }
    public bool? StopOnFirstFailure { get; init; }
    public bool? ValidateBeforeRunning { get; init; }
    public string SignInText => SignInMethod == "SQL login" ? $"SQL login {Login}" : SignInMethod;
    public override string ToString() => Name;
}

public sealed partial class AttemptRow : ObservableObject
{
    public required int Pass { get; init; }
    public required DateTime Started { get; init; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusKey))] private ScriptStatus _status;
    [ObservableProperty] private string _timeText = "";
    [ObservableProperty] private string? _error;
    public string StatusKey => Status.ToString();
    public string PassText => $"Pass {Pass}";
    public string StartedText => Started.ToString("HH:mm:ss");
}

public sealed partial class ScriptRow : ObservableObject
{
    public required string Path { get; init; }
    public required int Number { get; init; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusLabel), nameof(StatusKey), nameof(CellTip))] private ScriptStatus _status;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusLabel), nameof(StatusKey), nameof(CellTip))] private bool _succeededEarlier;
    [ObservableProperty] private string _timeText = "";
    [ObservableProperty] private string _messages = "";
    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _isSelected;
    public ObservableCollection<AttemptRow> Attempts { get; } = [];
    public string StatusLabel => SucceededEarlier ? "Succeeded earlier" : Status.ToString();
    public string StatusKey => SucceededEarlier ? "Earlier" : Status.ToString();
    public string AttemptsText => Attempts.Count.ToString();
    public string CellTip => $"{Number}. {Path}\n{StatusLabel}";

    // Simulation only.
    public DateTime? StartedAt;
    public double PlannedSeconds;
    public bool WillFail;

    public void AddAttempt(AttemptRow a)
    {
        Attempts.Add(a);
        OnPropertyChanged(nameof(AttemptsText));
    }

    public void AppendMessage(string line) => Messages = Messages.Length == 0 ? line : Messages + "\n" + line;
}

public sealed partial class PassRow : ObservableObject
{
    public required int Number { get; init; }
    public required string Kind { get; init; }
    public required DateTime StartedAt { get; init; }
    public string OsUser { get; init; } = "hank";
    public required string Login { get; init; }
    public required int ScriptCount { get; init; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(OutcomeKey))] private string _outcome = "In progress";
    [ObservableProperty] private string _durationText = "";
    public string OutcomeKey => Look.ResultKey(Outcome);
    public string Title => $"Pass {Number}: {Kind}";
    public string Detail => $"Started {StartedAt:ddd d MMM HH:mm} by {OsUser}, signed in as {Login}. {ScriptCount} Scripts.";
}

public sealed partial class ExecutionRow : ObservableObject
{
    public required int Number { get; init; }
    public required DateTime StartedAt { get; init; }
    public required string TargetServer { get; init; }
    public required string TargetDatabase { get; init; }
    public required string Pattern { get; init; }
    public required int Threads { get; init; }
    public required bool StopOnFirstFailure { get; init; }
    public required bool ValidateBeforeRunning { get; init; }
    public ObservableCollection<ScriptRow> Scripts { get; } = [];
    public ObservableCollection<PassRow> Passes { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ResultKey))] private string _result = "In progress";
    [ObservableProperty] private string _durationText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(InProgress), nameof(PassText))] private PassRow? _activePass;
    [ObservableProperty] private int _running;
    [ObservableProperty] private int _queued;
    [ObservableProperty] private int _succeeded;
    [ObservableProperty] private int _failed;
    [ObservableProperty] private int _cancelled;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private string? _stoppingNotice;
    public bool Stopping, ForceStopping;

    public bool InProgress => ActivePass != null;
    public string ResultKey => Look.ResultKey(Result);
    public string Target => $"{TargetServer}, {TargetDatabase}";
    public string Title => $"Execution {Number}";
    public string Summary => $"Started {StartedText}, {Passes.Count} Passes, {Scripts.Count} Scripts";
    public string StartedText => StartedAt.ToString("ddd d MMM HH:mm");
    public string PassText => Passes.FirstOrDefault() is { } p ? $"{p.Title}, started {p.StartedAt:HH:mm:ss} by {p.OsUser} as {p.Login}" : "";
    public string SettingsText => $"{Threads} threads, stop on first failure {Look.OnOff(StopOnFirstFailure)}, validate before running {Look.OnOff(ValidateBeforeRunning)}";

    public void Recount()
    {
        int r = 0, q = 0, s = 0, f = 0, c = 0;
        foreach (var x in Scripts)
            switch (x.Status)
            {
                case ScriptStatus.Running: r++; break;
                case ScriptStatus.Queued: q++; break;
                case ScriptStatus.Succeeded: s++; break;
                case ScriptStatus.Failed: f++; break;
                default: c++; break;
            }
        (Running, Queued, Succeeded, Failed, Cancelled) = (r, q, s, f, c);
        Progress = 100.0 * (s + f + c) / Math.Max(1, Scripts.Count);
        ProgressText = $"{s + f + c} of {Scripts.Count} Scripts finished";
        OnPropertyChanged(nameof(PassText));
    }
}

public sealed record SetupFile(string Path, bool IsNew, bool IsExcluded)
{
    public bool IsIncluded => !IsExcluded;
}

public sealed record ValidationRow(string Path, bool Valid, string Message, bool IsNew)
{
    public string Label => Valid ? "Valid" : "Invalid";
}

public sealed partial class Job : ObservableObject
{
    static readonly HashSet<string> Editable =
        [nameof(Name), nameof(Connection), nameof(Database), nameof(Folder), nameof(Pattern), nameof(IncludeSubfolders),
         nameof(ThreadsOverride), nameof(StopOverride), nameof(ValidateOverride)];

    [ObservableProperty] private string _name = "";
    Connection _connection = null!;
    // A Job always has a Connection; ignore the null a ComboBox sends while it loads.
    public Connection Connection { get => _connection; set { if (value != null) SetProperty(ref _connection, value); } }
    [ObservableProperty] private string _database = "";
    [ObservableProperty] private string _folder = "";
    [ObservableProperty] private string _pattern = "*.sql";
    [ObservableProperty] private bool _includeSubfolders = true;
    [ObservableProperty] private int? _threadsOverride;
    [ObservableProperty] private bool? _stopOverride;
    [ObservableProperty] private bool? _validateOverride;

    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _folderMissing;
    [ObservableProperty] private string? _lastError;
    [ObservableProperty] private DateTime _lastActivity;
    [ObservableProperty] private string? _validationSummary;
    [ObservableProperty] private string _setupFilter = "All";
    [ObservableProperty] private string _validationFilter = "All";

    partial void OnValidationFilterChanged(string value) => RefreshValidation();
    [RelayCommand] void ShowValidation(string filter) => ValidationFilter = filter;
    public IEnumerable<ValidationRow> VisibleValidation => ValidationFilter switch
    {
        "Valid" => Validation.Where(v => v.Valid),
        "Invalid" => Validation.Where(v => !v.Valid),
        "New" => Validation.Where(v => v.IsNew),
        _ => Validation,
    };
    public int ValidCount => Validation.Count(v => v.Valid);
    public int InvalidCount => Validation.Count(v => !v.Valid);
    public int ValidationNewCount => Validation.Count(v => v.IsNew);
    public bool ValAll => ValidationFilter == "All";
    public bool ValValid => ValidationFilter == "Valid";
    public bool ValInvalid => ValidationFilter == "Invalid";
    public bool ValNew => ValidationFilter == "New";
    public bool HasValidation => Validation.Count > 0;

    public void RefreshValidation()
    {
        foreach (var p in (string[])[nameof(VisibleValidation), nameof(ValidCount), nameof(InvalidCount), nameof(ValidationNewCount),
                     nameof(ValAll), nameof(ValValid), nameof(ValInvalid), nameof(ValNew), nameof(HasValidation)])
            OnPropertyChanged(p);
    }
    public string? LastExecutionPattern { get; init; }
    public bool? LastExecutionIncludeSubfolders { get; init; }
    public ObservableCollection<SetupFile> SetupFiles { get; } = [];
    public ObservableCollection<ExecutionRow> Executions { get; } = [];
    public ObservableCollection<ValidationRow> Validation { get; } = [];

    object[] _saved = [];
    bool _loading;

    public void MarkSaved()
    {
        _saved = [Name, Connection, Database, Folder, Pattern, IncludeSubfolders, ThreadsOverride!, StopOverride!, ValidateOverride!];
        IsDirty = false;
    }

    [RelayCommand]
    public void Save() => MarkSaved();

    [RelayCommand]
    public void Discard()
    {
        _loading = true;
        Name = (string)_saved[0]; Connection = (Connection)_saved[1]; Database = (string)_saved[2]; Folder = (string)_saved[3];
        Pattern = (string)_saved[4]; IncludeSubfolders = (bool)_saved[5]; ThreadsOverride = (int?)_saved[6];
        StopOverride = (bool?)_saved[7]; ValidateOverride = (bool?)_saved[8];
        _loading = false;
        IsDirty = false;
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is null || !Editable.Contains(e.PropertyName)) return;
        if (!_loading) IsDirty = true;
        foreach (var p in (string[])[nameof(Threads), nameof(ThreadsSource), nameof(ThreadsFallback), nameof(ThreadsOverridden),
                     nameof(Stop), nameof(StopSource), nameof(StopFallback), nameof(StopOverridden),
                     nameof(Validate), nameof(ValidateSource), nameof(ValidateFallback), nameof(ValidateOverridden),
                     nameof(SettingsSummary), nameof(OverrideCountText), nameof(HasOverrides),
                     nameof(PatternFolderNotice), nameof(PatternChangedNotice), nameof(ListTarget)])
            base.OnPropertyChanged(new PropertyChangedEventArgs(p));
    }

    partial void OnIsDirtyChanged(bool value) => OnPropertyChanged(nameof(SaveStateText));
    partial void OnLastErrorChanged(string? value) => OnPropertyChanged(nameof(HasError));
    partial void OnFolderMissingChanged(bool value) => OnPropertyChanged(nameof(CanValidate));
    partial void OnFolderChanged(string value) => FolderMissing = value.Contains("reporting");
    partial void OnSetupFilterChanged(string value) => RefreshSetupCounts();

    public string SaveStateText => IsDirty ? "Unsaved changes" : "All changes saved";
    public bool HasError => LastError != null;
    public bool CanValidate => !FolderMissing;

    // Setting sources (US-11): Job override, else Connection override, else Global default.
    public int Threads { get => ThreadsOverride ?? Connection.Threads ?? GlobalDefaults.Threads; set => ThreadsOverride = value; }
    public bool ThreadsOverridden => ThreadsOverride != null;
    public string ThreadsSource => Source(ThreadsOverride != null, Connection.Threads != null);
    public string ThreadsFallback => Connection.Threads is { } t ? $"Use connection ({t})" : $"Use global default ({GlobalDefaults.Threads})";
    [RelayCommand] void ResetThreads() => ThreadsOverride = null;

    public bool Stop { get => StopOverride ?? Connection.StopOnFirstFailure ?? GlobalDefaults.StopOnFirstFailure; set => StopOverride = value; }
    public bool StopOverridden => StopOverride != null;
    public string StopSource => Source(StopOverride != null, Connection.StopOnFirstFailure != null);
    public string StopFallback => Connection.StopOnFirstFailure is { } b ? $"Use connection ({OnOff(b)})" : $"Use global default ({OnOff(GlobalDefaults.StopOnFirstFailure)})";
    [RelayCommand] void ResetStop() => StopOverride = null;

    public bool Validate { get => ValidateOverride ?? Connection.ValidateBeforeRunning ?? GlobalDefaults.ValidateBeforeRunning; set => ValidateOverride = value; }
    public bool ValidateOverridden => ValidateOverride != null;
    public string ValidateSource => Source(ValidateOverride != null, Connection.ValidateBeforeRunning != null);
    public string ValidateFallback => Connection.ValidateBeforeRunning is { } b ? $"Use connection ({OnOff(b)})" : $"Use global default ({OnOff(GlobalDefaults.ValidateBeforeRunning)})";
    [RelayCommand] void ResetValidate() => ValidateOverride = null;

    [RelayCommand] void RemoveAllOverrides() { ThreadsOverride = null; StopOverride = null; ValidateOverride = null; }
    [RelayCommand] void DismissError() => LastError = null;
    [RelayCommand] void ShowSetupFiles(string filter) => SetupFilter = filter;

    public string SettingsSummary => $"{Threads} threads, stop on first failure {Look.OnOff(Stop)}, validate before running {Look.OnOff(Validate)}";
    public bool HasOverrides => ThreadsOverridden || StopOverridden || ValidateOverridden;
    public string OverrideCountText => (new[] { ThreadsOverridden, StopOverridden, ValidateOverridden }.Count(b => b)) switch
    {
        0 => "No overrides",
        1 => "1 override",
        var n => $"{n} overrides",
    };

    static string Source(bool job, bool connection) => job ? "Overridden" : connection ? "From connection" : "Global default";
    static string OnOff(bool b) => b ? "On" : "Off";

    public bool PatternFolderNotice => !IncludeSubfolders && Pattern.Contains('/');
    public string? PatternChangedNotice =>
        LastExecutionPattern != null && LastExecutionPattern != Pattern ? $"The pattern changed since the last Execution. That Execution used {LastExecutionPattern}."
        : LastExecutionIncludeSubfolders != null && LastExecutionIncludeSubfolders != IncludeSubfolders ? "Include subfolders changed since the last Execution."
        : null;
    public int NewCount => SetupFiles.Count(f => f.IsNew);
    public int ExcludedCount => SetupFiles.Count(f => f.IsExcluded);
    public string NewCountText => NewCount == 0 ? "" : $"{NewCount} New";
    public string FileCountText => SetupFiles.Count == 0 ? "No files match the pattern" : $"{SetupFiles.Count(f => !f.IsExcluded)} Scripts in run order";
    public IEnumerable<SetupFile> VisibleSetupFiles => SetupFilter switch
    {
        "New" => SetupFiles.Where(f => f.IsNew),
        "Excluded" => SetupFiles.Where(f => f.IsExcluded),
        _ => SetupFiles,
    };
    public bool SetupAll => SetupFilter == "All";
    public bool SetupNew => SetupFilter == "New";
    public bool SetupExcluded => SetupFilter == "Excluded";

    public ExecutionRow? Current => Executions.FirstOrDefault();
    public bool InProgress => Current?.InProgress == true;

    // Job list line.
    public string ListTarget => $"{Database} on {Connection.Name}";
    public string ListStatus => FolderMissing ? "Folder not found"
        : Current is null ? "Not executed yet"
        : Current.InProgress ? $"Pass {Current.ActivePass!.Number}, {Current.Progress:0}%"
        : Current.Result;
    public string ListKey => FolderMissing ? "Warning" : Current is null ? "Never" : Current.ResultKey;
    public string ListWhen => Current is null ? "" : Current.InProgress ? "Now"
        : Current.StartedAt.Date == DateTime.Today ? Current.StartedAt.ToString("HH:mm") : Current.StartedAt.ToString("d MMM");

    public void RefreshListLine()
    {
        foreach (var p in (string[])[nameof(ListStatus), nameof(ListKey), nameof(ListWhen), nameof(Current), nameof(InProgress)])
            OnPropertyChanged(p);
    }

    public void RefreshSetupCounts()
    {
        foreach (var p in (string[])[nameof(NewCount), nameof(ExcludedCount), nameof(NewCountText), nameof(FileCountText),
                     nameof(VisibleSetupFiles), nameof(SetupAll), nameof(SetupNew), nameof(SetupExcluded)])
            OnPropertyChanged(p);
    }
}

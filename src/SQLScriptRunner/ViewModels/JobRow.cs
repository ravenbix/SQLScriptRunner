using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SQLScriptRunner.Engine;

namespace SQLScriptRunner.ViewModels;

/// <summary>One Script of the Run in view.</summary>
public partial class ScriptRow(string path, int ordinal) : ObservableObject
{
    public string Path { get; } = path;

    internal int Ordinal { get; } = ordinal;

    [ObservableProperty]
    public partial ScriptState State { get; set; }

    /// <summary>The elapsed time. Empty for a Script that did not start.</summary>
    [ObservableProperty]
    public partial string Time { get; set; } = "";

    /// <summary>"retry 1 of 2" while a running Script is in a deadlock retry. Null otherwise.</summary>
    [ObservableProperty]
    public partial string? Retry { get; set; }

    /// <summary>Unix milliseconds.</summary>
    internal long StartedAt { get; set; }
}

/// <summary>
/// A Job in the left list, with the Run that its Run view shows: the Active Run, or the Latest Run.
/// The times are Unix milliseconds.
/// </summary>
public sealed partial class JobRow(Job job) : ObservableObject
{
    // The state counters that filter the Script list, in the order of the tiles.
    private static readonly (string Name, ScriptState[] States)[] Filters =
    [
        ("Succeeded", [ScriptState.Succeeded]),
        ("Running", [ScriptState.Running]),
        ("Failed or Interrupted", [ScriptState.Failed, ScriptState.Interrupted]),
        ("Pending", [ScriptState.Pending]),
        ("Resolved or Skipped", [ScriptState.ResolvedManually, ScriptState.Skipped]),
    ];

    private int[] _counts = new int[Enum.GetValues<ScriptState>().Length];
    // The states that the Script list shows, with ScriptState as the index. All false: no filter.
    private bool[] _filter = new bool[Enum.GetValues<ScriptState>().Length];
    private long _startedAt;
    private long _createdAt;
    private long _endedAt;
    private long _now;
    private string _machine = "";

    public Job Job { get; private set; } = job;

    /// <summary>The Connection of the Job has Display warning on.</summary>
    public bool DisplayWarning { get; private set; }

    /// <summary>Null: the Job has no Runs.</summary>
    public long? RunId { get; private set; }

    public bool HasRuns => RunId is not null;

    /// <summary>The local start time of the Run, as in "Resume the Run from 11 Dec, 14:02".</summary>
    public string StartTime =>
        DateTimeOffset.FromUnixTimeMilliseconds(_createdAt).LocalDateTime.ToString("d MMM, HH:mm", CultureInfo.CurrentCulture);

    /// <summary>The machine of the Run when it is not this machine, or null.</summary>
    public string? OtherMachine => _machine.Length == 0 || _machine == Environment.MachineName ? null : _machine;

    /// <summary>For example "2 of 1,204 failed or Interrupted".</summary>
    public string FailuresText => string.Create(CultureInfo.CurrentCulture, $"{FailedOrInterrupted:N0} of {Total:N0} failed or Interrupted");

    /// <summary>The Job has an Active Run. True from Start Run, before the Run has its ID.</summary>
    public bool IsActive { get; private set; }

    /// <summary>Stop or Force stop of the Active Run is requested.</summary>
    public bool IsStopping { get; private set; }

    /// <summary>A Force stop of the Run in view was requested in this app session: the Run view shows the Force stop note.</summary>
    public bool IsForceStopped { get; private set; }

    /// <summary>The Scripts of the Run, in Script order. Null until the Run view of the Job shows.</summary>
    public IReadOnlyList<ScriptRow>? Scripts { get; private set; }

    /// <summary>The state of each Script, for the Run map. <see cref="Version"/> changes with each change in it.</summary>
    public ScriptState[]? States { get; private set; }

    public int Version { get; private set; }

    /// <summary>The path of each Script, for the tooltip of the Run map.</summary>
    public string[]? Paths { get; private set; }

    /// <summary>The selected Script of the Script list and the Run map, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedIndex))]
    public partial ScriptRow? SelectedScript { get; set; }

    /// <summary>The index of the selected Script in Script order, or -1. A set from a click on the Run map selects that Script,
    /// and clears the filter when the filter hides it.</summary>
    public int SelectedIndex
    {
        get => (SelectedScript?.Ordinal ?? 0) - 1;
        set
        {
            if (Scripts is null || value < 0 || value >= Scripts.Count)
                return;
            if (IsFiltered && !_filter[(int)Scripts[value].State])
                ShowAll();
            SelectedScript = Scripts[value];
        }
    }

    /// <summary>A Run ended while the Run view of the Job was not in view. In memory only.</summary>
    public bool IsUnseen
    {
        get;
        internal set => SetProperty(ref field, value);
    }

    /// <summary>The Scripts of the Script list: <see cref="Scripts"/> with the filter of the counters that are on.</summary>
    public IReadOnlyList<ScriptRow>? Listed { get; private set; }

    public bool SucceededOn { get => IsOn(0); set => SetOn(0, value); }

    public bool RunningOn { get => IsOn(1); set => SetOn(1, value); }

    public bool FailedOrInterruptedOn { get => IsOn(2); set => SetOn(2, value); }

    public bool PendingOn { get => IsOn(3); set => SetOn(3, value); }

    public bool ResolvedOrSkippedOn { get => IsOn(4); set => SetOn(4, value); }

    public bool IsFiltered => _filter.Contains(true);

    /// <summary>For example "Failed or Interrupted + Pending, 20 of 1,204", or "All Scripts".</summary>
    public string ListHeading => !IsFiltered
        ? "All Scripts"
        : string.Join(" + ", Filters.Where((_, i) => IsOn(i)).Select(f => f.Name))
            + string.Create(CultureInfo.CurrentCulture, $", {_counts.Where((_, state) => _filter[state]).Sum():N0} of {Total:N0}");

    public int Total => _counts.Sum();

    public int Succeeded => Count(ScriptState.Succeeded);

    public int Running => Count(ScriptState.Running);

    public int Failed => Count(ScriptState.Failed);

    public int Interrupted => Count(ScriptState.Interrupted);

    public int FailedOrInterrupted => Failed + Interrupted;

    public int Pending => Count(ScriptState.Pending);

    public int ResolvedOrSkipped => Count(ScriptState.ResolvedManually) + Count(ScriptState.Skipped);

    public bool HasFailures => FailedOrInterrupted > 0;

    public bool IsRunning => HasRuns && IsActive;

    public bool IsUnfinished => HasRuns && !IsActive && Pending + Running + FailedOrInterrupted > 0;

    public bool IsCompleted => HasRuns && !IsActive && !IsUnfinished;

    /// <summary>The text of the state pill.</summary>
    public string StateText => IsRunning ? RunningText : IsUnfinished ? "Unfinished" : EndText;

    /// <summary>The state line of the left list.</summary>
    public string StateLine
    {
        get
        {
            var culture = CultureInfo.CurrentCulture;
            if (!HasRuns)
                return "No Runs";
            if (IsRunning)
            {
                return string.Create(culture, $"{RunningText} {Total - Pending - Running:N0} / {Total:N0}")
                    + (Failed > 0 ? string.Create(culture, $", {Failed:N0} failed") : "");
            }

            if (IsUnfinished)
            {
                // Running: a Run that the engine ended on a fault can keep a Script in this state.
                return "Unfinished: " + Parts((Failed, "failed"), (Interrupted, "Interrupted"), (Pending, "pending"), (Running, "running"));
            }

            return string.Create(culture, $"{EndText}, {DateTimeOffset.FromUnixTimeMilliseconds(_endedAt).LocalDateTime:d}");
        }
    }

    /// <summary>The time from the start of the Run to now (Active Run) or to the end of its last Script.</summary>
    public string Elapsed
    {
        get
        {
            var time = TimeSpan.FromMilliseconds(Math.Max(0, (IsActive ? _now : _endedAt) - _startedAt));
            return string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}");
        }
    }

    private string RunningText => IsStopping ? "Stopping" : "Running";

    // "Succeeded" only for a Run with no marks (section 11.11 of the spec).
    private string EndText => ResolvedOrSkipped == 0
        ? "Succeeded"
        : "Completed, " + Parts((Count(ScriptState.ResolvedManually), "resolved manually"), (Count(ScriptState.Skipped), "skipped"));

    /// <summary>The Job or its Connection changed in the Workspace.</summary>
    internal void Update(Job job, bool displayWarning)
    {
        Job = job;
        DisplayWarning = displayWarning;
        Changed();
    }

    /// <summary>Start Run (true), or the Run did not start (false).</summary>
    internal void SetActive(bool active)
    {
        IsActive = active;
        Changed();
    }

    /// <summary>The engine raised Stopping for the Active Run.</summary>
    internal void SetStopping()
    {
        IsStopping = true;
        Changed();
    }

    /// <summary>The user confirmed a Force stop of the Active Run.</summary>
    internal void SetForceStopped()
    {
        IsForceStopped = true;
        Changed();
    }

    /// <summary>A new Run starts with each Script pending, or a Resume starts with the stored states.</summary>
    internal void Start(long runId, IReadOnlyList<RunScript> scripts, long now)
    {
        if (RunId != runId)
            _createdAt = now;
        RunId = runId;
        IsActive = true;
        _machine = Environment.MachineName;
        IsStopping = false;
        IsForceStopped = false;
        _startedAt = _now = now;
        _counts = new int[_counts.Length];
        foreach (var script in scripts)
            _counts[(int)script.State]++;
        SelectedScript = null; // the Script rows are new
        LoadScripts(scripts);
    }

    /// <summary>A Script of the Active Run changed its state, or a deadlock retry of a running Script starts.</summary>
    internal void Apply(ScriptStateChange change, long now)
    {
        if (Scripts is null || States is null || change.Ordinal > Scripts.Count)
            return;

        var (ordinal, state) = (change.Ordinal, change.State);
        var script = Scripts[ordinal - 1];
        if (state == ScriptState.Running && script.State != ScriptState.Running)
            script.StartedAt = now; // a retry keeps the start: the elapsed time includes the waits
        script.Retry = change.Retry > 0
            ? string.Create(CultureInfo.CurrentCulture, $"retry {change.Retry} of {change.RetryCount}")
            : null;
        var was = _filter[(int)script.State];
        _counts[(int)script.State]--;
        _counts[(int)state]++;
        States[ordinal - 1] = script.State = state;
        // A live view: the Script enters or leaves the list in place, so that the list keeps its scroll position.
        if (Listed is ObservableCollection<ScriptRow> listed && was != _filter[(int)state])
        {
            var at = Position(listed, ordinal);
            if (was)
                listed.RemoveAt(at);
            else
                listed.Insert(at, script);
        }

        script.Time = TimeText(now - script.StartedAt);
        _now = now;
        Changed();
    }

    /// <summary>The clock of an Active Run.</summary>
    internal void Tick(long now)
    {
        _now = now;
        foreach (var script in Scripts ?? [])
        {
            if (script.State == ScriptState.Running)
                script.Time = TimeText(now - script.StartedAt);
        }

        Changed();
    }

    /// <summary>The Latest Run as it is stored: no Run is active. Null: the Job has no Runs.</summary>
    internal void Load(RunSummary? run, IReadOnlyList<RunScript>? scripts)
    {
        var ended = IsActive;
        IsActive = false;
        IsStopping = false;
        RunId = run?.RunId;
        _counts = run?.Counts ?? new int[_counts.Length];
        _startedAt = _createdAt = run?.CreatedAt ?? 0;
        _endedAt = run?.EndedAt ?? _startedAt;
        _machine = run?.MachineName ?? "";
        Scripts = null;
        States = null;
        Paths = null;
        SelectedScript = null; // the Script rows are new
        if (ended && HasFailures)
            _filter = Mask(2);
        if (scripts is not null)
            LoadScripts(scripts);
        else
            Refilter();
    }

    internal void LoadScripts(IReadOnlyList<RunScript> scripts)
    {
        Scripts =
        [
            .. scripts.Select((script, i) => new ScriptRow(script.Path, i + 1)
            {
                State = script.State,
                Time = script is { StartedAt: { } started, EndedAt: { } ended } ? TimeText(ended - started) : "",
            }),
        ];
        States = [.. scripts.Select(script => script.State)];
        Paths = [.. scripts.Select(script => script.Path)];
        Refilter();
    }

    /// <summary>"Show all Scripts": each counter goes off.</summary>
    [RelayCommand]
    public void ShowAll()
    {
        _filter = new bool[_filter.Length];
        Refilter();
    }

    private bool IsOn(int filter) => _filter[(int)Filters[filter].States[0]];

    private void SetOn(int filter, bool on)
    {
        if (on == IsOn(filter))
            return;
        foreach (var state in Filters[filter].States)
            _filter[(int)state] = on;
        Refilter();
    }

    private static bool[] Mask(int filter)
    {
        var mask = new bool[Enum.GetValues<ScriptState>().Length];
        foreach (var state in Filters[filter].States)
            mask[(int)state] = true;
        return mask;
    }

    // With no filter the list is the Scripts themselves: no copy of 10,000 rows.
    private void Refilter()
    {
        Listed = Scripts is null || !IsFiltered ? Scripts : new ObservableCollection<ScriptRow>(Scripts.Where(s => _filter[(int)s.State]));
        Changed();
    }

    // The first position at or after the ordinal: the list is in Script order.
    private static int Position(IList<ScriptRow> rows, int ordinal)
    {
        int low = 0, high = rows.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (rows[middle].Ordinal < ordinal)
                low = middle + 1;
            else
                high = middle;
        }

        return low;
    }

    private static string TimeText(long milliseconds)
    {
        var time = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
        return time.TotalSeconds < 60
            ? string.Create(CultureInfo.CurrentCulture, $"{time.TotalSeconds:0.0} s")
            : string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalMinutes}:{time.Seconds:00}");
    }

    private static string Parts(params (int Count, string Text)[] parts) => string.Join(
        ", ", parts.Where(part => part.Count > 0).Select(part => string.Create(CultureInfo.CurrentCulture, $"{part.Count:N0} {part.Text}")));

    private int Count(ScriptState state) => _counts[(int)state];

    private static readonly PropertyChangedEventArgs[] Shown =
    [
        .. ((string[])
        [
            nameof(Job), nameof(DisplayWarning), nameof(HasRuns), nameof(IsActive), nameof(IsStopping), nameof(IsForceStopped), nameof(Scripts), nameof(States), nameof(Paths), nameof(Version), nameof(Total),
            nameof(Succeeded), nameof(Running), nameof(FailedOrInterrupted), nameof(Pending), nameof(ResolvedOrSkipped),
            nameof(HasFailures), nameof(IsRunning), nameof(IsUnfinished), nameof(IsCompleted), nameof(StateText),
            nameof(StateLine), nameof(Elapsed), nameof(Listed), nameof(SucceededOn), nameof(RunningOn),
            nameof(FailedOrInterruptedOn), nameof(PendingOn), nameof(ResolvedOrSkippedOn), nameof(IsFiltered), nameof(ListHeading),
            nameof(StartTime), nameof(OtherMachine), nameof(FailuresText),
        ]).Select(name => new PropertyChangedEventArgs(name)),
    ];

    // Each change can change each value that the views show.
    private void Changed()
    {
        Version++;
        foreach (var property in Shown)
            OnPropertyChanged(property);
    }
}

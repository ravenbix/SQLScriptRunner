using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using SQLScriptRunner.Engine;

namespace SQLScriptRunner.ViewModels;

/// <summary>One Script of the Run in view.</summary>
public partial class ScriptRow(string path) : ObservableObject
{
    public string Path { get; } = path;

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
public sealed class JobRow(Job job) : ObservableObject
{
    private int[] _counts = new int[Enum.GetValues<ScriptState>().Length];
    private long _startedAt;
    private long _endedAt;
    private long _now;

    public Job Job { get; private set; } = job;

    /// <summary>Null: the Job has no Runs.</summary>
    public long? RunId { get; private set; }

    public bool HasRuns => RunId is not null;

    /// <summary>The Job has an Active Run. True from Start Run, before the Run has its ID.</summary>
    public bool IsActive { get; private set; }

    /// <summary>The Scripts of the Run, in Script order. Null until the Run view of the Job shows.</summary>
    public IReadOnlyList<ScriptRow>? Scripts { get; private set; }

    /// <summary>The state of each Script, for the Run map. <see cref="Version"/> changes with each change in it.</summary>
    public ScriptState[]? States { get; private set; }

    public int Version { get; private set; }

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
    public string StateText => IsRunning ? "Running" : IsUnfinished ? "Unfinished" : EndText;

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
                return string.Create(culture, $"Running {Total - Pending - Running:N0} / {Total:N0}")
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

    // "Succeeded" only for a Run with no marks (section 11.11 of the spec).
    private string EndText => ResolvedOrSkipped == 0
        ? "Succeeded"
        : "Completed, " + Parts((Count(ScriptState.ResolvedManually), "resolved manually"), (Count(ScriptState.Skipped), "skipped"));

    /// <summary>The Job changed in the Workspace.</summary>
    internal void Update(Job job)
    {
        Job = job;
        Changed();
    }

    /// <summary>Start Run (true), or the Run did not start (false).</summary>
    internal void SetActive(bool active)
    {
        IsActive = active;
        Changed();
    }

    /// <summary>A new Run starts: each Script is pending.</summary>
    internal void Start(long runId, IReadOnlyList<RunScript> scripts, long now)
    {
        RunId = runId;
        IsActive = true;
        _startedAt = _now = now;
        _counts = new int[_counts.Length];
        _counts[(int)ScriptState.Pending] = scripts.Count;
        Scripts = [.. scripts.Select(script => new ScriptRow(script.Path))];
        States = new ScriptState[scripts.Count];
        Changed();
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
        _counts[(int)script.State]--;
        _counts[(int)state]++;
        States[ordinal - 1] = script.State = state;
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
        IsActive = false;
        RunId = run?.RunId;
        _counts = run?.Counts ?? new int[_counts.Length];
        _startedAt = run?.CreatedAt ?? 0;
        _endedAt = run?.EndedAt ?? _startedAt;
        Scripts = null;
        States = null;
        if (scripts is not null)
            LoadScripts(scripts);
        else
            Changed();
    }

    internal void LoadScripts(IReadOnlyList<RunScript> scripts)
    {
        Scripts =
        [
            .. scripts.Select(script => new ScriptRow(script.Path)
            {
                State = script.State,
                Time = script is { StartedAt: { } started, EndedAt: { } ended } ? TimeText(ended - started) : "",
            }),
        ];
        States = [.. scripts.Select(script => script.State)];
        Changed();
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
            nameof(Job), nameof(HasRuns), nameof(IsActive), nameof(Scripts), nameof(States), nameof(Version), nameof(Total),
            nameof(Succeeded), nameof(Running), nameof(FailedOrInterrupted), nameof(Pending), nameof(ResolvedOrSkipped),
            nameof(HasFailures), nameof(IsRunning), nameof(IsUnfinished), nameof(IsCompleted), nameof(StateText),
            nameof(StateLine), nameof(Elapsed),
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

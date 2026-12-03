using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>
/// The Execution on show on the Execution tab, and the Job's most recent Execution, with the progress band texts. The Execution on
/// show is the most recent, live while its Pass runs, or a past Execution opened from History. Each transition returns a new value
/// and says whether the most recent Execution's script list is new, so the caller marks the New Scripts again.
/// </summary>
/// <param name="Clock">Gives <see cref="Now"/> and the local time zone of the times on show.</param>
public sealed record ShownExecution(TimeProvider Clock)
{
    /// <summary>The Job's most recent Execution; null before the first.</summary>
    public Execution? Latest { get; private init; }

    /// <summary>The Execution on show: <see cref="Latest"/>, or a past Execution (see <see cref="IsPast"/>); null before the first.</summary>
    public Execution? Execution { get; private init; }

    /// <summary><see cref="JobItem.Cancelling"/> or <see cref="JobItem.ForceStopping"/> after the user stops the Pass in progress; else null.</summary>
    public string? StopRequest { get; init; }

    /// <summary>The time of the running times: when the value was made or the clock last ticked.</summary>
    public DateTimeOffset Now { get; private init; } = Clock.GetUtcNow();

    /// <summary>True while a past Execution, opened from History, is on show.</summary>
    public bool IsPast => Execution is not null && Execution.Id != Latest?.Id;

    /// <summary>A progress report, the end of a Pass, or the Execution loaded at start: it is the most recent and goes on show.</summary>
    public (ShownExecution Shown, bool NewList) Report(Execution execution)
    {
        // A snapshot can arrive after the final result of its Pass; keep the one with the most progress.
        if (Latest is { Result: not null } latest && latest.Id == execution.Id && execution.Result is null
            && latest.Passes.Count == execution.Passes.Count) return (this, false);
        return (this with { Latest = execution, Execution = execution }, Latest?.Id != execution.Id);
    }

    /// <summary>Opens an Execution from History: an older one as a past Execution, the most recent as usual.</summary>
    public (ShownExecution Shown, bool NewList) OpenPast(Execution execution) =>
        execution.Id == Latest?.Id ? ShowLatest() : (this with { Execution = execution }, false);

    /// <summary>Goes back from a past Execution to the most recent.</summary>
    public (ShownExecution Shown, bool NewList) ShowLatest() => (this with { Execution = Latest }, false);

    /// <summary>
    /// Executions were deleted. A past Execution on show stays while it exists; else the new most recent goes on show. The marks are
    /// always made again: the most recent may be an older one now.
    /// </summary>
    /// <param name="newLatest">The most recent Execution now; null when none is left.</param>
    /// <param name="remaining">The ids of the Job's Executions that are left.</param>
    public (ShownExecution Shown, bool NewList) Deleted(Execution? newLatest, IEnumerable<long> remaining)
    {
        if (newLatest is null) return (this with { Latest = null, Execution = null }, true);
        if (IsPast && Execution!.Id != newLatest.Id && remaining.Contains(Execution.Id)) return (this with { Latest = newLatest }, true);
        return (Report(newLatest).Shown, true);
    }

    /// <summary>The clock ticked: the running times move on.</summary>
    public ShownExecution Tick() => this with { Now = Clock.GetUtcNow() };

    // The band, from the Execution on show, the stop request and the clock.

    public bool HasExecution => Execution is not null;
    public string ExecutionTitle => $"Execution {Execution?.Number}";

    /// <summary>True while a Pass of the most recent Execution runs.</summary>
    public bool InProgress => Latest is { Result: null };

    /// <summary>The Target as the server reported it when the latest Pass connected.</summary>
    public string TargetText => Execution?.Passes is [.., var pass] ? $"{pass.ServerName}, {pass.DatabaseName}" : "";

    public string PastText =>
        $"You are looking at Execution {Execution?.Number}, a past Execution. Only the most recent Execution can be resumed or rerun.";

    public string ShowLatestText => $"Show Execution {Latest?.Number}";

    public string ResultText => ResultTextOf(Execution);
    public string ResultKey => KeyOf(Execution);

    /// <summary>The result of an Execution as text, or In progress.</summary>
    internal static string ResultTextOf(Execution? execution) => execution?.Result is { } result ? $"{result}" : "In progress";

    /// <summary>The status style tag of an Execution's result: Never, Running, or the result.</summary>
    internal static string KeyOf(Execution? execution) =>
        execution switch { null => "Never", { Result: { } result } => $"{result}", _ => "Running" };

    public int Running => Count(ScriptStatus.Running);
    public int Queued => Count(ScriptStatus.Queued);
    public int Succeeded => Count(ScriptStatus.Succeeded);
    public int Failed => Count(ScriptStatus.Failed);
    public int Cancelled => Count(ScriptStatus.Cancelled);

    private int Count(ScriptStatus status) => Execution?.Count(status) ?? 0;

    private static int FinishedOf(Execution execution) =>
        execution.Count(ScriptStatus.Succeeded) + execution.Count(ScriptStatus.Failed) + execution.Count(ScriptStatus.Cancelled);

    private static double ProgressOf(Execution? execution) =>
        execution is null || execution.Scripts.Count == 0 ? 0 : 100.0 * FinishedOf(execution) / execution.Scripts.Count;

    public double Progress => ProgressOf(Execution);
    public string ProgressPercentText => $"{Progress:0}%";
    public string ProgressText => $"{(Execution is null ? 0 : FinishedOf(Execution))} of {Execution?.Scripts.Count ?? 0} Scripts finished";

    /// <summary>
    /// The stopping notice while a Pass ends after Cancel, Force stop, or a failure with Stop on first failure; else empty.
    /// </summary>
    public string StoppingText =>
        Execution is not { Result: null } execution ? ""
        : StopRequest ?? (execution.Settings.StopOnFailure
            && execution.LatestPassScripts.FirstOrDefault(s => s.Status == ScriptStatus.Failed) is { } failure
                ? $"Stopping because {failure.Path} failed…"
                : "");

    public bool IsStopping => StoppingText.Length > 0;

    /// <summary>The status colour of the stopping notice: Cancelled after Cancel, else Failed.</summary>
    public string StoppingKey => StopRequest == JobItem.Cancelling ? nameof(ScriptStatus.Cancelled) : nameof(ScriptStatus.Failed);

    public string StoppingTip => StopRequest switch
    {
        JobItem.Cancelling => "You cancelled the Pass: no new Script starts, running Scripts finish and queued Scripts are Cancelled",
        JobItem.ForceStopping => "You force stopped the Pass: running Scripts are cancelled on the server and fail, and queued Scripts are Cancelled",
        _ => "Stop on first failure is on: no new Script starts, running Scripts finish and queued Scripts are Cancelled",
    };

    public string PassText => Execution?.Passes is [.., var pass]
        ? $"Pass {pass.Number}: {PassItem.KindText(pass.Kind)}, started {Clock.Local(pass.StartedAt):HH:mm:ss} by {pass.OsUser} as {pass.ServerLogin}"
        : "";

    public string SettingsText => Execution?.Settings is { } s ? $"Recorded at start: {SettingsTab.Summary(s)}" : "";

    public string ThreadsTip => $"Scripts start in run order. With {Execution?.Settings.Threads} threads, a later Script can start before an earlier one finishes.";

    /// <summary>How long the latest Pass has run, or how long it took.</summary>
    public string PassTimeText => Execution?.Passes is [.., var pass] ? ScriptItem.Format(End(Execution) - pass.StartedAt) : "";

    /// <summary>Time from the start of the first Pass to now, or to the end of the latest Pass.</summary>
    public string ExecutionTimeText => Execution?.Passes is [var first, ..] ? ScriptItem.Format(End(Execution) - first.StartedAt) : "";

    /// <summary>Now while the Pass runs; else when the last Script of the latest Pass finished.</summary>
    private DateTimeOffset End(Execution execution) => execution.Result is null
        ? Now
        : HistoryItem.End(execution.LatestPassScripts, execution.LatestPass.StartedAt);

    /// <summary>The result, the counts per status and the total duration, once the Pass has ended; else empty.</summary>
    public string SummaryText => Execution?.Result is { } result
        ? $"{ExecutionTitle} {result}: {Succeeded} Succeeded, {Failed} Failed, {Cancelled} Cancelled. Total duration {ExecutionTimeText}."
        : "";

    public bool HasSummary => Execution?.Result is not null;

    // The job list line, from the most recent Execution. The Job puts the folder state first.

    public string ListStatus => Latest switch
    {
        null => "Not executed yet",
        { Result: { } result } => $"{result}",
        { } running => $"Pass {running.Passes.Count}, {ProgressOf(running):0}%",
    };

    public string ListKey => KeyOf(Latest);

    public string ListWhen => Latest?.Passes is not [var first, ..] ? ""
        : InProgress ? "Now"
        : Clock.Local(first.StartedAt) is var started && started.Date == Clock.GetLocalNow().Date ? $"{started:HH:mm}"
        : $"{Clock.Local(first.StartedAt):d MMM}";
}

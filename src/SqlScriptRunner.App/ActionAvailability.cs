using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>
/// Which Job actions are available now. Each action property is the reason it is unavailable, as its tooltip shows it, or null when it
/// is available. Built from the Job's state each time it is read.
/// </summary>
public sealed record ActionAvailability
{
    public const string PastUnavailable = "Unavailable: this is a past Execution. Only the most recent Execution can be resumed or rerun.";

    private const string Busy = "Unavailable while a Pass is in progress.";

    /// <summary>The Job's most recent Execution; null before the first.</summary>
    public Execution? Latest { get; init; }

    /// <summary>The Execution tab shows a past Execution, opened from History.</summary>
    public bool IsPast { get; init; }

    /// <summary>A Pass of this app is starting or running: from Start, Resume or Rerun selected until it ends.</summary>
    public bool Starting { get; init; }

    /// <summary><see cref="JobItem.Cancelling"/> or <see cref="JobItem.ForceStopping"/> after the user stops the Pass; else null.</summary>
    public string? StopRequest { get; init; }

    /// <summary>Why Start cannot use the saved Job; else null.</summary>
    public string? SetupReason { get; init; }

    /// <summary>The Scripts selected on the Execution tab.</summary>
    public IEnumerable<Script> Selected { get; init; } = [];

    /// <summary>The Execution selected on the History tab; else null.</summary>
    public Execution? SelectedHistory { get; init; }

    /// <summary>The number of Executions on the History tab.</summary>
    public int HistoryCount { get; init; }

    private bool InProgress => Starting || Latest is { Result: null };

    private bool SelectedIsLatest => SelectedHistory?.Id == Latest?.Id;

    private static bool IsRerunnable(Script script) => script.Status is ScriptStatus.Failed or ScriptStatus.Cancelled;

    /// <summary>The selected Scripts that Rerun selected runs: the Failed and Cancelled ones.</summary>
    public IReadOnlyList<string> RerunPaths => Selected.Where(IsRerunnable).Select(s => s.Path).ToList();

    public string? Start => InProgress ? Busy : SetupReason;

    public string? Delete => InProgress ? Busy : null;

    // Also while the Pass signs in, validates or asks about the same Target: then it stops before it records anything.
    public string? Cancel => IsPast ? PastUnavailable
        : !InProgress ? "Unavailable: no Pass is in progress."
        : StopRequest is not null ? "Unavailable: the Pass is already stopping."
        : null;

    public string? ForceStop => IsPast ? PastUnavailable
        : !InProgress ? "Unavailable: no Pass is in progress."
        : StopRequest == JobItem.ForceStopping ? "Unavailable: the Pass is already force stopping."
        : null;

    // Resume and Rerun selected: only on the most recent Execution, which is the one shown, after it has Failed or Cancelled Scripts.
    public string? Resume => IsPast ? PastUnavailable
        : InProgress ? Busy
        : Latest is null ? "Unavailable: the Job has not been executed yet."
        : !Latest.Scripts.Any(IsRerunnable) ? "Unavailable: no Script of the most recent Execution failed or was cancelled."
        : null;

    public string? RerunSelected => Resume ?? (RerunPaths.Count == 0
        ? "Unavailable: select one or more Failed or Cancelled Scripts. Use Ctrl or Shift to select more than one."
        : null);

    // A past Execution replaces the one on show, so it opens only while no Pass runs.
    public string? OpenExecution => SelectedHistory is null ? "Unavailable: select an Execution."
        : !SelectedIsLatest && InProgress ? Busy
        : null;

    // A Pass that is starting can resume the most recent Execution, so it is kept until the Pass has started.
    public string? DeleteExecution => SelectedHistory is null ? "Unavailable: select an Execution."
        : SelectedHistory.Result is null || Starting && SelectedIsLatest ? "Unavailable while the Execution is in progress."
        : null;

    public string? DeleteAllExecutions => HistoryCount == 0 ? "Unavailable: this Job has no Execution history."
        : InProgress ? "Unavailable while a Pass is in progress. Nothing is deleted."
        : null;
}

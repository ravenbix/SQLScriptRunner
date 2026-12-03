using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>
/// Which Job actions are available now, and their tooltips. Each action property X is the reason it is unavailable, or null when it is
/// available; XTip is the tooltip: that reason, or what the action does. The Job replaces it when one of its inputs changes.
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

    /// <summary>The saved Job's Connection cannot sign in on this computer, as <see cref="Connection.Warning"/> says; else null.</summary>
    public string? ConnectionWarning { get; init; }

    /// <summary>The saved folder was not found the last time it was read.</summary>
    public bool FolderMissing { get; init; }

    /// <summary>The Setup list has a Script to run: a file that matches the pattern and is not excluded.</summary>
    public bool HasScripts { get; init; }

    /// <summary>A Validation runs: from Validate until it ends, including while the password is asked.</summary>
    public bool Validating { get; init; }

    /// <summary>The Scripts selected on the Execution tab. Read on each use, so it follows the selected rows as a Pass updates them.</summary>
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

    /// <summary>Why Validate and Start cannot use the saved Job; else null.</summary>
    private string? Setup =>
        ConnectionWarning is { } warning ? $"Unavailable: {warning}. Change the Connection to a SQL login."
        : FolderMissing ? "Unavailable: the folder is not found. Change the folder on Setup and save."
        : !HasScripts ? "Unavailable: no Script matches the file pattern. Change the pattern or the Exclusions on Setup."
        : null;

    public string? Start => InProgress ? Busy : Setup;

    public string StartTip => Start ?? "Start a new Execution with the saved values. It runs the Scripts in run order as they are on disk now.";

    public string? Delete => InProgress ? Busy : null;

    public string DeleteTip => Delete ?? "Delete this Job and all of its Execution history, after you confirm.";

    // Validate changes nothing in the database, so it is available also while a Pass runs.
    public string? Validate => Validating ? "Unavailable: a Validation is in progress." : Setup;

    public string ValidateTip => Validate ??
        "Check the Connection, the files and the syntax of each batch with the saved values. It changes nothing in the database.";

    // Also while the Pass signs in, validates or asks about the same Target: then it stops before it records anything.
    public string? Cancel => IsPast ? PastUnavailable
        : !InProgress ? "Unavailable: no Pass is in progress."
        : StopRequest is not null ? "Unavailable: the Pass is already stopping."
        : null;

    public string CancelTip => Cancel ??
        "Stop the Pass after you confirm: no new Script starts, running Scripts finish and queued Scripts are Cancelled.";

    public string? ForceStop => IsPast ? PastUnavailable
        : !InProgress ? "Unavailable: no Pass is in progress."
        : StopRequest == JobItem.ForceStopping ? "Unavailable: the Pass is already force stopping."
        : null;

    public string ForceStopTip => ForceStop ??
        "Stop the Pass now, after you confirm: running Scripts are cancelled part-way and fail, and queued Scripts are Cancelled.";

    // Resume and Rerun selected: only on the most recent Execution, which is the one shown, after it has Failed or Cancelled Scripts.
    public string? Resume => IsPast ? PastUnavailable
        : InProgress ? Busy
        : Latest is null ? "Unavailable: the Job has not been executed yet."
        : !Latest.Scripts.Any(IsRerunnable) ? "Unavailable: no Script of the most recent Execution failed or was cancelled."
        : null;

    public string ResumeTip => Resume ??
        "Run the Failed and Cancelled Scripts again in a new Pass, with the script list, Connection, database and settings that this " +
        "Execution recorded. Succeeded Scripts do not run again.";

    public string? RerunSelected => Resume ?? (RerunPaths.Count == 0
        ? "Unavailable: select one or more Failed or Cancelled Scripts. Use Ctrl or Shift to select more than one."
        : null);

    public string RerunSelectedTip
    {
        get
        {
            var n = RerunPaths.Count;
            return RerunSelected ??
                $"Run the {n} selected Failed or Cancelled {HistoryItem.Plural(n, "Script")} again in a new Pass, with the values that this Execution recorded.";
        }
    }

    // A past Execution replaces the one on show, so it opens only while no Pass runs.
    public string? OpenExecution => SelectedHistory is null ? "Unavailable: select an Execution."
        : !SelectedIsLatest && InProgress ? Busy
        : null;

    public string OpenExecutionTip => OpenExecution ??
        "Open this Execution on the Execution tab, with every Script, Attempt and message. A double-click also opens it.";

    public string? ExportCsv => SelectedHistory is null ? "Unavailable: select an Execution." : null;

    public string ExportCsvTip => ExportCsv ?? "Export every Pass and Attempt of this Execution to a CSV file, to share it.";

    // A Pass that is starting can resume the most recent Execution, so it is kept until the Pass has started.
    public string? DeleteExecution => SelectedHistory is null ? "Unavailable: select an Execution."
        : SelectedHistory.Result is null || Starting && SelectedIsLatest ? "Unavailable while the Execution is in progress."
        : null;

    public string DeleteExecutionTip => DeleteExecution ??
        "Delete the history of this Execution, after you confirm. The target database does not change.";

    public string? DeleteAllExecutions => HistoryCount == 0 ? "Unavailable: this Job has no Execution history."
        : InProgress ? "Unavailable while a Pass is in progress. Nothing is deleted."
        : null;

    public string DeleteAllExecutionsTip => DeleteAllExecutions ??
        "Delete the history of every Execution of this Job, after you confirm. The Job stays.";
}

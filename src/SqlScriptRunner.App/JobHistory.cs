using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

// The History tab, a past Execution on the Execution tab, and the summary when a Pass ends (US-8, US-9).
public sealed partial class JobItem
{
    // The Job's most recent Execution. It is the one on show unless IsPast.
    private Execution? current;

    public const string PastUnavailable = "Unavailable: this is a past Execution. Only the most recent Execution can be resumed or rerun.";

    /// <summary>True while the Execution tab shows a past Execution, opened from History.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PastText), nameof(ShowLatestText), nameof(ResumeTip), nameof(RerunSelectedTip), nameof(CancelTip),
        nameof(ForceStopTip))]
    [NotifyCanExecuteChangedFor(nameof(ResumeCommand), nameof(RerunSelectedCommand), nameof(CancelCommand), nameof(ForceStopCommand))]
    public partial bool IsPast { get; private set; }

    public string PastText =>
        $"You are looking at Execution {Execution?.Number}, a past Execution. Only the most recent Execution can be resumed or rerun.";

    public string ShowLatestText => $"Show Execution {current?.Number}";

    [RelayCommand]
    private void ShowLatest()
    {
        if (current is not null) Show(current);
    }

    /// <summary>The result, the counts per status and the total duration, once the Pass has ended; else empty.</summary>
    public string SummaryText => Execution?.Result is { } result
        ? $"{ExecutionTitle} {result}: {Succeeded} Succeeded, {Failed} Failed, {Cancelled} Cancelled. Total duration {ExecutionTimeText}."
        : "";

    public bool HasSummary => Execution?.Result is not null;

    /// <summary>Every Execution of the Job, newest first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HistoryHeader), nameof(HasHistory), nameof(DeleteAllTip))]
    [NotifyCanExecuteChangedFor(nameof(DeleteAllExecutionsCommand))]
    public partial IReadOnlyList<HistoryItem> History { get; private set; } = [];

    public string HistoryHeader => $"History ({History.Count})";
    public bool HasHistory => History.Count > 0;

    /// <summary>The Execution whose Passes the History tab shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenExecutionTip), nameof(DeleteExecutionTip))]
    [NotifyCanExecuteChangedFor(nameof(OpenExecutionCommand), nameof(ExportCsvCommand), nameof(DeleteExecutionCommand))]
    public partial HistoryItem? SelectedHistory { get; set; }

    /// <summary>Why the last export or delete on the History tab failed; else null.</summary>
    [ObservableProperty] public partial string? HistoryError { get; private set; }

    private void LoadHistory()
    {
        var selected = SelectedHistory?.Execution.Id;
        History = owner.Runner.Executions(Job.Id).Select(e => new HistoryItem(e)).ToList();
        SelectedHistory = History.FirstOrDefault(e => e.Execution.Id == selected) ?? History.FirstOrDefault();
    }

    // A new Execution, or a Pass that starts or ends, changes the History.
    partial void OnExecutionChanged(Execution? value)
    {
        if (value is not null && (History.FirstOrDefault(e => e.Execution.Id == value.Id) is not { } item || item.Execution.Result != value.Result))
            LoadHistory();
        NotifyHistory();
    }

    partial void OnPassChanged(ActivePass? value) => NotifyHistory();

    private void NotifyHistory()
    {
        foreach (var name in new[] { nameof(OpenExecutionTip), nameof(DeleteExecutionTip), nameof(DeleteAllTip), nameof(PastText) }) OnPropertyChanged(name);
        OpenExecutionCommand.NotifyCanExecuteChanged();
        DeleteExecutionCommand.NotifyCanExecuteChanged();
        DeleteAllExecutionsCommand.NotifyCanExecuteChanged();
    }

    private bool IsCurrent(HistoryItem item) => item.Execution.Id == current?.Id;

    // A past Execution replaces the one on show, so it opens only while no Pass runs.
    private bool CanOpenExecution() => SelectedHistory is { } item && (IsCurrent(item) || !Starting && !InProgress);

    public string OpenExecutionTip => SelectedHistory is null ? "Unavailable: select an Execution."
        : CanOpenExecution() ? "Open this Execution on the Execution tab, with every Script, Attempt and message. A double-click also opens it."
        : "Unavailable while a Pass is in progress.";

    [RelayCommand(CanExecute = nameof(CanOpenExecution))]
    private void OpenExecution()
    {
        if (SelectedHistory is { } item) OpenHistory(item);
    }

    /// <summary>Opens the Execution on the Execution tab: the most recent as usual, an older one as a past Execution.</summary>
    public void OpenHistory(HistoryItem item)
    {
        owner.JobTab = MainViewModel.ExecutionTab;
        if (IsCurrent(item))
        {
            if (IsPast) Show(current!);
            return;
        }
        if (owner.Runner.GetExecution(item.Execution.Id) is not { } past) return;
        Display(past);
        IsPast = true;
    }

    public string ExportCsvTip => SelectedHistory is null ? "Unavailable: select an Execution."
        : "Export every Pass and Attempt of this Execution to a CSV file, to share it.";

    [RelayCommand(CanExecute = nameof(CanExportCsv))]
    private async Task ExportCsv()
    {
        var item = SelectedHistory!;
        var invalid = Path.GetInvalidFileNameChars();
        var name = string.Concat($"{Name} - Execution {item.Execution.Number}.csv".Select(c => invalid.Contains(c) ? '_' : c));
        if (await owner.AskSaveCsv(name) is not { } path) return;
        try
        {
            var csv = await Task.Run(() => owner.Runner.ExportCsv(item.Execution.Id));
            await File.WriteAllTextAsync(path, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)); // the BOM lets Excel read UTF-8
            HistoryError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            HistoryError = $"The CSV file was not written. {ex.Message}";
        }
    }

    private bool CanExportCsv() => SelectedHistory is not null;

    // A Pass that is starting can resume the most recent Execution, so it is kept until the Pass has started.
    private bool CanDeleteExecution() => SelectedHistory is { } item && item.Execution.Result is not null && !(Starting && IsCurrent(item));

    public string DeleteExecutionTip => SelectedHistory is null ? "Unavailable: select an Execution."
        : !CanDeleteExecution() ? "Unavailable while the Execution is in progress."
        : "Delete the history of this Execution, after you confirm. The target database does not change.";

    [RelayCommand(CanExecute = nameof(CanDeleteExecution))]
    private async Task DeleteExecution()
    {
        var item = SelectedHistory!;
        if (!await owner.AskConfirm($"Delete the history of Execution {item.Execution.Number} of {Name}? This cannot be undone.")) return;
        Deleted(() => owner.Runner.DeleteExecution(item.Execution.Id));
    }

    private bool CanDeleteAllExecutions() => History.Count > 0 && !Starting && !InProgress;

    public string DeleteAllTip => History.Count == 0 ? "Unavailable: this Job has no Execution history."
        : Starting || InProgress ? "Unavailable while a Pass is in progress. Nothing is deleted."
        : "Delete the history of every Execution of this Job, after you confirm. The Job stays.";

    [RelayCommand(CanExecute = nameof(CanDeleteAllExecutions))]
    private async Task DeleteAllExecutions()
    {
        var n = History.Count;
        if (!await owner.AskConfirm($"Delete the history of all {HistoryItem.Count(n, "Execution")} of {Name}? This cannot be undone.")) return;
        Deleted(() => owner.Runner.DeleteExecutions(Job.Id));
    }

    /// <summary>Deletes, then shows the History and the most recent Execution as they are now. The core refuses an Execution in progress.</summary>
    private void Deleted(Action delete)
    {
        try
        {
            delete();
            HistoryError = null;
        }
        catch (InvalidOperationException ex)
        {
            HistoryError = ex.Message;
            return;
        }
        var shown = Execution?.Id;
        current = owner.Runner.LastExecution(Job.Id);
        LoadHistory();
        if (current is null)
        {
            IsPast = false;
            SelectedScript = null;
            SelectedScripts = [];
            Scripts = [];
            Execution = null;
        }
        else if (!IsPast || shown == current.Id || History.All(e => e.Execution.Id != shown)) Show(current);
        ShowNewMarks(); // the most recent Execution may be an older one now
        foreach (var name in new[] { nameof(ListStatus), nameof(ListKey), nameof(ListWhen), nameof(InProgress), nameof(ShowLatestText) })
            OnPropertyChanged(name);
    }
}

/// <summary>An Execution on the History tab, with its Passes.</summary>
public sealed class HistoryItem(Execution execution)
{
    public Execution Execution { get; } = execution;

    public string Title => $"Execution {Execution.Number}";
    public string ResultText => Execution.Result is { } result ? $"{result}" : "In progress";
    public string ResultKey => JobItem.KeyOf(Execution);

    private DateTimeOffset Started => Execution.Passes[0].StartedAt;

    /// <summary>Every Attempt of every Script.</summary>
    private IEnumerable<Script> Attempts => Execution.Scripts.SelectMany(s => s.EarlierAttempts.Append(s));

    /// <summary>The start, and the time to the end of the last Script.</summary>
    public string WhenText => $"{Started.ToLocalTime():d MMM yyyy, HH:mm}, " +
        (Execution.Result is null ? "in progress" : $"took {ScriptItem.Format(End(Attempts, Started) - Started)}");

    public string PassesTitle => $"Passes of {Title}";

    public string SummaryText => Execution.LatestPass is var last
        ? $"Target {last.ServerName}, {last.DatabaseName}. Started {Started.ToLocalTime():d MMM yyyy, HH:mm:ss}. " +
          $"{Count(Execution.Passes.Count, "Pass", "Passes")}, {Count(Execution.Scripts.Count, "Script")}."
        : "";

    /// <summary>The number of Scripts in each status, by their latest Attempt; statuses with none are left out.</summary>
    public IReadOnlyList<StatusCount> Counts =>
    [
        .. new[] { ScriptStatus.Running, ScriptStatus.Queued, ScriptStatus.Succeeded, ScriptStatus.Failed, ScriptStatus.Cancelled }
            .Select(status => (status, n: Execution.Count(status)))
            .Where(c => c.n > 0)
            .Select(c => new StatusCount($"{c.status}", $"{c.status} {c.n}")),
    ];

    public IReadOnlyList<PassItem> Passes =>
        [.. Execution.Passes.Select(p => new PassItem(p, Attempts.Where(a => a.Pass == p.Number).ToList()))];

    /// <summary>When the last of the Attempts finished, or <paramref name="start"/> when none has.</summary>
    internal static DateTimeOffset End(IEnumerable<Script> attempts, DateTimeOffset start) =>
        attempts.Select(a => a.StartedAt + a.Duration).OfType<DateTimeOffset>().DefaultIfEmpty(start).Max();

    internal static string Count(int n, string one, string? many = null) => $"{n} {Plural(n, one, many)}";

    /// <summary>The word for <paramref name="n"/> things: <paramref name="one"/>, else <paramref name="many"/> or one with "s".</summary>
    internal static string Plural(int n, string one, string? many = null) => n == 1 ? one : many ?? one + "s";
}

/// <summary>A Pass of an Execution on the History tab.</summary>
/// <param name="attempts">The Attempts that the Pass made.</param>
public sealed class PassItem(Pass pass, IReadOnlyList<Script> attempts)
{
    public string Title => $"Pass {pass.Number}: {KindText(pass.Kind)}";

    internal static string KindText(PassKind kind) => kind == PassKind.RerunSelected ? "Rerun selected" : $"{kind}";
    public string OutcomeText => pass.Result is { } result ? $"{result}" : "In progress";
    public string OutcomeKey => pass.Result is { } result ? $"{result}" : "Running";
    public string DurationText => pass.Result is null ? "" : ScriptItem.Format(HistoryItem.End(attempts, pass.StartedAt) - pass.StartedAt);

    public string Detail =>
        $"Started {pass.StartedAt.ToLocalTime():HH:mm:ss} by {pass.OsUser} as {pass.ServerLogin}, {HistoryItem.Count(attempts.Count, "Script")}";
}

/// <summary>The number of Scripts in a status, with the status as the style tag.</summary>
public sealed record StatusCount(string Key, string Text);

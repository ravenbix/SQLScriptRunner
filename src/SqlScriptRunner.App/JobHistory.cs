using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

// The History tab and a past Execution on the Execution tab (US-8, US-9).
public sealed partial class JobItem
{
    [RelayCommand]
    private void ShowLatest() => Apply(Shown.ShowLatest());

    /// <summary>Every Execution of the Job, newest first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HistoryHeader), nameof(HasHistory))]
    public partial IReadOnlyList<HistoryItem> History { get; private set; } = [];

    partial void OnHistoryChanged(IReadOnlyList<HistoryItem> value) => NotifyActions();

    public string HistoryHeader => $"History ({History.Count})";
    public bool HasHistory => History.Count > 0;

    /// <summary>The Execution whose Passes the History tab shows.</summary>
    [ObservableProperty]
    public partial HistoryItem? SelectedHistory { get; set; }

    partial void OnSelectedHistoryChanged(HistoryItem? value) => NotifyActions();

    /// <summary>Why the last export or delete on the History tab failed; else null.</summary>
    [ObservableProperty] public partial string? HistoryError { get; private set; }

    private void LoadHistory()
    {
        var selected = SelectedHistory?.Execution.Id;
        History = owner.Runner.Executions(Job.Id).Select(e => new HistoryItem(e, owner.Clock)).ToList();
        SelectedHistory = History.FirstOrDefault(e => e.Execution.Id == selected) ?? History.FirstOrDefault();
    }

    private bool CanOpenExecution() => Actions.OpenExecution is null;

    [RelayCommand(CanExecute = nameof(CanOpenExecution))]
    private void OpenExecution()
    {
        if (SelectedHistory is { } item) OpenHistory(item);
    }

    /// <summary>Opens the Execution on the Execution tab: the most recent as usual, an older one as a past Execution.</summary>
    public void OpenHistory(HistoryItem item)
    {
        owner.JobTab = MainViewModel.ExecutionTab;
        // The most recent is on hand; an older one is read with its messages.
        var execution = item.Execution.Id == Shown.Latest?.Id ? item.Execution : owner.Runner.GetExecution(item.Execution.Id);
        if (execution is not null) Apply(Shown.OpenPast(execution));
    }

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

    private bool CanExportCsv() => Actions.ExportCsv is null;

    private bool CanDeleteExecution() => Actions.DeleteExecution is null;

    [RelayCommand(CanExecute = nameof(CanDeleteExecution))]
    private async Task DeleteExecution()
    {
        var item = SelectedHistory!;
        if (!await owner.AskConfirm(new($"Delete the history of Execution {item.Execution.Number} of {Name}? This cannot be undone.", "Delete", "Keep"))) return;
        Deleted(() => owner.Runner.DeleteExecution(item.Execution.Id));
    }

    private bool CanDeleteAllExecutions() => Actions.DeleteAllExecutions is null;

    [RelayCommand(CanExecute = nameof(CanDeleteAllExecutions))]
    private async Task DeleteAllExecutions()
    {
        var n = History.Count;
        if (!await owner.AskConfirm(new($"Delete the history of all {HistoryItem.Count(n, "Execution")} of {Name}? This cannot be undone.", "Delete", "Keep"))) return;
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
        LoadHistory();
        Apply(Shown.Deleted(owner.Runner.LastExecution(Job.Id), History.Select(e => e.Execution.Id)));
    }
}

/// <summary>An Execution on the History tab, with its Passes.</summary>
public sealed class HistoryItem(Execution execution, TimeProvider clock)
{
    public Execution Execution { get; } = execution;

    public string Title => $"Execution {Execution.Number}";
    public string ResultText => ShownExecution.ResultTextOf(Execution);
    public string ResultKey => ShownExecution.KeyOf(Execution);

    private DateTimeOffset Started => Execution.Passes[0].StartedAt;

    /// <summary>Every Attempt of every Script.</summary>
    private IEnumerable<Script> Attempts => Execution.Scripts.SelectMany(s => s.EarlierAttempts.Append(s));

    /// <summary>The start, and the time to the end of the last Script.</summary>
    public string WhenText => $"{clock.Local(Started):d MMM yyyy, HH:mm}, " +
        (Execution.Result is null ? "in progress" : $"took {ScriptItem.Format(End(Attempts, Started) - Started)}");

    public string PassesTitle => $"Passes of {Title}";

    public string SummaryText => Execution.LatestPass is var last
        ? $"Target {last.ServerName}, {last.DatabaseName}. Started {clock.Local(Started):d MMM yyyy, HH:mm:ss}. " +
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
        [.. Execution.Passes.Select(p => new PassItem(p, Attempts.Where(a => a.Pass == p.Number).ToList(), clock))];

    /// <summary>When the last of the Attempts finished, or <paramref name="start"/> when none has.</summary>
    internal static DateTimeOffset End(IEnumerable<Script> attempts, DateTimeOffset start) =>
        attempts.Select(a => a.StartedAt + a.Duration).OfType<DateTimeOffset>().DefaultIfEmpty(start).Max();

    internal static string Count(int n, string one, string? many = null) => $"{n} {Plural(n, one, many)}";

    /// <summary>The word for <paramref name="n"/> things: <paramref name="one"/>, else <paramref name="many"/> or one with "s".</summary>
    internal static string Plural(int n, string one, string? many = null) => n == 1 ? one : many ?? one + "s";
}

/// <summary>A Pass of an Execution on the History tab.</summary>
/// <param name="attempts">The Attempts that the Pass made.</param>
public sealed class PassItem(Pass pass, IReadOnlyList<Script> attempts, TimeProvider clock)
{
    public string Title => $"Pass {pass.Number}: {KindText(pass.Kind)}";

    internal static string KindText(PassKind kind) => kind == PassKind.RerunSelected ? "Rerun selected" : $"{kind}";
    public string OutcomeText => pass.Result is { } result ? $"{result}" : "In progress";
    public string OutcomeKey => pass.Result is { } result ? $"{result}" : "Running";
    public string DurationText => pass.Result is null ? "" : ScriptItem.Format(HistoryItem.End(attempts, pass.StartedAt) - pass.StartedAt);

    public string Detail =>
        $"Started {clock.Local(pass.StartedAt):HH:mm:ss} by {pass.OsUser} as {pass.ServerLogin}, {HistoryItem.Count(attempts.Count, "Script")}";
}

/// <summary>The number of Scripts in a status, with the status as the style tag.</summary>
public sealed record StatusCount(string Key, string Text);

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SQLScriptRunner.Engine;

namespace SQLScriptRunner.ViewModels;

/// <summary>
/// The Validate panel of one Job: the check in progress, then the results. The result is not stored in the Workspace.
/// </summary>
// shortcut: the local phase only, so each result says "Syntax not checked". The server phase is ticket #66.
public partial class ValidateViewModel(
    Job job, Func<Job, Action<int, int>, CancellationToken, ValidateReport> localPhase, Action close,
    Action<ValidateViewModel> completed) : ViewModelBase
{
    private CancellationTokenSource? _cancel;
    private DateTime _checkedAt;

    public string Phase => "Local phase";

    [ObservableProperty]
    public partial bool IsChecking { get; private set; }

    /// <summary>"Script n of N" during the check.</summary>
    [ObservableProperty]
    public partial string Progress { get; private set; } = "";

    /// <summary>The result of the last complete check. A cancel keeps it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Totals), nameof(Rows), nameof(HasResults))]
    public partial ValidateReport? Report { get; private set; }

    /// <summary>The "Errors" counter is on: the list shows only the Validate errors.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Rows))]
    public partial bool ErrorsOnly { get; set; }

    /// <summary>The "Warnings" counter is on: the list shows only the Validate warnings.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Rows))]
    public partial bool WarningsOnly { get; set; }

    /// <summary>One inline message: a cancel, a failure of the check, or a failure of Open in editor.</summary>
    [ObservableProperty]
    public partial string? Message { get; private set; }

    public bool HasResults => Report is { Results.Count: > 0 };

    public string? Totals => Report switch
    {
        null => null,
        { Results.Count: 0 } => string.Create(CultureInfo.CurrentCulture, $"No findings in {Report.ScriptsChecked:N0} Scripts"),
        _ => string.Create(
            CultureInfo.CurrentCulture, $"{Report.ScriptsChecked:N0} Scripts checked, {Report.ScriptsWithErrors:N0} with errors.")
            + (Report.ErrorCount > 0 ? " The Run cannot start." : ""),
    };

    /// <summary>The results in Script order, with the filter of the counter that is on.</summary>
    public IReadOnlyList<ValidateResult> Rows =>
        Report is null ? [] : ErrorsOnly || WarningsOnly ? [.. Report.Results.Where(r => r.IsError == ErrorsOnly)] : Report.Results;

    /// <summary>The status line of the Run view, for example "Validate 14:02: 3 errors, 2 warnings".</summary>
    public string? StatusLine => Report is null
        ? null
        : string.Create(
            CultureInfo.CurrentCulture,
            $"Validate {_checkedAt:HH:mm}: {Count(Report.ErrorCount, "error")}, {Count(Report.WarningCount, "warning")}");

    /// <summary>All results as text, without the filter: the totals, then one line for each result with tabs between the parts.</summary>
    public string CopyText => Report is null
        ? ""
        : string.Join(
            Environment.NewLine,
            Report.Results.Select(r => $"{(r.IsError ? "Error" : "Warning")}\t{r.Location}\t{r.Message}")
                .Prepend("Syntax not checked").Prepend(Totals));

    /// <summary>Does the check. "Validate again" is the same command.</summary>
    [RelayCommand]
    private async Task Check()
    {
        var cancel = _cancel = new CancellationTokenSource();
        Message = null;
        Progress = "";
        ErrorsOnly = WarningsOnly = false;
        IsChecking = true;
        try
        {
            // The check reads each file: not on the UI thread.
            var report = await Task.Run(() => localPhase(
                job,
                (n, count) => Dispatcher.UIThread.Post(() =>
                {
                    if (_cancel == cancel)
                        Progress = string.Create(CultureInfo.CurrentCulture, $"Script {n:N0} of {count:N0}");
                }),
                cancel.Token));
            cancel.Token.ThrowIfCancellationRequested();
            _checkedAt = DateTime.Now;
            Report = report;
            completed(this);
        }
        catch (OperationCanceledException)
        {
            Message = "Validate was cancelled.";
        }
        catch (Exception e)
        {
            Message = $"Validate failed: {e.Message}";
        }
        finally
        {
            IsChecking = false;
            _cancel = null;
            cancel.Dispose();
        }
    }

    [RelayCommand]
    private void Cancel() => _cancel?.Cancel();

    /// <summary>Closes the modal. A check in progress stops.</summary>
    [RelayCommand]
    private void Close()
    {
        if (IsChecking)
            Cancel();
        close();
    }

    /// <summary>Opens the Script of a result with <paramref name="launch"/>, which gives false when no program opened the file.</summary>
    public async Task OpenInEditor(ValidateResult result, Func<string, Task<bool>> launch)
    {
        // shortcut: the path of a result is in Unicode NFC. A file with a name in a different form is "not found" on a file
        // system that keeps the form. Keep the path of discovery in the result when that becomes a problem.
        var path = Path.GetFullPath(Path.Combine(job.ScriptFolder, result.Path!));
        Message = !File.Exists(path) ? $"File not found: {path}"
            : await launch(path) ? null
            : "No program opened the file. Set a default program for .sql files.";
    }

    partial void OnErrorsOnlyChanged(bool value)
    {
        if (value)
            WarningsOnly = false; // one counter at a time
    }

    partial void OnWarningsOnlyChanged(bool value)
    {
        if (value)
            ErrorsOnly = false;
    }

    private static string Count(int count, string noun) =>
        string.Create(CultureInfo.CurrentCulture, $"{count:N0} {noun}{(count == 1 ? "" : "s")}");
}

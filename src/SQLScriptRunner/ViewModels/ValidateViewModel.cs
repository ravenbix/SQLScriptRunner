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
/// The Validate panel of one Job: the check in progress with its inline sign-in, then the results.
/// The result is not stored in the Workspace. <paramref name="only"/>: the scope of a Resume (see <see cref="Validate.Local"/>).
/// </summary>
public partial class ValidateViewModel(
    Job job, Connection? connection, MainViewModel main, Func<Job, Action<int, int>, CancellationToken, IReadOnlyList<string>?, ValidateReport> localPhase,
    Func<Connection, string?, IExecutor> executor, Action<ValidateViewModel> completed, IReadOnlyList<string>? only = null) : ViewModelBase
{
    private CancellationTokenSource? _cancel;
    private DateTime _checkedAt;

    /// <summary>The sign-in connection of the server phase works, with this password. The pre-run summary keeps it for the Run.</summary>
    public event Action<string?>? SignedIn;

    [ObservableProperty]
    public partial string Phase { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPhaseVisible))]
    public partial bool IsChecking { get; private set; }

    /// <summary>The server phase waits for the sign-in.</summary>
    [ObservableProperty]
    public partial bool IsSigningIn { get; private set; }

    /// <summary>The inline password prompt of a SQL Server login. Null: no prompt shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPhaseVisible))]
    public partial PasswordPromptViewModel? SignIn { get; private set; }

    /// <summary>The phase line with its Cancel. The prompt has its own Cancel.</summary>
    public bool IsPhaseVisible => IsChecking && SignIn is null;

    /// <summary>"Script n of N" during the check.</summary>
    [ObservableProperty]
    public partial string Progress { get; private set; } = "";

    /// <summary>The result of the last complete check. A cancel keeps it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Totals), nameof(Rows), nameof(HasResults), nameof(SyntaxNotChecked))]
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

    /// <summary>The server did not check the syntax: the result is not a pass.</summary>
    public bool SyntaxNotChecked => Report is { SyntaxChecked: false };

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
                .Prepend(SyntaxNotChecked ? "Syntax not checked" : null).Prepend(Totals).Where(line => line is not null));

    /// <summary>Does the check. "Validate again" is the same command.</summary>
    [RelayCommand]
    private async Task Check()
    {
        var cancel = _cancel = new CancellationTokenSource();
        Message = null;
        Progress = "";
        Phase = "Local phase";
        ErrorsOnly = WarningsOnly = false;
        IsChecking = true;
        void ShowProgress(int n, int count) => Dispatcher.UIThread.Post(() =>
        {
            if (_cancel == cancel)
                Progress = string.Create(CultureInfo.CurrentCulture, $"Script {n:N0} of {count:N0}");
        });
        try
        {
            // The check reads each file: not on the UI thread.
            var report = await Task.Run(() => localPhase(job, ShowProgress, cancel.Token, only));
            cancel.Token.ThrowIfCancellationRequested();
            report = await ServerPhase(report, ShowProgress, cancel.Token);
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

    /// <summary>
    /// The sign-in, then the server phase on the one connection of the sign-in. With no connection the result is
    /// <paramref name="local"/>: "Syntax not checked".
    /// </summary>
    private async Task<ValidateReport> ServerPhase(ValidateReport local, Action<int, int> progress, CancellationToken cancel)
    {
        if (connection is null)
        {
            Message = "No connection: the Job has no Connection.";
            return local;
        }

        IExecutorSession? session = null;
        string? password = null;
        IsSigningIn = true;
        try
        {
            SignInResult signIn;
            // A connect in progress has no cancel: it ends at the connect timeout at the latest.
            using (cancel.Register(() =>
                   {
                       if (SignIn?.CancelCommand.CanExecute(null) == true)
                           SignIn.CancelCommand.Execute(null);
                   }))
            {
                signIn = await SignInPrompt.RunAsync(
                    main,
                    connection,
                    async typed =>
                    {
                        session = await executor(connection, typed)
                            .OpenAsync(new RunTarget(connection.Id, connection.Server, connection.Database, connection.Login));
                        password = typed;
                    },
                    show: prompt => SignIn = prompt,
                    hide: prompt =>
                    {
                        SignIn = null;
                        if (prompt.SaveError is { } error)
                            Message = $"The password was not saved: {error}";
                    });
            }

            cancel.ThrowIfCancellationRequested();
            if (session is null)
            {
                Message = signIn.Error is null ? "No connection: the sign-in was cancelled." : $"No connection: {signIn.Error}";
                return local;
            }

            SignedIn?.Invoke(password);
            Phase = "Server phase";
            Progress = "";
            IsSigningIn = false;
            var open = session;
            var report = await Task.Run(() => Validate.ServerAsync(job, local, open, progress, cancel, only), CancellationToken.None);
            if (!report.SyntaxChecked) // more important than a password that was not saved
                Message = "The connection to the server failed during the server phase.";
            return report;
        }
        finally
        {
            IsSigningIn = false;
            SignIn = null;
            if (session is { } open)
                await Task.Run(async () => await open.DisposeAsync()); // the close can wait for the network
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
        main.Dialog = null;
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

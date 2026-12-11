using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SQLScriptRunner.Engine;

namespace SQLScriptRunner.ViewModels;

/// <summary>
/// The pre-run summary of a new Run, a Resume or a rerun-failed-only: a modal in the shared dialog host. Validate starts immediately,
/// and the sign-in of its server phase is the one sign-in of the Run. Start Run is available only when Validate is complete with no
/// Validate error.
/// </summary>
public partial class PreRunViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly Func<string?, Task> _start;
    private string? _password;

    /// <param name="validate">The Validate panel of this start, on <paramref name="connection"/>. The summary starts it.</param>
    /// <param name="resume">For a Resume or a rerun-failed-only: the stored Script list of the Run and the count to run.</param>
    public PreRunViewModel(
        MainViewModel main, Job job, Connection connection, int parallelism, string? duplicateLine, Func<string?, Task> start,
        ValidateViewModel validate, string title = "Start a new Run", string? unfinishedLine = null,
        (IReadOnlyList<string> Paths, int ToRun)? resume = null)
    {
        Title = title;
        UnfinishedLine = unfinishedLine;
        _main = main;
        _start = start;
        Validate = validate;
        JobName = job.Name;
        Server = connection.Server;
        Database = connection.Database;
        Login = ConnectionsViewModel.LoginText(connection) is { Length: > 0 } login ? login : ConnectionsViewModel.AuthenticationText(connection);
        Parallelism = parallelism.ToString(CultureInfo.CurrentCulture);
        Order = JobsViewModel.OrderText(job);
        FailureMode = JobsViewModel.FailureModeText(job);
        DuplicateLine = duplicateLine;
        ShowsConfirm = connection.DisplayWarning;
        if (resume is { } stored)
            ScriptCount = string.Create(CultureInfo.CurrentCulture, $"{stored.ToRun:N0} to run, of {stored.Paths.Count:N0}");
        _ = CountScriptsAsync(job.ScriptFolder, resume?.Paths);
        // The workers of the Run sign in with the same values after this one connection works.
        validate.SignedIn += password => _password = password;
        validate.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ValidateViewModel.IsChecking) or nameof(ValidateViewModel.Report))
            {
                OnPropertyChanged(nameof(IsValidated));
                OnPropertyChanged(nameof(StartTip));
                StartCommand.NotifyCanExecuteChanged();
            }
        };
        validate.CheckCommand.Execute(null);
    }

    /// <summary>The Validate panel. It has the inline sign-in.</summary>
    public ValidateViewModel Validate { get; }

    /// <summary>Validate is complete with no Validate error. "Syntax not checked" is not a pass.</summary>
    public bool IsValidated => Validate is { IsChecking: false, Report: { SyntaxChecked: true, ErrorCount: 0 } };

    public string Title { get; }

    public string JobName { get; }

    public string Server { get; }

    public string Database { get; }

    public string Login { get; }

    /// <summary>The number of Scripts in the script folder now, or the reason that discovery did not read it.</summary>
    [ObservableProperty]
    public partial string ScriptCount { get; private set; } = "";

    public string Parallelism { get; }

    public string Order { get; }

    public string FailureMode { get; }

    public string? DuplicateLine { get; }

    /// <summary>The warning of a new Run while the Latest Run is Unfinished.</summary>
    public string? UnfinishedLine { get; }

    /// <summary>The line of a Resume for the files that were added after the Run started. They do not run.</summary>
    [ObservableProperty]
    public partial string? AddedLine { get; private set; }

    /// <summary>Display warning: the user types the database name before Start Run.</summary>
    public bool ShowsConfirm { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    [NotifyPropertyChangedFor(nameof(StartTip))]
    public partial string ConfirmText { get; set; } = "";

    public string StartTip =>
        !IsValidated ? "Start the Run. Available when Validate is complete with no Validate error."
        : ShowsConfirm && ConfirmText != Database ? "Type the database name to start"
        : "Start the Run.";

    // The typed name must be the same, case included: this is the check that the user knows the target.
    private bool CanStart() => IsValidated && (!ShowsConfirm || ConfirmText == Database);

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        _main.Dialog = null;
        var password = _password;
        _password = null;
        await _start(password);
    }

    /// <summary>Closes the summary and starts nothing. A check in progress stops.</summary>
    [RelayCommand]
    private void Cancel()
    {
        _password = null;
        Validate.CancelCommand.Execute(null);
        if (_main.Dialog == this)
            _main.Dialog = null;
    }

    // A Resume uses the stored list: discovery only counts the files that are not in it.
    private async Task CountScriptsAsync(string folder, IReadOnlyList<string>? stored)
    {
        try
        {
            var found = await Task.Run(() => ScriptDiscovery.Discover(folder).Scripts);
            if (stored is null)
            {
                ScriptCount = found.Count.ToString("N0", CultureInfo.CurrentCulture);
                return;
            }

            var known = stored.ToHashSet(StringComparer.Ordinal);
            var added = found.Count(script => !known.Contains(script.RelativePath));
            AddedLine = added switch
            {
                0 => null,
                1 => "1 file was added after this Run started. It does not run in this Run.",
                _ => string.Create(CultureInfo.CurrentCulture, $"{added:N0} files were added after this Run started. They do not run in this Run."),
            };
        }
        catch (Exception e) when (stored is null)
        {
            // Not a block: the start of the Run reads the folder again and gives the error.
            ScriptCount = e.Message;
        }
        catch (Exception)
        {
            // Not a block: a Resume does no discovery. A stored Script whose file is gone fails at pick-up.
        }
    }
}

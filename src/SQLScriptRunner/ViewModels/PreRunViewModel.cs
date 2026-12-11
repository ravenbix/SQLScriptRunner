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
/// The pre-run summary of a new Run, a Resume or a rerun-failed-only: a modal in the shared dialog host. The sign-in starts immediately, and it is the
/// same sign-in as "Test the Connection". Start Run is available only after the sign-in connection works.
/// </summary>
public partial class PreRunViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly Connection _connection;
    private readonly Func<string?, Task> _start;
    private string? _password;

    /// <param name="resume">For a Resume or a rerun-failed-only: the stored Script list of the Run and the count to run.</param>
    public PreRunViewModel(
        MainViewModel main, Job job, Connection connection, int parallelism, string? duplicateLine, Func<string?, Task> start,
        string title = "Start a new Run", string? unfinishedLine = null, (IReadOnlyList<string> Paths, int ToRun)? resume = null)
    {
        Title = title;
        UnfinishedLine = unfinishedLine;
        _main = main;
        _connection = connection;
        _start = start;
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
        _ = SignInAsync();
    }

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

    /// <summary>The password prompt of a SQL Server login. Null: no prompt is necessary now.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSigningIn))]
    public partial PasswordPromptViewModel? Prompt { get; private set; }

    /// <summary>The sign-in connection works.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    [NotifyPropertyChangedFor(nameof(CanRetry))]
    [NotifyPropertyChangedFor(nameof(StartTip))]
    public partial bool IsSignedIn { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSigningIn))]
    public partial bool IsSigningIn { get; private set; }

    /// <summary>A sign-in with no prompt is in progress.</summary>
    public bool ShowsSigningIn => IsSigningIn && Prompt is null;

    /// <summary>The message of a failed sign-in that has no prompt, or of a password that the keystore did not save.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRetry))]
    public partial string? SignInError { get; private set; }

    public string StartTip =>
        !IsSignedIn ? "Start the Run. Available after the sign-in works."
        : ShowsConfirm && ConfirmText != Database ? "Type the database name to start"
        : "Start the Run.";

    // The typed name must be the same, case included: this is the check that the user knows the target.
    private bool CanStart() => IsSignedIn && (!ShowsConfirm || ConfirmText == Database);

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        _main.Dialog = null;
        var password = _password;
        _password = null;
        await _start(password);
    }

    /// <summary>Closes the summary and starts nothing. A sign-in in progress has no effect after this.</summary>
    [RelayCommand]
    private void Cancel()
    {
        _password = null;
        if (_main.Dialog == this)
            _main.Dialog = null;
    }

    /// <summary>The same sign-in as "Test the Connection": the saved password, the prompt, or no prompt.</summary>
    [RelayCommand]
    private async Task SignInAsync()
    {
        SignInError = null;
        IsSigningIn = true;
        var result = await SignInPrompt.RunAsync(
            _main,
            _connection,
            // The workers of the Run sign in with the same values after this one connection works.
            async password =>
            {
                await _main.SignIn.TestAsync(_connection, password);
                _password = password;
            },
            show: prompt => Prompt = prompt,
            hide: prompt =>
            {
                Prompt = null;
                if (prompt.SaveError is { } error)
                    SignInError = $"The password was not saved: {error}";
            });
        IsSigningIn = false;
        if (result.Done)
            IsSignedIn = true;
        else if (_connection.AuthMode == AuthMode.Sql)
            Cancel(); // Cancel of the prompt
        else
            SignInError = result.Error;
    }

    /// <summary>Retry is for a sign-in that failed. A password that was not saved needs no Retry.</summary>
    public bool CanRetry => SignInError is not null && !IsSignedIn;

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

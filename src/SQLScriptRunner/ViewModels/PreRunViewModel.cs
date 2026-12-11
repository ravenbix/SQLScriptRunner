using System;
using System.ComponentModel;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SQLScriptRunner.Engine;

namespace SQLScriptRunner.ViewModels;

/// <summary>
/// The pre-run summary of a new Run: a modal in the shared dialog host. The sign-in starts immediately, and it is the
/// same sign-in as "Test the Connection". Start Run is available only after the sign-in connection works.
/// </summary>
public partial class PreRunViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly Connection _connection;
    private readonly Func<string?, Task> _start;
    private string? _password;

    public PreRunViewModel(
        MainViewModel main, Job job, Connection connection, int parallelism, string? duplicateLine, Func<string?, Task> start)
    {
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
        _ = CountScriptsAsync(job.ScriptFolder);

        if (connection.AuthMode == AuthMode.Sql)
        {
            Prompt = new PasswordPromptViewModel(connection.Login ?? "", SignInAsync);
            Prompt.PropertyChanged += (_, _) => StateChanged();
            _ = AfterThePromptAsync(Prompt);
        }
        else
        {
            _ = RetryAsync();
        }
    }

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

    /// <summary>The password prompt of a SQL Server login. Null: the sign-in has no prompt.</summary>
    public PasswordPromptViewModel? Prompt { get; }

    /// <summary>The sign-in section shows only when a prompt is necessary.</summary>
    public bool ShowsPrompt => Prompt is not null && !IsSignedIn;

    /// <summary>The sign-in connection works.</summary>
    [ObservableProperty]
    public partial bool IsSignedIn { get; private set; }

    /// <summary>A sign-in with no prompt is in progress.</summary>
    [ObservableProperty]
    public partial bool IsSigningIn { get; private set; }

    /// <summary>The message of a failed sign-in that has no prompt.</summary>
    [ObservableProperty]
    public partial string? SignInError { get; private set; }

    [RelayCommand(CanExecute = nameof(IsSignedIn))]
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
        _main.Dialog = null;
    }

    /// <summary>The sign-in with no prompt.</summary>
    [RelayCommand]
    private async Task RetryAsync()
    {
        SignInError = null;
        IsSigningIn = true;
        try
        {
            await Task.Run(() => SignInAsync(null));
            IsSignedIn = true;
        }
        catch (Exception e)
        {
            SignInError = e.Message;
        }
        finally
        {
            IsSigningIn = false;
        }
    }

    // The workers of the Run sign in with the same values after this one connection works.
    private async Task SignInAsync(string? password)
    {
        await _main.SignIn.TestAsync(_connection, password);
        _password = password;
    }

    private async Task AfterThePromptAsync(PasswordPromptViewModel prompt) => IsSignedIn = (await prompt.Result).Done;

    private async Task CountScriptsAsync(string folder)
    {
        try
        {
            var count = await Task.Run(() => ScriptDiscovery.Discover(folder).Scripts.Count);
            ScriptCount = count.ToString("N0", CultureInfo.CurrentCulture);
        }
        catch (Exception e)
        {
            // Not a block: the start of the Run reads the folder again and gives the error.
            ScriptCount = e.Message;
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsSignedIn))
            StateChanged();
    }

    private void StateChanged()
    {
        base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowsPrompt)));
        StartCommand.NotifyCanExecuteChanged();
    }
}

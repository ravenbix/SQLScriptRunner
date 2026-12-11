using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SQLScriptRunner.Engine;

namespace SQLScriptRunner.ViewModels;

/// <summary>One item of the Authentication drop-down.</summary>
public record AuthOption(AuthMode Mode, string Text, bool IsEnabled = true);

/// <summary>
/// The Connections view: the left list, the form of one Connection and the band. The form changes the Workspace only with Save.
/// </summary>
public partial class ConnectionsViewModel : ViewModelBase
{
    private readonly Workspace _workspace;
    private readonly MainViewModel _main;
    private Connection? _beforeNew;
    private IReadOnlyList<JobRow> _jobs = [];
    private bool _raising;
    private int _loads;

    public ConnectionsViewModel(Workspace workspace, MainViewModel main, bool? onWindows = null)
    {
        _workspace = workspace;
        _main = main;
        var windows = onWindows ?? OperatingSystem.IsWindows();
        AuthOptions =
        [
            new(AuthMode.Sql, "SQL Server login"),
            new(AuthMode.Entra, "Microsoft Entra ID"),
            new(AuthMode.Windows, windows ? "Windows integrated" : "Windows integrated (Works on Windows only)", windows),
        ];
        Authentication = AuthOptions[0];
        Reload(select: null);
    }

    public IReadOnlyList<AuthOption> AuthOptions { get; }

    /// <summary>The Connections of the Workspace, as they are saved.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Connection> Items { get; private set; } = [];

    /// <summary>The Connection of the form and of the band. Null for a new Connection and for an empty list.</summary>
    [ObservableProperty]
    public partial Connection? Selected { get; set; }

    /// <summary>The form holds a Connection that is not in the Workspace.</summary>
    [ObservableProperty]
    public partial bool IsNew { get; private set; }

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial string Server { get; set; } = "";

    [ObservableProperty]
    public partial AuthOption Authentication { get; set; }

    [ObservableProperty]
    public partial string Login { get; set; } = "";

    [ObservableProperty]
    public partial string Database { get; set; } = "";

    [ObservableProperty]
    public partial bool DisplayWarning { get; set; }

    /// <summary>Empty uses the Workspace setting.</summary>
    [ObservableProperty]
    public partial string DefaultParallelism { get; set; } = "";

    [ObservableProperty]
    public partial bool TrustServerCertificate { get; set; }

    /// <summary>The items of the Database combo box. Only the saved name until "Refresh the list" reads the server.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Databases { get; private set; } = [];

    /// <summary>"List not read" or "N databases read".</summary>
    [ObservableProperty]
    public partial string DatabaseListStatus { get; private set; } = "List not read";

    /// <summary>The result of "Test the Connection", as one line.</summary>
    [ObservableProperty]
    public partial string TestResult { get; private set; } = "";

    /// <summary>A connect of this form is in work.</summary>
    [ObservableProperty]
    public partial bool IsConnecting { get; private set; }

    public bool IsEditing => Selected is not null || IsNew;

    public bool IsDirty => IsNew || (Selected is not null && (!ParallelismIsValid || Form != Selected));

    public bool HasLogin => Authentication.Mode != AuthMode.Windows;

    public string LoginLabel => Authentication.Mode == AuthMode.Entra ? "Account hint" : "Login";

    /// <summary>Password status is for SQL Server login only.</summary>
    public bool HasPassword => Authentication.Mode == AuthMode.Sql;

    /// <summary>The user saved the password of the selected Connection in the keystore.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ForgetCommand))]
    public partial bool PasswordIsSaved { get; private set; }

    public string PasswordStatus =>
        _main.Keystore.IsAvailable == false ? "No keystore on this machine"
        : PasswordIsSaved ? $"Saved in the {_main.Keystore.Name}"
        : "Not saved";

    public string DefaultParallelismHelp =>
        string.Create(CultureInfo.CurrentCulture, $"Empty uses the Workspace setting: {_workspace.DefaultParallelism}");

    public string BandAuthentication => AuthenticationText(Selected);

    public string BandLogin => LoginText(Selected);

    /// <summary>The band text for the authentication mode of a Connection.</summary>
    public static string AuthenticationText(Connection? connection) => connection?.AuthMode switch
    {
        AuthMode.Sql => "SQL Server login",
        AuthMode.Entra => "Microsoft Entra ID",
        AuthMode.Windows => "Windows integrated",
        _ => "",
    };

    /// <summary>The band text for the login of a Connection.</summary>
    public static string LoginText(Connection? connection) => connection switch
    {
        { AuthMode: AuthMode.Entra, Login: null } => "account selected at sign-in",
        { AuthMode: AuthMode.Windows } or null => "",
        _ => connection.Login ?? "",
    };

    /// <summary>The Jobs that use the selected Connection.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JobCount))]
    public partial IReadOnlyList<JobRow> UsingJobs { get; private set; } = [];

    public int JobCount => UsingJobs.Count;

    /// <summary>While a Job has an Active Run, its Connection is read-only (section 6.7 of the spec).</summary>
    public string? ReadOnlyLine =>
        UsingJobs.FirstOrDefault(row => row.IsActive) is { } row ? $"Read-only: used by an Active Run of {row.Job.Name}" : null;

    public bool IsReadOnly => ReadOnlyLine is not null;

    public string DeleteTip => ReadOnlyLine ?? JobCount switch
    {
        0 => "Delete this Connection. Its old Runs stay readable.",
        1 => "Used by 1 Job",
        _ => string.Create(CultureInfo.CurrentCulture, $"Used by {JobCount} Jobs"),
    };

    // Null: the value is not valid.
    private int? Parallelism =>
        int.TryParse(DefaultParallelism.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= 1 ? value : null;

    private bool ParallelismIsValid => string.IsNullOrWhiteSpace(DefaultParallelism) || Parallelism is not null;

    private Connection Form => new(
        Selected?.Id ?? 0, Name.Trim(), Server.Trim(), Database.Trim(), Authentication.Mode,
        HasLogin && !string.IsNullOrWhiteSpace(Login) ? Login.Trim() : null,
        DisplayWarning, Parallelism, TrustServerCertificate);

    [RelayCommand(CanExecute = nameof(CanNew))]
    private void New()
    {
        _beforeNew = Selected;
        Selected = null;
        Load(null);
        IsNew = true;
    }

    private bool CanNew() => !IsDirty;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        try
        {
            var form = Form;
            Reload(_main.InWorkspace(w => w.SaveConnection(form)));
        }
        catch (Exception e)
        {
            // The form keeps the changes.
            _main.Dialog = new MessageDialog("The Connection was not saved", e.Message, [_main.Button("Close", isCancel: true)]);
        }
    }

    private bool CanSave() =>
        IsDirty && !IsReadOnly && ParallelismIsValid
        && !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(Server) && !string.IsNullOrWhiteSpace(Database);

    [RelayCommand(CanExecute = nameof(IsDirty))]
    private void Discard()
    {
        if (IsNew)
        {
            IsNew = false;
            Selected = _beforeNew;
        }

        Load(Selected);
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void Delete()
    {
        var connection = Selected!;
        _main.Dialog = new MessageDialog(
            "Delete this Connection?",
            $"The Connection \"{connection.Name}\" goes from the list. Its old Runs stay readable.",
            [
                _main.Button("Cancel", isCancel: true),
                _main.Button("Delete", isDanger: true, action: () =>
                {
                    try
                    {
                        var usesKeystore = _main.InWorkspace(w =>
                        {
                            w.DeleteConnection(connection.Id);
                            return w.UsesKeystore(connection.Id);
                        });
                        // The saved password must not stay in the keystore with no Connection. A failure leaves only an entry.
                        if (usesKeystore)
                            _ = _main.Keystore.ForgetAsync(_workspace.KeystoreKey(connection.Id)).ContinueWith(t => t.Exception, TaskScheduler.Default);
                    }
                    catch (Exception e)
                    {
                        _main.Dialog = new MessageDialog("The Connection was not deleted", e.Message, [_main.Button("Close", isCancel: true)]);
                    }

                    Reload(select: null);
                }),
            ]);
    }

    private bool CanDelete() => Selected is not null && JobCount == 0;

    /// <summary>Removes the saved password from the keystore. The app asks for the password at the next connect.</summary>
    [RelayCommand(CanExecute = nameof(PasswordIsSaved))]
    private async Task ForgetAsync()
    {
        var connection = Selected!;
        try
        {
            await _main.Keystore.ForgetAsync(_workspace.KeystoreKey(connection.Id));
        }
        catch (Exception e)
        {
            _main.Dialog = new MessageDialog("The password was not removed", e.Message, [_main.Button("Close", isCancel: true)]);
            // With no keystore there is no entry to keep track of.
            if (_main.Keystore.IsAvailable != false)
                return;
        }

        _main.InWorkspace(w => w.SetUseKeystore(connection.Id, false));
        ReadPasswordStatus();
    }

    private void ReadPasswordStatus()
    {
        PasswordIsSaved = Selected is { } selected && !IsNew && _main.InWorkspace(w => w.UsesKeystore(selected.Id));
        OnPropertyChanged(nameof(PasswordStatus)); // the keystore check can have a new result
    }

    /// <summary>Connects with the values of the form, saved or not.</summary>
    [RelayCommand(CanExecute = nameof(CanConnect), AllowConcurrentExecutions = true)]
    private async Task TestAsync()
    {
        var form = Form;
        TestResult = "Connecting";
        var result = await ConnectAsync(form, password => _main.SignIn.TestAsync(form, password));
        if (result is null)
            return;
        TestResult = result switch
        {
            { Done: true } => $"Connected to {form.Database} on {form.Server}",
            { Error: { } error } => $"Not connected: {OneLine(error)}",
            _ => "",
        };
    }

    [RelayCommand(CanExecute = nameof(CanConnect), AllowConcurrentExecutions = true)]
    private async Task RefreshDatabasesAsync()
    {
        var form = Form;
        IReadOnlyList<string> read = [];
        var result = await ConnectAsync(form, async password => read = await _main.SignIn.DatabasesAsync(form, password));
        if (result is null)
            return;
        Databases = result.Done ? read : SavedDatabase;
        DatabaseListStatus = result switch
        {
            { Done: true } => read.Count == 1 ? "1 database read" : string.Create(CultureInfo.CurrentCulture, $"{read.Count} databases read"),
            { Error: { } error } => $"List not read: {OneLine(error)}",
            _ => "List not read",
        };
    }

    private bool CanConnect() => IsEditing && !IsConnecting && !string.IsNullOrWhiteSpace(Server);

    private IReadOnlyList<string> SavedDatabase => Selected is null ? [] : [Selected.Database];

    private static string OneLine(string message) => string.Join(' ', message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The sign-in, then the work. Null: the form shows a different Connection now, so the result has no place.</summary>
    private async Task<SignInResult?> ConnectAsync(Connection form, Func<string?, Task> work)
    {
        var loads = _loads;
        // The prompt blocks the form by itself. Its command must stay enabled (also AllowConcurrentExecutions): the focus
        // returns to the command when the prompt closes.
        IsConnecting = form.AuthMode != AuthMode.Sql;
        try
        {
            var result = await SignInPrompt.RunAsync(_main, form, work);
            return loads == _loads ? result : null;
        }
        finally
        {
            IsConnecting = false;
            ReadPasswordStatus();
        }
    }

    [RelayCommand]
    private void OpenJob(Job job) => _main.ShowJob(job.Id);

    /// <summary>Shows the Connection with the ID. Not while the form has changes.</summary>
    public void Show(long connectionId)
    {
        if (!IsDirty && Items.FirstOrDefault(c => c.Id == connectionId) is { } connection)
            Selected = connection;
    }

    /// <summary>The Jobs of the Workspace changed. The form keeps its changes.</summary>
    public void JobsChanged(IReadOnlyList<JobRow> jobs)
    {
        _jobs = jobs;
        UsingJobs = Selected is null ? [] : [.. jobs.Where(row => row.Job.ConnectionId == Selected.Id)];
    }

    /// <summary>A Run started or ended.</summary>
    public void RunsChanged() => OnPropertyChanged(nameof(ReadOnlyLine));

    // The keyboard can select an item that is not enabled. Only the saved mode of the Connection can be such an item.
    partial void OnAuthenticationChanged(AuthOption oldValue, AuthOption newValue)
    {
        if (!newValue.IsEnabled && newValue.Mode != Selected?.AuthMode && oldValue is not null) // null in the constructor
            Authentication = oldValue;
    }

    partial void OnSelectedChanged(Connection? value)
    {
        IsNew = false;
        Load(value);
    }

    /// <summary>Reads the list again, then shows the Connection with the ID, or the first one.</summary>
    private void Reload(long? select)
    {
        Items = _main.InWorkspace(w => w.Connections());
        IsNew = false;
        Selected = Items.FirstOrDefault(c => c.Id == select) ?? Items.FirstOrDefault();
        Load(Selected); // also when the selection did not change
        _main.Jobs?.ConnectionsChanged();
    }

    private void Load(Connection? connection)
    {
        _loads++;
        JobsChanged(_jobs);
        Databases = connection is null ? [] : [connection.Database];
        DatabaseListStatus = "List not read";
        TestResult = "";
        Name = connection?.Name ?? "";
        Server = connection?.Server ?? "";
        Authentication = AuthOptions.First(o => o.Mode == (connection?.AuthMode ?? AuthMode.Sql));
        Login = connection?.Login ?? "";
        Database = connection?.Database ?? "";
        DisplayWarning = connection?.DisplayWarning ?? false;
        DefaultParallelism = connection?.DefaultParallelism?.ToString(CultureInfo.InvariantCulture) ?? "";
        TrustServerCertificate = connection?.TrustServerCertificate ?? false;
        ReadPasswordStatus();
    }

    // Each change can change the derived values and the commands.
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_raising)
            return;
        _raising = true;
        foreach (var name in (string[])
                 [
                     nameof(IsEditing), nameof(IsDirty), nameof(HasLogin), nameof(LoginLabel), nameof(HasPassword),
                     nameof(BandAuthentication), nameof(BandLogin), nameof(DeleteTip), nameof(DefaultParallelismHelp),
                     nameof(ReadOnlyLine), nameof(IsReadOnly),
                 ])
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(name));
        }

        _raising = false;
        NewCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        DiscardCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        TestCommand.NotifyCanExecuteChanged();
        RefreshDatabasesCommand.NotifyCanExecuteChanged();
    }
}

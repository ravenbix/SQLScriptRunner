using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SQLScriptRunner.Engine;

namespace SQLScriptRunner.ViewModels;

/// <summary>One item of the Authentication drop-down.</summary>
public record AuthOption(AuthMode Mode, string Text, bool IsEnabled = true);

/// <summary>
/// The Connections view: the left list, the form of one Connection and the band. The form changes the Workspace only with Save.
/// </summary>
// shortcut: the calls to the Workspace are direct, on the UI thread. That is correct only while the app starts no Run.
// Move them to the writer of the Run engine when the Jobs view starts Runs.
public partial class ConnectionsViewModel : ViewModelBase
{
    private readonly Workspace _workspace;
    private readonly MainViewModel _main;
    private Connection? _beforeNew;
    private bool _raising;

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

    public bool IsEditing => Selected is not null || IsNew;

    public bool IsDirty => IsNew || (Selected is not null && (!ParallelismIsValid || Form != Selected));

    public bool HasLogin => Authentication.Mode != AuthMode.Windows;

    public string LoginLabel => Authentication.Mode == AuthMode.Entra ? "Account hint" : "Login";

    /// <summary>Password status is for SQL Server login only.</summary>
    public bool HasPassword => Authentication.Mode == AuthMode.Sql;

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
    public partial IReadOnlyList<Job> UsingJobs { get; private set; } = [];

    public int JobCount => UsingJobs.Count;

    public string DeleteTip => JobCount switch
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
            Reload(_workspace.SaveConnection(Form));
        }
        catch (Exception e)
        {
            // The form keeps the changes.
            _main.Dialog = new MessageDialog("The Connection was not saved", e.Message, [_main.Button("Close", isCancel: true)]);
        }
    }

    private bool CanSave() =>
        IsDirty && ParallelismIsValid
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
                        _workspace.DeleteConnection(connection.Id);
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

    [RelayCommand]
    private void OpenJob(Job job) => _main.ShowJob(job.Id);

    /// <summary>Shows the Connection with the ID. Not while the form has changes.</summary>
    public void Show(long connectionId)
    {
        if (!IsDirty && Items.FirstOrDefault(c => c.Id == connectionId) is { } connection)
            Selected = connection;
    }

    /// <summary>Reads the Jobs of the selected Connection again. The form keeps its changes.</summary>
    public void JobsChanged() =>
        UsingJobs = Selected is null ? [] : [.. _workspace.Jobs().Where(j => j.ConnectionId == Selected.Id)];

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
        Items = _workspace.Connections();
        IsNew = false;
        Selected = Items.FirstOrDefault(c => c.Id == select) ?? Items.FirstOrDefault();
        Load(Selected); // also when the selection did not change
        _main.Jobs?.ConnectionsChanged();
    }

    private void Load(Connection? connection)
    {
        JobsChanged();
        Name = connection?.Name ?? "";
        Server = connection?.Server ?? "";
        Authentication = AuthOptions.First(o => o.Mode == (connection?.AuthMode ?? AuthMode.Sql));
        Login = connection?.Login ?? "";
        Database = connection?.Database ?? "";
        DisplayWarning = connection?.DisplayWarning ?? false;
        DefaultParallelism = connection?.DefaultParallelism?.ToString(CultureInfo.InvariantCulture) ?? "";
        TrustServerCertificate = connection?.TrustServerCertificate ?? false;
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
                 ])
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(name));
        }

        _raising = false;
        NewCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        DiscardCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }
}

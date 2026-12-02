using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>A Connection in the list on the Connections tab, with its form.</summary>
public sealed partial class ConnectionItem : ObservableObject
{
    private readonly MainViewModel owner;
    private readonly Editor<Connection> editor;

    public ConnectionItem(Connection connection, MainViewModel owner)
    {
        (Connection, this.owner) = (connection, owner);
        EditSettings = new(() => owner.GlobalDefaults, () => Overrides.None, "Connection");
        EditSettings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OverridesForm.Value)) OnPropertyChanged(nameof(EditSettings));
        };
        editor = new(Draft, SaveDraft, Show);
        editor.Load(connection);
    }

    /// <summary>The saved Connection; the form shows the edits.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Server), nameof(SignInText), nameof(Warning))]
    public partial Connection Connection { get; private set; }

    public string Name => Connection.Name;
    public string Server => Connection.Server;
    public string SignInText => JobItem.SignIn(Connection);

    /// <summary>Why the Jobs on the saved Connection cannot Validate or Start on this computer; else null.</summary>
    public string? Warning => Connection.Warning;

    // The form: edits show at once and take effect only on Save (US-14).

    public IEditor Editor => editor;

    [ObservableProperty] public partial string EditName { get; set; } = "";
    [ObservableProperty] public partial string EditServer { get; set; } = "";
    [ObservableProperty] public partial string EditDefaultDatabase { get; set; } = "";
    [ObservableProperty] public partial string EditLogin { get; set; } = "";
    [ObservableProperty] public partial bool EditTrustServerCertificate { get; set; }

    /// <summary>0 for SQL login, 1 for Windows sign-in: the items of the Sign-in method box.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSqlLogin), nameof(CanChooseSignIn), nameof(SignInTip))]
    public partial int EditSignInIndex { get; set; }

    [ObservableProperty] public partial bool EditRememberPassword { get; set; }

    /// <summary>Settings for Jobs on this Connection: each Override, or the Global default.</summary>
    public OverridesForm EditSettings { get; }

    public bool IsSqlLogin => EditSignInIndex == 0;

    /// <summary>Windows sign-in is offered only on Windows. Elsewhere a Connection that has it can change to a SQL login.</summary>
    public bool CanChooseSignIn => OperatingSystem.IsWindows() || !IsSqlLogin;

    public string SignInTip => CanChooseSignIn
        ? "SQL login asks for a password. Windows sign-in uses the user who is signed in to Windows."
        : $"Unavailable: {Connection.WindowsOnly}. This Connection uses a SQL login.";

    public bool CanRememberPasswords => owner.Runner.CanRememberPasswords;

    public string RememberTip => CanRememberPasswords
        ? "Off by default. A remembered password is encrypted, and the operating system holds the key. Otherwise you are asked each time a Pass starts."
        : "Unavailable: this computer has no secret store, so you are asked for the password each time a Pass starts.";

    /// <summary>The password for Test connection, and to remember on Save when Remember password is ticked. Typing it is not an edit.</summary>
    [ObservableProperty] public partial string Password { get; set; } = "";

    public bool IsDirty => editor.HasChanges;
    public string SaveStateText => editor.Status;

    /// <summary>Why the last Save or Delete did not happen; else null.</summary>
    [ObservableProperty] public partial string? SaveError { get; private set; }

    public string SaveTip => IsDirty ? "Save the changes. Every Job on this Connection uses them." : "Unavailable: there are no unsaved changes.";
    public string DiscardTip => IsDirty ? "Return every field to its last saved value." : "Unavailable: there are no unsaved changes.";

    // Any edit on the form can change whether there are unsaved changes.
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName?.StartsWith("Edit", StringComparison.Ordinal) == true) ShowSaveState();
    }

    private void ShowSaveState()
    {
        foreach (var name in new[] { nameof(IsDirty), nameof(SaveStateText), nameof(SaveTip), nameof(DiscardTip) }) OnPropertyChanged(name);
        SaveCommand.NotifyCanExecuteChanged();
        DiscardCommand.NotifyCanExecuteChanged();
    }

    private Connection Draft() => Connection with
    {
        Name = EditName.Trim(), Server = EditServer.Trim(), DefaultDatabase = EditDefaultDatabase.Trim(),
        Login = IsSqlLogin ? EditLogin.Trim() : "", SignIn = IsSqlLogin ? SignIn.SqlLogin : SignIn.Windows,
        PasswordRemembered = IsSqlLogin && EditRememberPassword, TrustServerCertificate = EditTrustServerCertificate,
        Overrides = EditSettings.Value,
    };

    private Connection? SaveDraft(Connection draft)
    {
        SaveError = draft is { Name: "" } or { Server: "" } or { SignIn: SignIn.SqlLogin, Login: "" } ? "Enter a name, a server and a login."
            : draft.PasswordRemembered && !Connection.PasswordRemembered && Password == "" ? "Enter the password to remember it."
            : null;
        if (SaveError is not null) return null;
        Connection = owner.SaveConnection(draft, Password);
        return Connection;
    }

    private void Show(Connection? connection)
    {
        SaveError = null;
        if (connection is null) return;
        (EditName, EditServer, EditDefaultDatabase, EditLogin) = (connection.Name, connection.Server, connection.DefaultDatabase, connection.Login);
        (EditSignInIndex, EditRememberPassword) = (connection.SignIn == SignIn.Windows ? 1 : 0, connection.PasswordRemembered);
        EditTrustServerCertificate = connection.TrustServerCertificate;
        EditSettings.Value = connection.Overrides;
    }

    // A Save can leave every edit field as it was, so no field change reports the new save state.
    [RelayCommand(CanExecute = nameof(IsDirty))]
    private void Save()
    {
        editor.Save();
        ShowSaveState();
    }

    [RelayCommand(CanExecute = nameof(IsDirty))]
    private void Discard() => editor.Discard();

    /// <summary>The result of the last Test connection; empty before the first.</summary>
    [ObservableProperty] public partial string TestResult { get; private set; } = "";

    /// <summary>Running, Succeeded or Failed. Status styles use it as their tag.</summary>
    [ObservableProperty] public partial string TestKey { get; private set; } = "";

    /// <summary>Connects once with the values on screen and the typed password, saved or not.</summary>
    [RelayCommand]
    private async Task Test()
    {
        (TestResult, TestKey) = ("Connecting…", "Running");
        var draft = Draft();
        var reason = await owner.Runner.TestConnectionAsync(new Target(draft.Server, draft.DefaultDatabase, draft.Login, Password,
            draft.TrustServerCertificate, draft.SignIn));
        (TestResult, TestKey) = reason is null ? ("Connected.", "Succeeded") : ($"The connection failed. {reason}", "Failed");
    }

    // Jobs that use this Connection, as saved.

    private List<string> JobNames => owner.Jobs.Where(j => j.Job.ConnectionId == Connection.Id).Select(j => j.Name).Order().ToList();

    public string JobsText => JobNames is { Count: > 0 } names ? string.Join(", ", names) : "No Job uses this Connection.";

    public string DeleteTip => JobNames.Count switch
    {
        0 => "Delete this Connection after you confirm.",
        1 => "Unavailable: 1 Job uses this Connection. Move it to another Connection first.",
        var n => $"Unavailable: {n} Jobs use this Connection. Move them to another Connection first.",
    };

    private bool CanDelete() => JobNames.Count == 0;

    /// <summary>Reads the Jobs that use this Connection again, when it is shown.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(JobsText));
        OnPropertyChanged(nameof(DeleteTip));
        DeleteCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task Delete()
    {
        if (!await owner.AskConfirm($"Delete the Connection {Name}?")) return;
        try
        {
            owner.DeleteConnection(this);
        }
        catch (InvalidOperationException ex)
        {
            SaveError = ex.Message; // a Job started to use it after the list was read
        }
    }
}

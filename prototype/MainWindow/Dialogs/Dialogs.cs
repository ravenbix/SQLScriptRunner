// PROTOTYPE, throwaway. The five dialogs, one version each, and the forms behind them.
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SqlScriptRunner.Prototype;

public static class Dialogs
{
    static Window Owner => App.MainWindow;

    public static async Task<bool> ResolveUnsaved(Job job)
    {
        if (!job.IsDirty) return true;
        var choice = await new UnsavedDialog().ShowDialog<string?>(Owner);
        if (choice == "save") job.Save();
        else if (choice == "discard") job.Discard();
        return choice != null;
    }

    // Asked each time a Pass starts unless the Connection remembers the password (US-12).
    public static async Task<bool> SignIn(Connection c) =>
        c.SignInMethod != "SQL login" || c.RememberPassword || await new SignInDialog { DataContext = c }.ShowDialog<bool>(Owner);

    public static Task Info(string title, string text)
    {
        var close = new Button { Content = "OK", HorizontalAlignment = HorizontalAlignment.Right, IsDefault = true };
        var w = new Window
        {
            Title = title, Width = 380, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new(16), Spacing = 12, Children = { new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, close } },
        };
        close.Click += (_, _) => w.Close();
        return w.ShowDialog(Owner);
    }

    public static Task AddJob(MainViewModel vm) => new AddJobDialog(vm).ShowDialog(Owner);
    // A new Connection gets its own form, never the selected Connection's (finding 7).
    public static Task NewConnection(MainViewModel vm) => new ConnectionDialog(vm).ShowDialog(Owner);

    public static IEnumerable<(string Name, Func<Window> Make)> All(MainViewModel vm) =>
    [
        ("new-connection", () => new ConnectionDialog(vm)),
        ("sign-in", () => new SignInDialog { DataContext = vm.Connections[0] }),
        ("unsaved-changes", () => new UnsavedDialog()),
        ("add-job", () => new AddJobDialog(vm)),
    ];

}

// Edits show at once and take effect on Save (US-14). Snapshot by reflection: prototype only.
public abstract partial class EditForm : ObservableObject
{
    protected abstract string[] Edited { get; }
    protected abstract string[] Derived { get; }
    Dictionary<string, object?> _saved = [];
    bool _loading;
    bool _isDirty;

    public bool IsDirty { get => _isDirty; private set { if (SetProperty(ref _isDirty, value)) OnPropertyChanged(nameof(SaveStateText)); } }
    public string SaveStateText => IsDirty ? "Unsaved changes" : "All changes saved";

    protected void MarkSaved()
    {
        _saved = Edited.ToDictionary(n => n, n => GetType().GetProperty(n)!.GetValue(this));
        IsDirty = false;
    }

    [RelayCommand] public void Save() => MarkSaved();

    [RelayCommand]
    public void Discard()
    {
        _loading = true;
        foreach (var (n, v) in _saved) GetType().GetProperty(n)!.SetValue(this, v);
        _loading = false;
        IsDirty = false;
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is null || !Edited.Contains(e.PropertyName)) return;
        if (!_loading) IsDirty = true;
        foreach (var d in Derived) base.OnPropertyChanged(new PropertyChangedEventArgs(d));
    }
}

public sealed partial class ConnectionEdit : EditForm
{
    protected override string[] Edited => [nameof(Name), nameof(Server), nameof(SignInIndex), nameof(Login), nameof(Password), nameof(RememberPassword),
        nameof(DefaultDatabase), nameof(TrustServerCertificate), nameof(ThreadsOverride), nameof(StopOverride), nameof(ValidateOverride)];
    protected override string[] Derived => [nameof(IsSqlLogin), nameof(Threads), nameof(ThreadsSource), nameof(ThreadsOverridden),
        nameof(Stop), nameof(StopSource), nameof(StopOverridden), nameof(Validate), nameof(ValidateSource), nameof(ValidateOverridden)];

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _server = "";
    [ObservableProperty] private int _signInIndex;
    [ObservableProperty] private string _login = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private bool _rememberPassword;
    [ObservableProperty] private string _defaultDatabase = "";
    [ObservableProperty] private bool _trustServerCertificate;
    [ObservableProperty] private int? _threadsOverride;
    [ObservableProperty] private bool? _stopOverride;
    [ObservableProperty] private bool? _validateOverride;
    [ObservableProperty] private string _testResult = "";

    public string JobsText { get; }
    public bool CanDelete { get; }

    public ConnectionEdit(Connection? c, MainViewModel vm)
    {
        if (c != null)
        {
            (Name, Server, SignInIndex, Login, RememberPassword, DefaultDatabase, TrustServerCertificate) =
                (c.Name, c.Server, c.SignInMethod == "SQL login" ? 0 : 1, c.Login, c.RememberPassword, c.DefaultDatabase, c.TrustServerCertificate);
            (ThreadsOverride, StopOverride, ValidateOverride) = (c.Threads, c.StopOnFirstFailure, c.ValidateBeforeRunning);
        }
        var jobs = vm.Jobs.Where(j => j.Connection == c).Select(j => j.Name).ToList();
        JobsText = jobs.Count == 0 ? "No Jobs use this Connection." : $"Used by {jobs.Count} Jobs: {string.Join(", ", jobs)}. It cannot be deleted while Jobs use it.";
        CanDelete = c != null && jobs.Count == 0;
        MarkSaved();
    }

    public bool IsSqlLogin => SignInIndex == 0;
    public int Threads { get => ThreadsOverride ?? GlobalDefaults.Threads; set => ThreadsOverride = value; }
    public bool ThreadsOverridden => ThreadsOverride != null;
    public string ThreadsSource => ThreadsOverridden ? "Overridden" : "Global default";
    public bool Stop { get => StopOverride ?? GlobalDefaults.StopOnFirstFailure; set => StopOverride = value; }
    public bool StopOverridden => StopOverride != null;
    public string StopSource => StopOverridden ? "Overridden" : "Global default";
    public bool Validate { get => ValidateOverride ?? GlobalDefaults.ValidateBeforeRunning; set => ValidateOverride = value; }
    public bool ValidateOverridden => ValidateOverride != null;
    public string ValidateSource => ValidateOverridden ? "Overridden" : "Global default";

    [RelayCommand] void ResetThreads() => ThreadsOverride = null;
    [RelayCommand] void ResetStop() => StopOverride = null;
    [RelayCommand] void ResetValidate() => ValidateOverride = null;
    [RelayCommand] void Test() => TestResult = $"Connected. SQL Server 2025, signed in as {(IsSqlLogin ? Login : "CORP\\hank")}.";
}

public sealed partial class SettingsEdit : EditForm
{
    protected override string[] Edited => [nameof(Threads), nameof(Stop), nameof(Validate)];
    protected override string[] Derived => [];

    [ObservableProperty] private int _threads = GlobalDefaults.Threads;
    [ObservableProperty] private bool _stop = GlobalDefaults.StopOnFirstFailure;
    [ObservableProperty] private bool _validate = GlobalDefaults.ValidateBeforeRunning;

    // Appearance is not part of Save: it applies at once, because it changes no Job. 0 = system, 1 = light, 2 = dark.
    [ObservableProperty] private int _theme;

    public SettingsEdit() => MarkSaved();

    partial void OnThemeChanged(int value) =>
        Avalonia.Application.Current!.RequestedThemeVariant = value switch { 1 => ThemeVariant.Light, 2 => ThemeVariant.Dark, _ => ThemeVariant.Default };

    [RelayCommand] void Restore() => (Threads, Stop, Validate) = (4, true, true);
}

public partial class ConnectionDialog : Window
{
    readonly MainViewModel _vm = null!;

    public ConnectionDialog() => InitializeComponent();

    public ConnectionDialog(MainViewModel vm) : this()
    {
        _vm = vm;
        DataContext = new ConnectionEdit(null, vm);
    }

    void OnAdd(object? sender, RoutedEventArgs e)
    {
        var f = (ConnectionEdit)DataContext!;
        if (string.IsNullOrWhiteSpace(f.Name) || string.IsNullOrWhiteSpace(f.Server)) return;
        var c = new Connection
        {
            Name = f.Name, Server = f.Server, SignInMethod = f.IsSqlLogin ? "SQL login" : "Windows sign-in", Login = f.Login,
            DefaultDatabase = f.DefaultDatabase, RememberPassword = f.RememberPassword, TrustServerCertificate = f.TrustServerCertificate,
        };
        _vm.Connections.Add(c);
        _vm.SelectedConnection = c;
        Close();
    }

    void OnCancel(object? sender, RoutedEventArgs e) => Close();
}

public partial class SignInDialog : Window
{
    public SignInDialog() => InitializeComponent();
    void OnSignIn(object? sender, RoutedEventArgs e) => Close(true);
    void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}

public partial class UnsavedDialog : Window
{
    public UnsavedDialog() => InitializeComponent();
    void OnSave(object? sender, RoutedEventArgs e) => Close("save");
    void OnDiscard(object? sender, RoutedEventArgs e) => Close("discard");
    void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}

public partial class AddJobDialog : Window
{
    readonly MainViewModel _vm = null!;

    public AddJobDialog() => InitializeComponent();

    public AddJobDialog(MainViewModel vm) : this()
    {
        _vm = vm;
        ConnectionBox.ItemsSource = vm.Connections;
        ConnectionBox.SelectionChanged += (_, _) => { if (ConnectionBox.SelectedItem is Connection c) Database.Text = c.DefaultDatabase; };
        ConnectionBox.SelectedIndex = 0;
    }

    void OnNewConnection(object? sender, RoutedEventArgs e) => _ = Dialogs.NewConnection(_vm);

    void OnAdd(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(JobName.Text) || ConnectionBox.SelectedItem is not Connection c) return;
        _vm.AddNewJob(JobName.Text!, c, Database.Text ?? "", Folder.Text ?? "", Pattern.Text ?? "*.sql", Subfolders.IsChecked == true);
        Close();
    }

    void OnCancel(object? sender, RoutedEventArgs e) => Close();
}

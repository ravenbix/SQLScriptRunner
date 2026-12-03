using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>The sections of the app header.</summary>
public enum Section { Jobs, Connections, Settings }

/// <summary>The main window: the app header sections and the Jobs tab.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    /// <summary>The Job tabs in order: Setup, Validate, Execution, History.</summary>
    public const int SetupTab = 0, ExecutionTab = 2;
    public const int ValidateTab = 1;
    public const int HistoryTab = 3;

    /// <param name="clock">The clock for the times on screen; the system clock when null.</param>
    public MainViewModel(ScriptRunner runner, TimeProvider? clock = null)
    {
        Runner = runner;
        Clock = clock ?? TimeProvider.System;
        GlobalDefaults = runner.GlobalDefaults();
        SettingsTab = new SettingsTab(this);
        Connections = runner.Connections();
        foreach (var job in runner.Jobs())
            Jobs.Add(new JobItem(job, Connections.Single(c => c.Id == job.ConnectionId), runner.LastExecution(job.Id), this));
        SelectedJob = Jobs.FirstOrDefault();
        foreach (var connection in Connections) ConnectionItems.Add(new ConnectionItem(connection, this));
        SelectedConnection = ConnectionItems.FirstOrDefault();
    }

    public ScriptRunner Runner { get; }

    /// <summary>The clock for the times on screen: the same one as the core's.</summary>
    public TimeProvider Clock { get; }

    /// <summary>The saved Global defaults, under every Connection's and Job's Overrides.</summary>
    public Settings GlobalDefaults { get; private set; }

    public SettingsTab SettingsTab { get; }

    /// <summary>Shows the saved Global defaults under every Connection and Job. Nothing is unsaved on them: leaving their tab asked.</summary>
    internal void GlobalDefaultsSaved(Settings settings)
    {
        GlobalDefaults = settings;
        foreach (var job in Jobs) job.SetupSettings.Refresh();
        foreach (var connection in ConnectionItems) connection.EditSettings.Refresh();
    }

    /// <summary>Applies Light, Dark or the system setting to the app. Set by the window.</summary>
    public Action<Appearance> ApplyAppearance { get; set; } = _ => { };

    /// <summary>Opens the folder in the file manager. Set by the window.</summary>
    public Func<string, Task> ShowFolder { get; set; } = _ => Task.CompletedTask;

    /// <summary>Shows the Add job dialog. Returns the added Job, or null when cancelled. Set by the window.</summary>
    public Func<Task<Job?>> AskAddJob { get; set; } = () => Task.FromResult<Job?>(null);

    /// <summary>
    /// Asks for the password when a Pass starts and none is remembered. Returns the password, or null when cancelled. The window sets it to
    /// the Sign in dialog.
    /// </summary>
    public Func<Connection, Task<string?>> AskPassword { get; set; } = _ => Task.FromResult<string?>(null);

    /// <summary>Asks Save and continue, Discard changes or Cancel. Set by the window.</summary>
    public Func<Task<UnsavedChoice>> AskUnsaved { get; set; } = () => Task.FromResult(UnsavedChoice.Cancel);

    /// <summary>Shows the folder picker. Returns the chosen folder, or null when cancelled. Set by the window.</summary>
    public Func<Task<string?>> AskFolder { get; set; } = () => Task.FromResult<string?>(null);

    /// <summary>Shows the save file picker for a CSV file with the suggested name. Returns the chosen path, or null when cancelled. Set by the window.</summary>
    public Func<string, Task<string?>> AskSaveCsv { get; set; } = _ => Task.FromResult<string?>(null);

    /// <summary>Shows the New connection dialog. Returns the added Connection, or null when cancelled. Set by the window.</summary>
    public Func<Task<Connection?>> AskNewConnection { get; set; } = () => Task.FromResult<Connection?>(null);

    /// <summary>Asks the question with its Act and Keep buttons. True for Act. Set by the window.</summary>
    public Func<Confirmation, Task<bool>> AskConfirm { get; set; } = _ => Task.FromResult(false);

    /// <summary>Shows the open file picker for an export file. Returns the chosen path, or null when cancelled. Set by the window.</summary>
    public Func<Task<string?>> AskOpenExport { get; set; } = () => Task.FromResult<string?>(null);

    /// <summary>Shows the save file picker for an export file. Returns the chosen path, or null when cancelled. Set by the window.</summary>
    public Func<Task<string?>> AskSaveExport { get; set; } = () => Task.FromResult<string?>(null);

    /// <summary>Shows the Import or Export dialog, which ticks the choice in place. True to go on. Set by the window.</summary>
    public Func<TransferChoice, Task<bool>> AskTransfer { get; set; } = _ => Task.FromResult(false);

    /// <summary>Why the last import or export failed, in a band under the header; else null.</summary>
    [ObservableProperty] public partial string? TransferError { get; set; }

    [RelayCommand]
    private void DismissTransferError() => TransferError = null;

    /// <summary>Asks which saved Jobs and Connections to export, then where, and writes the file.</summary>
    [RelayCommand]
    private async Task Export()
    {
        var connections = Connections.Select(c => new Pick(c.Id, c.Name, $"{c.Server}, {JobItem.SignIn(c)}") { IsChosen = false }).ToList();
        var choice = new TransferChoice("Export",
            "Choose the Jobs and Connections to export. A Job brings its Connection. Login names are exported; passwords and Execution " +
            "history never are. Saved values are exported.",
            "Export…", "Choose where to save the file, then export",
            Jobs.Select(j => new Pick(j.Job.Id, j.Name, $"{j.Job.Database} on {j.Connection.Name}")
                { IsChosen = j == SelectedJob, Brings = connections.Single(p => p.Id == j.Connection.Id) }).ToList(),
            connections);
        if (!await AskTransfer(choice) || choice.ChosenJobs.Count + choice.ChosenConnections.Count == 0) return;
        if (await AskSaveExport() is not { } path) return;
        try
        {
            Runner.Export(path, choice.ChosenJobs, choice.ChosenConnections);
            TransferError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TransferError = $"The export failed: {ex.Message}";
        }
    }

    /// <summary>
    /// After the unsaved changes question, reads an export file, shows what it contains, and imports the chosen items in one
    /// transaction. Imported Jobs open in the job list.
    /// </summary>
    [RelayCommand]
    private async Task Import()
    {
        if (!await ConfirmUnsavedAsync() || await AskOpenExport() is not { } path) return;
        ExportFile file;
        try
        {
            file = ScriptRunner.ReadExport(path);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            TransferError = ex.Message;
            return;
        }
        var choice = new TransferChoice("Import",
            $"The file contains {file.Jobs.Count} Jobs and {file.Connections.Count} Connections. Choose what to import. A Job brings its " +
            "Connection. Nothing is overwritten: a name that exists gets the date and time added. A SQL login asks for its password " +
            "the first time it is used.",
            "Import", "Import the ticked items in one step. If it fails, nothing is imported.",
            file.Jobs.Select(j => new Pick(j.Id, j.Name, $"{j.Database} on {file.Connections.Single(c => c.Id == j.ConnectionId).Name}, {j.Folder}")).ToList(),
            file.Connections.Select(c => new Pick(c.Id, c.Name, $"{c.Server}, {JobItem.SignIn(c)}", Runner.Match(c)?.Name)).ToList());
        if (!await AskTransfer(choice)) return;
        IReadOnlyList<Job> added;
        try
        {
            added = Runner.Import(file, new ImportChoice(choice.ChosenJobs, choice.ChosenConnections,
                choice.Connections.Where(p => p.HasMatch && p.Reuse).Select(p => p.Id).ToList()));
        }
        catch (InvalidDataException ex)
        {
            TransferError = ex.Message;
            return;
        }
        TransferError = null;
        ReloadConnections();
        foreach (var job in added) Open(job); // the last added has the most recent activity, so it ends first, as in the store
        if (added.Count > 0) Section = Section.Jobs;
    }

    /// <summary>The crash-recovery warning in the band under the header, or null. It stays until the user dismisses it.</summary>
    [ObservableProperty] public partial string? CrashWarning { get; set; }

    [RelayCommand]
    private void DismissCrashWarning() => CrashWarning = null;

    /// <summary>Every Connection, by name, for the Connection box on Setup.</summary>
    [ObservableProperty] public partial IReadOnlyList<Connection> Connections { get; private set; }

    /// <summary>The list on the Connections tab, by name.</summary>
    public ObservableCollection<ConnectionItem> ConnectionItems { get; } = [];

    public string ConnectionCountText => $"{ConnectionItems.Count}";

    [ObservableProperty] public partial ConnectionItem? SelectedConnection { get; set; }

    public ObservableCollection<JobItem> Jobs { get; } = [];

    /// <summary>The number of Jobs; "3 of 4" while a search hides some of them.</summary>
    public string JobCountText => JobSearch.Trim().Length == 0 ? $"{Jobs.Count}" : $"{Jobs.Count(j => j.InSearch)} of {Jobs.Count}";

    /// <summary>The job list search: name, database or Connection. The list hides each Job that is not <see cref="JobItem.InSearch"/>.</summary>
    [ObservableProperty] public partial string JobSearch { get; set; } = "";

    partial void OnJobSearchChanged(string value)
    {
        foreach (var job in Jobs) job.SearchChanged();
        OnPropertyChanged(nameof(JobCountText));
    }

    [ObservableProperty] public partial JobItem? SelectedJob { get; set; }

    /// <summary>The selected Job tab; it stays when another Job opens.</summary>
    [ObservableProperty] public partial int JobTab { get; set; } = SetupTab;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsJobs), nameof(IsConnections), nameof(IsSettings))]
    public partial Section Section { get; set; } = Section.Jobs;

    public bool IsJobs => Section == Section.Jobs;
    public bool IsConnections => Section == Section.Connections;
    public bool IsSettings => Section == Section.Settings;

    private IEnumerable<IEditor> Editors => Jobs.Select(j => j.Editor).Concat(ConnectionItems.Select(c => c.Editor)).Append(SettingsTab.Editor);

    public bool HasUnsavedChanges => Editors.Any(e => e.HasChanges);

    /// <summary>True when the action can continue: nothing is unsaved, or the user saved or discarded it.</summary>
    public Task<bool> ConfirmUnsavedAsync() => Unsaved.ConfirmAsync(Editors, AskUnsaved);

    /// <summary>True while a Pass of any Job is starting or in progress.</summary>
    public bool PassInProgress => Jobs.Any(j => j.Starting);

    public static readonly Confirmation ClosePassQuestion = new("A Pass is in progress. Close the app anyway? The Pass is force stopped " +
        "first: running Scripts are stopped part-way and may be partly applied. The app closes when every Script has stopped.",
        "Close and force stop", "Keep open", Danger: true);

    /// <summary>
    /// True when the app can close: nothing is unsaved, or the user saved or discarded it; and no Pass is in progress, or the user chose
    /// to force stop it. Then it completes only when every Pass has ended. A Pass that has not recorded its Execution yet records nothing.
    /// </summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        if (!await ConfirmUnsavedAsync()) return false;
        if (!PassInProgress) return true;
        if (!await AskConfirm(ClosePassQuestion)) return false;
        await Task.WhenAll(Jobs.Where(j => j.Starting).Select(j => j.ForceStopForCloseAsync()));
        return true;
    }

    /// <summary>Stops every Validation in progress, when the window has closed. A Validation changes nothing, so it stops without a question.</summary>
    public void StopValidations()
    {
        foreach (var job in Jobs) job.StopValidate();
    }

    /// <summary>Reads every Job's folder state again, for example when the window gets focus. There is no file-system watcher.</summary>
    public void RefreshFolders()
    {
        foreach (var job in Jobs) job.RefreshFolder();
    }

    /// <summary>Completes when the question for the last change of Job or Connection is answered. Tests await it.</summary>
    public Task Switching { get; private set; } = Task.CompletedTask;

    // True while the guard puts back the Job or Connection that has unsaved changes.
    private bool switching;

    partial void OnSelectedJobChanged(JobItem? oldValue, JobItem? newValue)
    {
        if (switching) return;
        if (oldValue is { IsDirty: true } && oldValue != newValue)
        {
            Switching = SwitchAsync(oldValue, newValue, item => SelectedJob = item);
            return;
        }
        newValue?.RefreshFolder();
    }

    partial void OnSelectedConnectionChanged(ConnectionItem? oldValue, ConnectionItem? newValue)
    {
        if (switching) return;
        if (oldValue is { IsDirty: true } && oldValue != newValue)
        {
            Switching = SwitchAsync(oldValue, newValue, item => SelectedConnection = item);
            return;
        }
        newValue?.Refresh();
    }

    /// <summary>Shows the edited item again, then asks before it opens the other one.</summary>
    private async Task SwitchAsync<T>(T edited, T? next, Action<T?> select) where T : class
    {
        // On the UI thread this posts, so the list finishes its selection change before it is put back.
        await Task.Yield();
        switching = true;
        select(edited);
        switching = false;
        if (await ConfirmUnsavedAsync()) select(next);
    }

    [RelayCommand]
    private async Task Go(Section section)
    {
        if (section == Section || !await ConfirmUnsavedAsync()) return;
        Section = section;
        if (IsConnections) SelectedConnection?.Refresh(); // a Job can have moved to another Connection
    }

    [RelayCommand]
    private async Task AddJob()
    {
        if (!await ConfirmUnsavedAsync() || await AskAddJob() is not { } job) return;
        ReloadConnections(); // the dialog can add a Connection
        Open(job);
    }

    /// <summary>Copies the saved Job as "name (copy)" and opens the copy on Setup, so the user can rename it.</summary>
    internal async Task CopyAsync(JobItem job)
    {
        if (!await ConfirmUnsavedAsync()) return;
        Open(Runner.CopyJob(job.Job.Id, $"{job.Name} (copy)"));
        JobTab = SetupTab;
    }

    /// <summary>Puts the job list in the saved order, the most recent activity first (US-9), after a Save or a Pass. The selection stays.</summary>
    internal void SortJobs()
    {
        var rank = Runner.Jobs().Select((job, i) => (job.Id, i)).ToDictionary(r => r.Id, r => r.i);
        var sorted = Jobs.OrderBy(j => rank.GetValueOrDefault(j.Job.Id)).ToList();
        var selected = SelectedJob;
        switching = true; // the list can clear its selection while a row moves
        for (var i = 0; i < sorted.Count; i++)
            if (Jobs[i] != sorted[i]) Jobs.Move(Jobs.IndexOf(sorted[i]), i);
        SelectedJob = selected;
        switching = false;
    }

    // A new Job has the most recent activity, so it goes first.
    private void Open(Job job)
    {
        Jobs.Insert(0, new JobItem(job, Connections.Single(c => c.Id == job.ConnectionId), null, this));
        OnPropertyChanged(nameof(JobCountText));
        SelectedJob = Jobs[0];
    }

    /// <summary>Asks, then deletes the Job and its history and opens the Job that took its place in the list.</summary>
    internal async Task DeleteAsync(JobItem job)
    {
        if (!await AskConfirm(Confirmation.Delete($"Delete the Job '{job.Name}' and all of its Execution history? This cannot be undone."))) return;
        try
        {
            Runner.DeleteJob(job.Job.Id);
        }
        catch (InvalidOperationException ex)
        {
            job.ShowDeleteError(ex.Message);
            return;
        }
        job.Editor.Discard(); // its unsaved edits go with it, so removing it does not ask
        var i = Jobs.IndexOf(job);
        Jobs.Remove(job);
        OnPropertyChanged(nameof(JobCountText));
        if (SelectedJob == job || SelectedJob is null) SelectedJob = Jobs.Count == 0 ? null : Jobs[Math.Min(i, Jobs.Count - 1)];
    }

    [RelayCommand]
    private async Task NewConnection()
    {
        if (!await ConfirmUnsavedAsync() || await AskNewConnection() is not { } connection) return;
        ReloadConnections();
        SelectedConnection = ConnectionItems.Single(c => c.Connection.Id == connection.Id);
    }

    /// <summary>Opens the Connection on the Connections tab, after the unsaved changes question.</summary>
    [RelayCommand]
    private async Task EditConnection(Connection? connection)
    {
        await Go(Section.Connections);
        if (IsConnections && ConnectionItems.FirstOrDefault(c => c.Connection.Id == connection?.Id) is { } item) SelectedConnection = item;
    }

    /// <summary>
    /// Returns the password from the Sign in dialog. Ticking Remember password there takes effect at once, unless the Connection changed
    /// after the Execution that the Pass resumes: then the password is not for the Connection. The window wraps <see cref="AskPassword"/>
    /// with it.
    /// </summary>
    public string SignedIn(Connection connection, SignInAnswer answer)
    {
        if (answer.Remember && Runner.CanRememberPasswords && Runner.SignInUnchanged(connection)) Runner.RememberPassword(connection.Id, answer.Password);
        return answer.Password;
    }

    /// <summary>Saves the Connection, and remembers or forgets the password; every Job on it shows its new server and sign-in.</summary>
    internal Connection SaveConnection(Connection connection, string password)
    {
        var saved = Runner.UpdateConnection(connection, password);
        ReloadConnections();
        return saved;
    }

    /// <summary>Deletes the unused Connection and opens the first one.</summary>
    /// <exception cref="InvalidOperationException">A Job uses the Connection; nothing is deleted.</exception>
    internal void DeleteConnection(ConnectionItem item)
    {
        Runner.DeleteConnection(item.Connection.Id);
        ReloadConnections();
        SelectedConnection = ConnectionItems.FirstOrDefault();
    }

    /// <summary>Reads the Connections again and updates the Setup forms and the Connections list. Nothing is unsaved on a Job here.</summary>
    private void ReloadConnections()
    {
        Connections = Runner.Connections();
        foreach (var job in Jobs) job.Reload();
        foreach (var gone in ConnectionItems.Where(i => Connections.All(c => c.Id != i.Connection.Id)).ToList()) ConnectionItems.Remove(gone);
        // shortcut: a renamed Connection keeps its place in the list until the app starts again (moving the selected row clears the
        // selection); sort in place, keeping the selection, when a user finds the order confusing.
        foreach (var added in Connections.Where(c => ConnectionItems.All(i => i.Connection.Id != c.Id)))
            ConnectionItems.Insert(ConnectionItems.TakeWhile(i => string.CompareOrdinal(i.Name, added.Name) < 0).Count(), new ConnectionItem(added, this));
        OnPropertyChanged(nameof(ConnectionCountText));
    }
}

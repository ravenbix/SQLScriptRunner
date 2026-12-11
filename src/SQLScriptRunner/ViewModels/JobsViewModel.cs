using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SQLScriptRunner.Engine;

namespace SQLScriptRunner.ViewModels;

/// <summary>
/// The Jobs view: the left list, the band, and the Job editor (a page in place of the Run view).
/// The editor changes the Workspace only with Save.
/// </summary>
// shortcut: the calls to the Workspace are direct, on the UI thread. That is correct only while the app starts no Run.
// Move them to the writer of the Run engine when the Jobs view starts Runs. Then also make the Job read-only and
// disable Delete while the Job has an Active Run (section 7 of the spec).
public partial class JobsViewModel : ViewModelBase
{
    private static readonly Job Defaults = new(0, "", "", 0);

    private readonly Workspace _workspace;
    private readonly MainViewModel _main;
    private Job? _beforeNew;
    private bool _raising;

    public JobsViewModel(Workspace workspace, MainViewModel main)
    {
        _workspace = workspace;
        _main = main;
        ConnectionOptions = workspace.Connections();
        Reload(select: null);
    }

    public IReadOnlyList<string> Encodings => ScriptFileReader.FallbackEncodings;

    /// <summary>The Jobs of the Workspace, as they are saved.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Job> Items { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<Connection> ConnectionOptions { get; private set; }

    /// <summary>The Job of the Run view, of the editor and of the band. Null for a new Job and for an empty list.</summary>
    [ObservableProperty]
    public partial Job? Selected { get; set; }

    /// <summary>The editor holds a Job that is not in the Workspace.</summary>
    [ObservableProperty]
    public partial bool IsNew { get; private set; }

    /// <summary>The Job editor shows in place of the Run view.</summary>
    [ObservableProperty]
    public partial bool IsEditorOpen { get; private set; }

    [ObservableProperty]
    public partial bool HasRuns { get; private set; }

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial string ScriptFolder { get; set; } = "";

    [ObservableProperty]
    public partial Connection? Connection { get; set; }

    /// <summary>Empty uses the Connection default.</summary>
    [ObservableProperty]
    public partial string Parallelism { get; set; } = "";

    [ObservableProperty]
    public partial bool FolderByFolder { get; set; }

    [ObservableProperty]
    public partial bool ContinueOnFailure { get; set; }

    [ObservableProperty]
    public partial string DeadlockRetryCount { get; set; } = "";

    /// <summary>Minutes for each Script. Empty is no time limit.</summary>
    [ObservableProperty]
    public partial string TimeLimit { get; set; } = "";

    [ObservableProperty]
    public partial string FileSizeLimit { get; set; } = "";

    [ObservableProperty]
    public partial string? FallbackEncoding { get; set; }

    public bool IsEditing => Selected is not null || IsNew;

    public bool IsRunViewOpen => Selected is not null && !IsEditorOpen;

    public bool IsDirty => IsNew || (IsEditorOpen && Selected is not null && Form != Selected);

    public string ParallelismHelp => Connection is null
        ? ""
        : string.Create(CultureInfo.CurrentCulture, $"Connection default: {Connection.DefaultParallelism ?? _workspace.DefaultParallelism}");

    // shortcut: an ordinal compare of the full paths, so a different spelling of the same folder gets no warning.
    public string? DuplicateLine =>
        Connection is not null && FormFolder.Length > 0
        && Items.FirstOrDefault(j => j.Id != Selected?.Id && j.ConnectionId == Connection.Id && j.ScriptFolder == FormFolder) is { } other
            ? $"Duplicate Job: \"{other.Name}\" has the same script folder and Connection."
            : null;

    /// <summary>The Connection of the selected Job, as it is saved. The band shows it.</summary>
    public Connection? BandConnection => ConnectionOptions.FirstOrDefault(c => c.Id == Selected?.ConnectionId);

    public string BandAuthentication => ConnectionsViewModel.AuthenticationText(BandConnection);

    public string BandLogin => ConnectionsViewModel.LoginText(BandConnection);

    private string FormFolder => string.IsNullOrWhiteSpace(ScriptFolder) ? "" : _workspace.ScriptFolderPath(ScriptFolder.Trim());

    // Null: a value is not valid.
    private Job? Form
    {
        get
        {
            if (Connection is null || FallbackEncoding is null
                || !IsWholeNumber(Parallelism, 1, optional: true, out var parallelism)
                || !IsWholeNumber(DeadlockRetryCount, 0, optional: false, out var retries)
                || !IsWholeNumber(TimeLimit, 1, optional: true, out var timeLimit)
                || !IsWholeNumber(FileSizeLimit, 1, optional: false, out var fileSizeLimit))
            {
                return null;
            }

            return new(
                Selected?.Id ?? 0, Name.Trim(), FormFolder, Connection.Id, parallelism, FolderByFolder,
                ContinueOnFailure ? FailureMode.Continue : FailureMode.Stop, retries!.Value, timeLimit, fileSizeLimit!.Value,
                FallbackEncoding);
        }
    }

    /// <summary>Shows the Run view of the Job with the ID. Not while the editor has changes.</summary>
    public void Show(long jobId)
    {
        if (!IsDirty && Items.FirstOrDefault(j => j.Id == jobId) is { } job)
        {
            Selected = job;
            IsEditorOpen = false;
        }
    }

    /// <summary>Reads the Connections again. The editor keeps its changes.</summary>
    public void ConnectionsChanged()
    {
        var id = Connection?.Id;
        ConnectionOptions = _workspace.Connections();
        Connection = ConnectionOptions.FirstOrDefault(c => c.Id == id);
    }

    [RelayCommand(CanExecute = nameof(CanLeave))]
    private void New()
    {
        _beforeNew = Selected;
        Selected = null;
        Load(null);
        IsNew = true;
        IsEditorOpen = true;
    }

    private bool CanLeave() => !IsDirty;

    [RelayCommand(CanExecute = nameof(IsRunViewOpen))]
    private void Edit() => IsEditorOpen = true;

    [RelayCommand(CanExecute = nameof(CanLeave))]
    private void Back() => IsEditorOpen = false;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        try
        {
            Reload(_workspace.SaveJob(Form!));
        }
        catch (Exception e)
        {
            // The editor keeps the changes.
            _main.Dialog = new MessageDialog("The Job was not saved", e.Message, [_main.Button("Close", isCancel: true)]);
        }
    }

    private bool CanSave() => IsDirty && Form is { Name.Length: > 0, ScriptFolder.Length: > 0 };

    [RelayCommand(CanExecute = nameof(IsDirty))]
    private void Discard()
    {
        if (IsNew)
        {
            IsNew = false;
            IsEditorOpen = false;
            Selected = _beforeNew;
        }

        Load(Selected);
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void Delete()
    {
        var job = Selected!;
        _main.Dialog = new MessageDialog(
            "Delete this Job?",
            $"The Job \"{job.Name}\" and all its Runs go from the Workspace.",
            [
                _main.Button("Cancel", isCancel: true),
                _main.Button("Delete", isDanger: true, action: () =>
                {
                    try
                    {
                        _workspace.DeleteJob(job.Id);
                    }
                    catch (Exception e)
                    {
                        _main.Dialog = new MessageDialog("The Job was not deleted", e.Message, [_main.Button("Close", isCancel: true)]);
                    }

                    IsEditorOpen = false;
                    Reload(select: null);
                }),
            ]);
    }

    private bool CanDelete() => Selected is not null;

    [RelayCommand(CanExecute = nameof(CanGoToConnection))]
    private void GoToConnection() => _main.ShowConnection(BandConnection!.Id);

    private bool CanGoToConnection() => BandConnection is not null;

    partial void OnSelectedChanged(Job? value)
    {
        IsNew = false;
        IsEditorOpen = false; // a different Job shows its Run view
        Load(value);
    }

    /// <summary>Reads the list again, then shows the Job with the ID, or the first one. The editor stays open.</summary>
    private void Reload(long? select)
    {
        var editorOpen = IsEditorOpen;
        Items = _workspace.Jobs();
        IsNew = false;
        Selected = Items.FirstOrDefault(j => j.Id == select) ?? Items.FirstOrDefault();
        IsEditorOpen = editorOpen && Selected is not null;
        Load(Selected); // also when the selection did not change
        _main.Connections?.JobsChanged();
    }

    private void Load(Job? job)
    {
        HasRuns = job is not null && _workspace.HasRuns(job.Id);
        job ??= Defaults;
        Name = job.Name;
        ScriptFolder = job.ScriptFolder;
        Connection = ConnectionOptions.FirstOrDefault(c => c.Id == job.ConnectionId);
        Parallelism = job.Parallelism?.ToString(CultureInfo.InvariantCulture) ?? "";
        FolderByFolder = job.FolderByFolder;
        ContinueOnFailure = job.FailureMode == FailureMode.Continue;
        DeadlockRetryCount = job.DeadlockRetryCount.ToString(CultureInfo.InvariantCulture);
        TimeLimit = job.TimeLimitMinutes?.ToString(CultureInfo.InvariantCulture) ?? "";
        FileSizeLimit = job.FileSizeLimitMb.ToString(CultureInfo.InvariantCulture);
        FallbackEncoding = job.FallbackEncoding;
    }

    // Digits only, with spaces permitted at the two ends. An optional value can be empty: that gives null.
    private static bool IsWholeNumber(string text, int minimum, bool optional, out int? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
            return optional;
        if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < minimum)
            return false;
        value = number;
        return true;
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
                     nameof(IsEditing), nameof(IsRunViewOpen), nameof(IsDirty), nameof(ParallelismHelp), nameof(DuplicateLine),
                     nameof(BandConnection), nameof(BandAuthentication), nameof(BandLogin),
                 ])
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(name));
        }

        _raising = false;
        NewCommand.NotifyCanExecuteChanged();
        EditCommand.NotifyCanExecuteChanged();
        BackCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        DiscardCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        GoToConnectionCommand.NotifyCanExecuteChanged();
    }
}

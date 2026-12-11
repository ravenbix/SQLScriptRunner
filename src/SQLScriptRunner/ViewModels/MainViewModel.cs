using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SQLScriptRunner.Engine;

namespace SQLScriptRunner.ViewModels;

public record DialogButton(string Text, ICommand Command, bool IsCancel = false, bool IsDanger = false);

/// <summary>A dialog with a title, one message and buttons. Each button closes the dialog.</summary>
public record MessageDialog(string Title, string Message, IReadOnlyList<DialogButton> Buttons);

public partial class MainViewModel : ViewModelBase
{
    private readonly string _appStatePath;
    private readonly Func<string, Workspace> _open;
    private readonly Func<string, StorageProbeResult> _probe;

    // The sign-in of each Connection that an Active Run uses. A password is here only while such a Run is active.
    private readonly ConcurrentDictionary<long, (Connection Connection, string? Password)> _signIns = new();
    private RunEngine? _engine;

    /// <summary>
    /// App start: the Workspace of the command line, then the last Workspace when the file exists and the lock is free,
    /// then the start screen.
    /// </summary>
    public MainViewModel(
        string appStatePath, string? workspacePath = null, Func<string, Workspace>? open = null,
        Func<string, StorageProbeResult>? probe = null)
    {
        _appStatePath = appStatePath;
        _open = open ?? Workspace.Open;
        _probe = probe ?? StorageProbe.Probe;
        State = AppState.Load(appStatePath);
        Executor = new SqlClientExecutor(ConnectionString);

        if (workspacePath is not null)
            OpenWorkspace(workspacePath);
        else if (File.Exists(State.LastWorkspacePath))
            Open(State.LastWorkspacePath, _open, quietWhenLocked: true);
    }

    public AppState State { get; }

    /// <summary>The open Workspace. Null on the start screen.</summary>
    [ObservableProperty]
    public partial Workspace? Workspace { get; private set; }

    [ObservableProperty]
    public partial string? WorkspaceFileName { get; private set; }

    /// <summary>The full path of the open Workspace file.</summary>
    [ObservableProperty]
    public partial string? WorkspacePath { get; private set; }

    /// <summary>
    /// The content of the shared dialog host: a <see cref="MessageDialog"/> or a view model with a view. Null closes the dialog.
    /// </summary>
    [ObservableProperty]
    public partial object? Dialog { get; set; }

    /// <summary>The sign-in component of each connect of the UI. The UI tests set a fake.</summary>
    public ISignIn SignIn { get; set; } = new SqlSignIn();

    /// <summary>The Executor of each Run. The UI tests set a fake.</summary>
    public IExecutor Executor { get; set; }

    /// <summary>The Run engine of the open Workspace.</summary>
    public RunEngine? Engine => _engine;

    /// <summary>The keystore for the password of a SQL Server login. The UI tests set a fake.</summary>
    public IKeystore Keystore { get; set; } = new OsKeystore();

    /// <summary>The sound at the end of each Active Run. The UI tests set a fake.</summary>
    public ICompletionSound Sound { get; set; } = new CompletionSound();

    /// <summary>The Connections view of the open Workspace.</summary>
    [ObservableProperty]
    public partial ConnectionsViewModel? Connections { get; private set; }

    /// <summary>The Jobs view of the open Workspace.</summary>
    [ObservableProperty]
    public partial JobsViewModel? Jobs { get; private set; }

    /// <summary>The Jobs view is the view of the window (not Connections or Settings).</summary>
    [ObservableProperty]
    public partial bool IsJobsViewOpen { get; set; } = true;

    partial void OnIsJobsViewOpenChanged(bool value) => Jobs?.Seen();

    /// <summary>Asks the window for the Jobs view (true) or the Connections view (false).</summary>
    public event Action<bool>? ViewRequested;

    public void ShowJob(long jobId)
    {
        Jobs?.Show(jobId);
        ViewRequested?.Invoke(true);
    }

    public void ShowConnection(long connectionId)
    {
        Connections?.Show(connectionId);
        ViewRequested?.Invoke(false);
    }

    public void OpenWorkspace(string path) => Open(path, _open, quietWhenLocked: false);

    public void NewWorkspace(string path) => Open(path, Workspace.Create, quietWhenLocked: false);

    /// <summary>Stores the UI state and closes the Workspace.</summary>
    public void Close(double leftListWidth)
    {
        State.LeftListWidth = leftListWidth;
        State.Save(_appStatePath);
        CloseWorkspace();
    }

    /// <summary>
    /// Does work with the Workspace on the writer of the Run engine, and waits for it. All Workspace access of the UI goes
    /// through here, so that it never uses the Workspace at the same time as a Run. The writer never waits for the UI thread.
    /// </summary>
    internal T InWorkspace<T>(Func<Workspace, T> work) => _engine!.WorkspaceAsync(work).GetAwaiter().GetResult();

    internal void InWorkspace(Action<Workspace> work) => InWorkspace(workspace =>
    {
        work(workspace);
        return true;
    });

    /// <summary>Keeps the sign-in of a Connection for the sessions of a Run that starts now.</summary>
    internal void KeepSignIn(Connection connection, string? password) => _signIns[connection.Id] = (connection, password);

    /// <summary>No Active Run uses the Connection now.</summary>
    internal void ForgetSignIn(long connectionId) => _signIns.TryRemove(connectionId, out _);

    // The target comes from the Run. The sign-in comes from the Connection.
    private string ConnectionString(RunTarget target) => _signIns.TryGetValue(target.ConnectionId, out var signIn)
        ? SqlSignIn.ConnectionString(
            signIn.Connection with { Server = target.Server, Database = target.Database }, signIn.Password, OperatingSystem.IsWindows())
        : throw new InvalidOperationException("There is no sign-in for this Connection.");

    private void CloseWorkspace()
    {
        Connections = null;
        Jobs = null;
        // shortcut: the close waits for the Active Runs, and the window does not answer during the wait.
        // The ticket for close with Active Runs (#73) asks the user first and does a Force stop.
        _engine?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _engine = null;
        _signIns.Clear();
        Workspace?.Dispose();
        Workspace = null;
    }

    public DialogButton Button(string text, Action? action = null, bool isCancel = false, bool isDanger = false) =>
        new(text, new RelayCommand(() =>
        {
            Dialog = null;
            action?.Invoke();
        }), isCancel, isDanger);

    private void Open(string path, Func<string, Workspace> open, bool quietWhenLocked)
    {
        // The open Workspace holds its own lock: a second open of the same file gives "in use".
        // shortcut: an ordinal compare, so a different spelling of the same path gets the "in use" message.
        if (Workspace is not null && Path.GetFullPath(path) == WorkspacePath)
            return;

        Workspace workspace;
        try
        {
            workspace = open(path);
        }
        catch (WorkspaceLockedException)
        {
            if (!quietWhenLocked)
            {
                Dialog = new MessageDialog(
                    "The Workspace is in use",
                    "This Workspace is open in a different SQL Script Runner window. Close it there, then try again.",
                    [Button("Retry", () => Open(path, open, quietWhenLocked: false)), Button("Cancel", isCancel: true)]);
            }

            return;
        }
        catch (Exception e)
        {
            // Each failure of the open sequence refuses the Workspace. The message has the OS error or the reason.
            Dialog = new MessageDialog("The Workspace did not open", e.Message, [Button("Close", isCancel: true)]);
            return;
        }

        CloseWorkspace();
        _engine = new RunEngine(workspace, new CurrentExecutor(this));
        Workspace = workspace;
        Connections = new ConnectionsViewModel(workspace, this);
        Jobs = new JobsViewModel(workspace, this);
        WorkspaceFileName = Path.GetFileName(path);
        var fullPath = Path.GetFullPath(path);
        WorkspacePath = State.LastWorkspacePath = fullPath;
        State.Save(_appStatePath);

        if (workspace.UpgradeBackupPath is { } backup)
        {
            // One dialog at a time: the storage warning follows the notice.
            Dialog = new MessageDialog(
                "The Workspace was upgraded",
                $"SQL Script Runner upgraded this Workspace to the new version. The Upgrade backup is:\n{backup}",
                [Button("Close", () => WarnAboutStorage(fullPath), isCancel: true)]);
        }
        else
        {
            WarnAboutStorage(fullPath);
        }
    }

    /// <summary>The warning does not block: the Workspace is open before it shows.</summary>
    private void WarnAboutStorage(string path)
    {
        if (State.NoStorageWarningPaths.Contains(path))
            return;

        var probe = _probe(path);
        if (probe.Kind is not (StorageKind.Network or StorageKind.Synced))
            return;

        var storage = probe.Kind == StorageKind.Network ? "network storage" : "synced storage";
        Dialog = new MessageDialog(
            $"This Workspace is on {storage}",
            $"The Workspace file can become damaged on {storage}. Keep the Workspace on a local disk if possible."
            + $"\n\n{probe.Reason}",
            [
                Button("Do not warn again for this file", () =>
                {
                    State.NoStorageWarningPaths.Add(path);
                    State.Save(_appStatePath);
                }),
                Button("Close", isCancel: true),
            ]);
    }

    // Fake: the ticket for Stop and Force stop (#55) replaces it.
    [RelayCommand]
    private void OpenDialog() => Dialog = new MessageDialog(
        "Force stop this Run?",
        "Force stop cancels the Scripts in flight immediately. Each Script in flight becomes Interrupted.",
        [Button("Cancel", isCancel: true), Button("Force stop", isDanger: true)]);

    // The engine lives as long as the Workspace is open. The Executor can change (the UI tests set a fake).
    private sealed class CurrentExecutor(MainViewModel main) : IExecutor
    {
        public Task<IExecutorSession> OpenAsync(RunTarget target) => main.Executor.OpenAsync(target);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SQLScriptRunner.Engine;

namespace SQLScriptRunner.ViewModels;

// Fake data for the design C shell. The UI tickets replace it with the engine types.
public enum ScriptState { Succeeded, Pending, Running, Failed, Interrupted, ResolvedManually, Skipped }

public record FakeScript(string Path, ScriptState State, string Time);

public record DialogButton(string Text, ICommand Command, bool IsCancel = false, bool IsDanger = false);

/// <summary>A dialog with a title, one message and buttons. Each button closes the dialog.</summary>
public record MessageDialog(string Title, string Message, IReadOnlyList<DialogButton> Buttons);

public partial class MainViewModel : ViewModelBase
{
    private readonly string _appStatePath;
    private readonly Func<string, Workspace> _open;
    private readonly Func<string, StorageProbeResult> _probe;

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

        Scripts = [.. Enumerable.Range(0, 10_000).Select(FakeScriptAt)];
        ScriptStates = [.. Scripts.Select(s => s.State)];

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

    /// <summary>The keystore for the password of a SQL Server login. The UI tests set a fake.</summary>
    public IKeystore Keystore { get; set; } = new OsKeystore();

    /// <summary>The Connections view of the open Workspace.</summary>
    [ObservableProperty]
    public partial ConnectionsViewModel? Connections { get; private set; }

    /// <summary>The Jobs view of the open Workspace.</summary>
    [ObservableProperty]
    public partial JobsViewModel? Jobs { get; private set; }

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
        Connections = null;
        Jobs = null;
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

        Workspace?.Dispose();
        Workspace = workspace;
        Jobs = null; // the Jobs of the Workspace before this one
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

    // Fake Run data: the Run view shows it for a Job that has Runs. The Run ticket (#54) replaces it.
    public IReadOnlyList<FakeScript> Scripts { get; }

    public IReadOnlyList<ScriptState> ScriptStates { get; }

    public int Succeeded => Count(ScriptState.Succeeded);
    public int Running => Count(ScriptState.Running);
    public int FailedOrInterrupted => Count(ScriptState.Failed) + Count(ScriptState.Interrupted);
    public int Pending => Count(ScriptState.Pending);
    public int ResolvedOrSkipped => Count(ScriptState.ResolvedManually) + Count(ScriptState.Skipped);

    // Fake: the Run engine ticket replaces it.
    [RelayCommand]
    private void OpenDialog() => Dialog = new MessageDialog(
        "Force stop this Run?",
        "Force stop cancels the Scripts in flight immediately. Each Script in flight becomes Interrupted.",
        [Button("Cancel", isCancel: true), Button("Force stop", isDanger: true)]);

    private int Count(ScriptState state) => ScriptStates.Count(s => s == state);

    private static FakeScript FakeScriptAt(int i)
    {
        var state = i switch
        {
            >= 6208 => ScriptState.Pending,
            >= 6200 => ScriptState.Running,
            _ when i % 997 == 500 => ScriptState.Failed,
            _ when i % 1499 == 700 => ScriptState.Interrupted,
            _ when i % 2003 == 900 => ScriptState.ResolvedManually,
            _ when i % 2503 == 1100 => ScriptState.Skipped,
            _ => ScriptState.Succeeded,
        };
        var time = state is ScriptState.Pending or ScriptState.Skipped ? "" : $"{i % 7}.{i % 10} s";
        return new($"{i / 500 + 1:00}_folder/{i + 1:00000}_change.sql", state, time);
    }
}

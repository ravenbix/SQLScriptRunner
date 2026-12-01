using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>A Job in the job list, with its most recent Execution.</summary>
public sealed partial class JobItem : ObservableObject
{
    private readonly MainViewModel owner;

    public JobItem(Job job, Connection connection, Execution? execution, MainViewModel owner)
    {
        (Job, Connection, this.owner) = (job, connection, owner);
        if (execution is not null) Show(execution);
    }

    public Job Job { get; }
    public Connection Connection { get; }
    public string Name => Job.Name;
    public string Database => Job.Database;
    public string SignInText => $"SQL login {Connection.Login}";

    /// <summary>The Job's most recent Execution, live while its Pass runs; null before its first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExecution), nameof(ExecutionTitle), nameof(TargetText), nameof(InProgress),
        nameof(ListStatus), nameof(ListKey), nameof(ListWhen), nameof(StartTip))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial Execution? Execution { get; private set; }

    public ObservableCollection<ScriptItem> Scripts { get; } = [];

    /// <summary>Why the last Start ran nothing, such as the reason the connection failed; else null.</summary>
    [ObservableProperty] public partial string? StartError { get; private set; }

    /// <summary>True from Start until the Pass ends, including while the password is asked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartTip))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial bool Starting { get; private set; }

    public bool HasExecution => Execution is not null;
    public string ExecutionTitle => $"Execution {Execution?.Number}";
    public bool InProgress => Execution is { Result: null };

    /// <summary>The Target as the server reported it when the latest Pass connected.</summary>
    public string TargetText => Execution?.Passes is [.., var pass] ? $"{pass.ServerName}, {pass.DatabaseName}" : "";

    // Job list line.
    public string ListTarget => $"{Database} on {Connection.Name}";

    public string ListStatus => Execution switch
    {
        null => "Not executed yet",
        { Result: { } result } => $"{result}",
        { } running => $"Pass {running.Passes.Count}, {100 * running.Scripts.Count(s => s.Status is ScriptStatus.Succeeded or ScriptStatus.Failed) / running.Scripts.Count}%",
    };

    public string ListKey => Execution switch { null => "Never", { Result: { } result } => $"{result}", _ => "Running" };

    public string ListWhen => Execution?.Passes is not [var first, ..] ? ""
        : InProgress ? "Now"
        : first.StartedAt.ToLocalTime().Date == DateTime.Today ? first.StartedAt.ToLocalTime().ToString("HH:mm")
        : first.StartedAt.ToLocalTime().ToString("d MMM");

    public string StartTip => Starting || InProgress
        ? "Unavailable while a Pass is in progress."
        : "Start a new Execution. It runs every Script in the folder as it is on disk now.";

    private bool CanStart() => !Starting && !InProgress;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task Start()
    {
        StartError = null;
        Starting = true;
        try
        {
            // Created on the UI thread, so reports arrive on the UI thread.
            var progress = new Progress<Execution>(Show);
            // The core's file and database work runs off the UI thread; the Sign in dialog comes back to it.
            var execution = await Task.Run(() => owner.Runner.StartAsync(Job.Id,
                connection => Dispatcher.UIThread.InvokeAsync(() => owner.AskPassword(connection)), progress));
            if (execution is not null) Show(execution);
        }
        catch (TargetConnectionException ex)
        {
            StartError = $"Nothing ran: the connection failed. {ex.Message}";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            StartError = $"Nothing ran. {ex.Message}";
        }
        finally
        {
            Starting = false;
        }
    }

    private void Show(Execution execution)
    {
        // A snapshot can arrive after the final result; keep the one with the most progress.
        if (Execution is { } shown && shown.Id == execution.Id && shown.Result is not null && execution.Result is null) return;
        Execution = execution;
        if (Scripts.Count != execution.Scripts.Count || Scripts.Where((s, i) => s.Script.Path != execution.Scripts[i].Path).Any())
        {
            Scripts.Clear();
            for (var i = 0; i < execution.Scripts.Count; i++) Scripts.Add(new ScriptItem(i + 1, execution.Scripts[i]));
        }
        else
            for (var i = 0; i < execution.Scripts.Count; i++) Scripts[i].Script = execution.Scripts[i];
        OnPropertyChanged(nameof(ListStatus));
    }
}

/// <summary>A Script of the shown Execution, with its latest Attempt.</summary>
public sealed partial class ScriptItem(int number, Script script) : ObservableObject
{
    public int Number { get; } = number;
    // Stored with /, shown with the platform separator.
    public string Path { get; } = script.Path.Replace('/', System.IO.Path.DirectorySeparatorChar);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusKey), nameof(Error), nameof(HasError))]
    public partial Script Script { get; set; } = script;

    /// <summary>The status as text. Status styles use it as their tag.</summary>
    public string StatusKey => $"{Script.Status}";
    public string? Error => Script.Error;
    public bool HasError => Script.Error is not null;
}

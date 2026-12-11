using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SQLScriptRunner.ViewModels;

// Fake data for the design C shell. The UI tickets replace it with the engine types.
public enum ScriptState { Succeeded, Pending, Running, Failed, Interrupted, ResolvedManually, Skipped }

public record FakeScript(string Path, ScriptState State, string Time);

public record FakeJob(
    string Name, string RunState, bool HasActiveRun, string Connection, string Database, string Server,
    string Authentication, string Login, bool DisplayWarning);

public partial class MainViewModel : ViewModelBase
{
    public MainViewModel()
    {
        SelectedJob = Jobs[0];
        Scripts = [.. Enumerable.Range(0, 10_000).Select(FakeScriptAt)];
        ScriptStates = [.. Scripts.Select(s => s.State)];
    }

    public IReadOnlyList<FakeJob> Jobs { get; } =
    [
        new("Release 2026.12 to UAT", "Running", true, "Sales UAT", "SalesDb_UAT", "sql-uat-02.corp.example", "SQL Server login", "deploy_uat", false),
        new("Release 2026.12 to Production", "Unfinished", false, "Sales Production", "SalesDb", "sql-prod-01.corp.example", "SQL Server login", "deploy_prod", true),
        new("Reference data refresh", "Completed", false, "Reference data", "RefData", "refdata.database.example", "Microsoft Entra ID", "account selected at sign-in", false),
    ];

    [ObservableProperty]
    public partial FakeJob SelectedJob { get; set; }

    public IReadOnlyList<FakeScript> Scripts { get; }

    public IReadOnlyList<ScriptState> ScriptStates { get; }

    public int Succeeded => Count(ScriptState.Succeeded);
    public int Running => Count(ScriptState.Running);
    public int FailedOrInterrupted => Count(ScriptState.Failed) + Count(ScriptState.Interrupted);
    public int Pending => Count(ScriptState.Pending);
    public int ResolvedOrSkipped => Count(ScriptState.ResolvedManually) + Count(ScriptState.Skipped);

    [ObservableProperty]
    public partial bool IsDialogOpen { get; set; }

    [RelayCommand]
    private void OpenDialog() => IsDialogOpen = true;

    [RelayCommand]
    private void CloseDialog() => IsDialogOpen = false;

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

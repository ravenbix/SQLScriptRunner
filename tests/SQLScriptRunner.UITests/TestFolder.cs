using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using SQLScriptRunner.Engine;
using SQLScriptRunner.Engine.Tests;
using SQLScriptRunner.ViewModels;
using SQLScriptRunner.Views;

namespace SQLScriptRunner.UITests;

/// <summary>A temporary folder for the app state file and the Workspaces of one test. The tests never use the real user folders.</summary>
internal sealed class TestFolder : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ssr-ui-tests-");
    private readonly List<MainWindow> _windows = [];

    /// <summary>The Executor of each window of this test. No test connects to a server.</summary>
    public FakeExecutor Executor { get; } = new();

    /// <summary>The completion sound of each window of this test.</summary>
    public FakeSound Sound { get; } = new();

    /// <summary>The Scripts of <see cref="OpenActiveRunAsync"/> wait for it. Dispose completes it.</summary>
    public TaskCompletionSource Hold { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string AppStatePath => PathOf("state.json");

    public string PathOf(string name) => Path.Combine(_folder.FullName, name);

    /// <summary>App start. The file picker gives <paramref name="picked"/>.</summary>
    public MainWindow Start(string? argument = null, string? picked = null, Func<string, Workspace>? open = null,
        Func<string, StorageProbeResult>? probe = null)
    {
        var window = new MainWindow
        {
            DataContext = new MainViewModel(AppStatePath, argument, open, probe) { Executor = Executor, Keystore = new FakeKeystore(), Sound = Sound },
            PickWorkspaceFile = _ => Task.FromResult(picked),
        };
        _windows.Add(window);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    /// <summary>The shell with a new Workspace open.</summary>
    public MainWindow OpenShell()
    {
        var path = PathOf($"shell-{_windows.Count}.ssrw");
        Workspace.Create(path).Dispose();
        return Start(path);
    }

    /// <summary>The shell with one Job whose Latest Run has 10,000 Scripts and is Unfinished.</summary>
    public MainWindow OpenRunView()
    {
        var path = PathOf($"run-{_windows.Count}.ssrw");
        using (var workspace = Workspace.Create(path))
        {
            var connection = workspace.SaveConnection(
                new(0, "Sales UAT", "sql-uat-02.corp.example", "SalesDb_UAT", AuthMode.Sql, "deploy_uat", false, null, false));
            var job = workspace.SaveJob(new(0, "Release", "scripts", connection));
            using var run = workspace.Connection.CreateCommand();
            run.CommandText = $"""
                INSERT INTO run (job_id, connection_id, server, database, script_folder, folder_by_folder, machine_name,
                  display_warning, parallelism, failure_mode, deadlock_retry_count, fallback_encoding, created_at)
                VALUES ({job}, {connection}, 's', 'd', 'scripts', 0, 'm', 0, 1, 'stop', 2, 'windows-1252', 0)
                """;
            run.ExecuteNonQuery();
            run.CommandText = """
                WITH RECURSIVE n (i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM n WHERE i < 9999)
                INSERT INTO run_script (run_id, ordinal, path, state, started_at, ended_at)
                SELECT (SELECT MAX(id) FROM run), i + 1, printf('%02d_folder/%05d_change.sql', i / 500 + 1, i + 1),
                       CASE WHEN i >= 6200 THEN 'pending' WHEN i % 997 = 500 THEN 'failed' ELSE 'succeeded' END,
                       CASE WHEN i < 6200 THEN i END, CASE WHEN i < 6200 THEN i + 1500 END
                FROM n
                """;
            run.ExecuteNonQuery();
        }

        return Start(path);
    }

    /// <summary>The shell with one Job that has an Active Run: its one Script waits for <see cref="Hold"/>.</summary>
    public async Task<MainWindow> OpenActiveRunAsync()
    {
        var path = PathOf($"active-{_windows.Count}.ssrw");
        Directory.CreateDirectory(PathOf("scripts"));
        File.WriteAllText(PathOf("scripts/a.sql"), "SELECT 1");
        using (var workspace = Workspace.Create(path))
        {
            var connection = workspace.SaveConnection(new(0, "Sales UAT", "sql-uat-02.corp.example", "SalesDb_UAT", AuthMode.Windows, null, false, null, false));
            workspace.SaveJob(new(0, "Release", "scripts", connection));
        }

        Executor.Run = async (_, _) =>
        {
            await Hold.Task;
            return new ScriptOutcome.Succeeded();
        };
        var window = Start(path);
        var jobs = ((MainViewModel)window.DataContext!).Jobs!;
        _ = jobs.StartRunAsync(jobs.Selected!, password: null);
        while (jobs.SelectedRow!.Running == 0)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }

        return window;
    }

    public void Dispose()
    {
        Hold.TrySetResult(); // the close of a window waits for its Active Runs
        foreach (var window in _windows)
            window.Close(); // releases the lock of its Workspace
        Application.Current!.RequestedThemeVariant = ThemeVariant.Default; // a Theme selection of this test must not go to the next test
        _folder.Delete(recursive: true);
    }
}

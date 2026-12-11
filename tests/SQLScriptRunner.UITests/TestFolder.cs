using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using SQLScriptRunner.Engine;
using SQLScriptRunner.ViewModels;
using SQLScriptRunner.Views;

namespace SQLScriptRunner.UITests;

/// <summary>A temporary folder for the app state file and the Workspaces of one test. The tests never use the real user folders.</summary>
internal sealed class TestFolder : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ssr-ui-tests-");
    private readonly List<MainWindow> _windows = [];

    public string AppStatePath => PathOf("state.json");

    public string PathOf(string name) => Path.Combine(_folder.FullName, name);

    /// <summary>App start. The file picker gives <paramref name="picked"/>.</summary>
    public MainWindow Start(string? argument = null, string? picked = null, Func<string, Workspace>? open = null,
        Func<string, StorageProbeResult>? probe = null)
    {
        var window = new MainWindow
        {
            DataContext = new MainViewModel(AppStatePath, argument, open, probe),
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

    public void Dispose()
    {
        foreach (var window in _windows)
            window.Close(); // releases the lock of its Workspace
        Application.Current!.RequestedThemeVariant = ThemeVariant.Default; // a Theme selection of this test must not go to the next test
        _folder.Delete(recursive: true);
    }
}

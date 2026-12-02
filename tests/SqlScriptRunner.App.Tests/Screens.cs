using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.App.Tests;

/// <summary>
/// A temp data folder with a real SQLite file, the fake target database and the App's windows, deleted after the test.
/// Saves PNGs of rendered screens to artifacts/screenshots at the repository root, for a person to check against VERDICT.md.
/// </summary>
public sealed class Screens : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("ssr-app-test-").FullName;
    private readonly List<Window> windows = [];

    public Screens() => Runner = new ScriptRunner(ScriptRunner.DatabasePath(root), Target, secretStore: new FakeSecretStore());

    public FakeTargetDatabase Target { get; } = new();

    public ScriptRunner Runner { get; }

    /// <summary>A script folder in the temp folder with the given files.</summary>
    public string Folder(string name, params (string Path, string Sql)[] scripts)
    {
        var folder = Path.Combine(root, name);
        Directory.CreateDirectory(folder);
        foreach (var (path, sql) in scripts)
        {
            var file = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, sql);
        }
        return folder;
    }

    public MainWindow MainWindow(MainViewModel? viewModel = null) => Show(new MainWindow(viewModel ?? new MainViewModel(Runner)));

    public T Show<T>(T window) where T : Window
    {
        windows.Add(window);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    /// <summary>Renders the window and saves it as name.png. Returns the path.</summary>
    public static string Png(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Nothing was rendered.");
        var path = Path.Combine(ScreenshotFolder, name + ".png");
        frame.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        return path;
    }

    private static string ScreenshotFolder { get; } = Directory.CreateDirectory(Path.Combine(RepositoryRoot(), "artifacts", "screenshots")).FullName;

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SqlScriptRunner.slnx"))) return dir.FullName;
        throw new InvalidOperationException("SqlScriptRunner.slnx is not found above the test output.");
    }

    public void Dispose()
    {
        foreach (var window in windows) window.Close();
        Dispatcher.UIThread.RunJobs();
        Directory.Delete(root, recursive: true);
    }
}

using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SQLScriptRunner.Engine;
using SQLScriptRunner.ViewModels;
using SQLScriptRunner.Views;
using Xunit;

namespace SQLScriptRunner.UITests;

/// <summary>The end of a Run: the unseen dot and the completion sound (section 12.11 of the spec). The sound is a fake.</summary>
public sealed class RunEndTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Dispose()
    {
        _gate.TrySetResult();
        _folder.Dispose();
    }

    /// <summary>The Jobs "Hotfix" and "Release" with one Script each. The Scripts wait for the gate. "Hotfix" is selected.</summary>
    private MainWindow Open()
    {
        var scripts = _folder.PathOf("scripts");
        Directory.CreateDirectory(scripts);
        File.WriteAllText(System.IO.Path.Combine(scripts, "a.sql"), "SELECT 1");
        var path = _folder.PathOf("releases.ssrw");
        using (var workspace = Workspace.Create(path))
        {
            var id = workspace.SaveConnection(new(0, "Sales UAT", "sql-uat-02.corp.example", "SalesDb_UAT", AuthMode.Windows, null, false, null, false));
            workspace.SaveJob(new(0, "Release", scripts, id));
            workspace.SaveJob(new(0, "Hotfix", scripts, id));
        }

        _folder.Executor.Run = async (_, _) =>
        {
            await _gate.Task;
            return new ScriptOutcome.Succeeded();
        };
        var window = _folder.Start(path);
        Assert.Equal("Hotfix", Jobs(window).Selected!.Name);
        return window;
    }

    private static JobsViewModel Jobs(Window window) => ((MainViewModel)window.DataContext!).Jobs!;

    private static JobRow Row(Window window, string job) => Jobs(window).Rows.Single(r => r.Job.Name == job);

    private async Task RunToTheEndAsync(Window window, string job)
    {
        _ = Jobs(window).StartRunAsync(Row(window, job).Job, password: null);
        await Until(() => Row(window, job).Running == 1, "the Script runs");
        _gate.SetResult();
        await Until(() => Row(window, job).IsCompleted, "the Run is Completed");
    }

    private static void Select(Window window, string job)
    {
        Jobs(window).Selected = Row(window, job).Job;
        Dispatcher.UIThread.RunJobs();
    }

    private static void Tab(Window window, string name)
    {
        window.FindControl<RadioButton>(name)!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
    }

    private static bool Shows(Window window, string name) =>
        window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name && c.IsEffectivelyVisible);

    /// <summary>The names of the rows of the left list that show the unseen dot.</summary>
    private static string[] DotRows(Window window) =>
    [
        .. window.FindControl<ListBox>("JobList")!.GetVisualDescendants().OfType<ListBoxItem>()
            .Where(row => row.GetVisualDescendants().OfType<Shape>().Any(s => s.Name == "UnseenDot" && s.IsEffectivelyVisible))
            .Select(row => ((JobRow)row.DataContext!).Job.Name),
    ];

    private static async Task Until(Func<bool> condition, string what)
    {
        var time = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(time.Elapsed < TimeSpan.FromSeconds(10), $"Not in 10 s: {what}");
            await Task.Delay(10, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task A_Run_that_ends_out_of_view_gives_one_sound_and_a_dot_until_the_user_selects_its_Job()
    {
        var window = Open();
        Tab(window, "ConnectionsTab");

        await RunToTheEndAsync(window, "Release");

        Assert.Equal(1, _folder.Sound.Plays);
        Assert.False(Shows(window, "DialogBackdrop"));
        Assert.True(window.FindControl<RadioButton>("ConnectionsTab")!.IsChecked);
        Assert.Equal("Hotfix", Jobs(window).Selected!.Name);
        Assert.True(Shows(window, "JobsTabDot"));

        Tab(window, "JobsTab");
        Assert.False(Shows(window, "JobsTabDot"));
        Assert.Equal(["Release"], DotRows(window));

        Select(window, "Release");
        Assert.Empty(DotRows(window));
        Assert.Equal(1, _folder.Sound.Plays);
    }

    [AvaloniaFact]
    public async Task The_Run_in_view_gives_one_sound_and_no_dot()
    {
        var window = Open();
        Select(window, "Release");

        await RunToTheEndAsync(window, "Release");

        Assert.Equal(1, _folder.Sound.Plays);
        Assert.Empty(DotRows(window));
        Assert.False(Shows(window, "JobsTabDot"));
    }

    [AvaloniaFact]
    public async Task A_Run_that_ends_while_its_Job_editor_is_open_gets_a_dot_that_goes_with_Back()
    {
        var window = Open();
        Select(window, "Release");
        Jobs(window).EditCommand.Execute(null);

        await RunToTheEndAsync(window, "Release");

        Assert.Equal(["Release"], DotRows(window));
        Jobs(window).BackCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(DotRows(window));
    }

    [AvaloniaFact]
    public void The_sound_is_a_short_16_bit_mono_PCM_WAV()
    {
        var wav = CompletionSound.Wav;

        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(wav.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(4)));
        Assert.Equal("WAVEfmt ", Encoding.ASCII.GetString(wav, 8, 8));
        Assert.Equal(16, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(16)));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(20))); // PCM
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22))); // mono
        var rate = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24));
        Assert.Equal(rate * 2, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(28)));
        Assert.Equal(2, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(32)));
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34)));
        Assert.Equal("data", Encoding.ASCII.GetString(wav, 36, 4));
        var data = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40));
        Assert.Equal(wav.Length - 44, data);
        Assert.InRange(data / 2.0 / rate, 0.05, 0.5); // seconds
    }
}

/// <summary>Counts the sounds. No test plays a real sound.</summary>
internal sealed class FakeSound : ICompletionSound
{
    public int Plays { get; private set; }

    public void Play() => Plays++;
}

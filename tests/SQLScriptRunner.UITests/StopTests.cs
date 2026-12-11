using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SQLScriptRunner.Engine;
using SQLScriptRunner.ViewModels;
using Xunit;

namespace SQLScriptRunner.UITests;

/// <summary>Stop and Force stop in the Run view (sections 11.7 and 12.4 of the spec), with the fake Executor.</summary>
public sealed class StopTests : IDisposable
{
    private const string ForceStopNote = "The server can still run or roll back work. Scripts can wait on locks until it finishes.";

    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static JobRow Row(Window window) => ((MainViewModel)window.DataContext!).Jobs!.SelectedRow!;

    private static Button Button(Window window, string name) => window.FindControl<Button>(name)!;

    private static string? Text(Window window, string name) => window.FindControl<TextBlock>(name)!.Text;

    private static bool Shows(Window window, string name) => window.FindControl<Control>(name)!.IsEffectivelyVisible;

    private static void Click(Window window, Control control)
    {
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void ClickDialogButton(Window window, string text) => Click(
        window, window.FindControl<Control>("Dialog")!.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, text)));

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
    public async Task Stop_shows_Stopping_until_the_Script_in_flight_ends_and_then_both_commands_are_disabled()
    {
        var window = await _folder.OpenActiveRunAsync();
        var (stop, forceStop) = (Button(window, "StopCommand"), Button(window, "ForceStopCommand"));
        Assert.True(stop.IsEffectivelyEnabled);
        Assert.True(forceStop.IsEffectivelyEnabled);
        Assert.Equal("Let the Scripts in flight finish. Start nothing new.", ToolTip.GetTip(stop));
        Assert.Equal("Close the connections of the Scripts in flight. They become Interrupted.", ToolTip.GetTip(forceStop));

        Click(window, stop);
        await Until(() => Row(window).StateText == "Stopping", "the Run is Stopping");

        Assert.Equal("Stopping", Text(window, "RunPillText"));
        Assert.Contains("Running", window.FindControl<Border>("RunPill")!.Classes); // blue
        Assert.StartsWith("Stopping", Row(window).StateLine, StringComparison.Ordinal);
        Assert.False(stop.IsEffectivelyEnabled);
        Assert.True(forceStop.IsEffectivelyEnabled);

        _folder.Hold.SetResult();
        await Until(() => Row(window).IsCompleted, "the Run is Completed");
        Assert.False(stop.IsEffectivelyEnabled);
        Assert.False(forceStop.IsEffectivelyEnabled);
        Assert.False(Shows(window, "ForceStopNote"));
    }

    [AvaloniaFact]
    public async Task Force_stop_asks_first_then_the_Script_is_Interrupted_and_the_note_shows()
    {
        var window = await _folder.OpenActiveRunAsync();

        Click(window, Button(window, "ForceStopCommand"));
        ClickDialogButton(window, "Cancel");
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Row(window).IsRunning);
        Assert.Equal(0, _folder.Executor.Aborted);

        Click(window, Button(window, "ForceStopCommand"));
        ClickDialogButton(window, "Force stop");
        await Until(() => Row(window).IsUnfinished, "the Run is Unfinished");

        Assert.Equal(1, Row(window).Interrupted);
        Assert.Equal("Unfinished: 1 Interrupted", Row(window).StateLine);
        Assert.True(Shows(window, "ForceStopNote"));
        Assert.Equal(ForceStopNote, Text(window, "ForceStopNote"));
        Assert.False(Button(window, "StopCommand").IsEffectivelyEnabled);
        Assert.False(Button(window, "ForceStopCommand").IsEffectivelyEnabled);
        await Until(() => _folder.Executor.Aborted == 1, "the session is aborted");
    }

    [AvaloniaFact]
    public void Stop_and_Force_stop_are_disabled_when_no_Run_is_Active()
    {
        var window = _folder.OpenRunView(); // the Latest Run is Unfinished

        Assert.False(Button(window, "StopCommand").IsEffectivelyEnabled);
        Assert.False(Button(window, "ForceStopCommand").IsEffectivelyEnabled);
        Assert.False(Shows(window, "ForceStopNote"));
    }
}

using System;
using System.Diagnostics;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SQLScriptRunner.Controls;
using Xunit;

namespace SQLScriptRunner.UITests;

public class TenThousandScriptsTests(ITestOutputHelper output)
{
    // The times go to the test output. They are a measurement, not a limit: the Skia renderer here draws on the CPU.
    [AvaloniaFact]
    public void The_Run_map_and_the_Script_list_show_10_000_Scripts()
    {
        var watch = Stopwatch.StartNew();
        using var folder = new TestFolder();
        var window = folder.OpenRunView();
        window.CaptureRenderedFrame();
        output.WriteLine($"Open the shell and draw the first frame: {watch.ElapsedMilliseconds} ms");

        output.WriteLine($"Frame with no change (the cost of the capture): median {MedianMs(() => { })} ms");

        var map = window.FindControl<RunMap>("RunMap")!;
        Assert.Equal(10_000, map.States!.Count);
        Assert.InRange(map.Bounds.Height, 2, 90);
        output.WriteLine($"Run map: {map.Bounds.Width} x {map.Bounds.Height} px, median frame {MedianMs(() => map.InvalidateVisual())} ms");

        var list = window.FindControl<ListBox>("ScriptList")!;
        Assert.Equal(10_000, list.ItemCount);
        var row = 0;
        var scroll = MedianMs(() => list.ScrollIntoView(row += 499));
        Assert.NotNull(list.ContainerFromIndex(row));
        var rows = list.GetRealizedContainers().Count();
        Assert.InRange(rows, 1, 100);
        output.WriteLine($"Script list: {rows} rows exist for 10,000 Scripts, median frame after a jump of 499 rows {scroll} ms");

        double MedianMs(Action change)
        {
            var times = Enumerable.Range(0, 20).Select(_ =>
            {
                change();
                watch.Restart();
                Dispatcher.UIThread.RunJobs();
                window.CaptureRenderedFrame();
                return watch.Elapsed.TotalMilliseconds;
            }).Order().ToList();
            return Math.Round(times[times.Count / 2], 1);
        }
    }
}

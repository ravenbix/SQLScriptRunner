using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using SQLScriptRunner.Controls;
using SQLScriptRunner.ViewModels;
using Xunit;

namespace SQLScriptRunner.UITests;

/// <summary>The Run map of a Run with 10,000 Scripts: 6,200 done (some failed), then pending.</summary>
public sealed class RunMapTests : System.IDisposable
{
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    // The centre of the cell of the Script at this index, in window coordinates.
    private static Point CellCentre(Window window, RunMap map, int index)
    {
        var (side, columns) = RunMap.CellLayout(map.Bounds.Width, map.States!.Count);
        return map.TranslatePoint(new Point(index % columns * side + side / 2, index / columns * side + side / 2), window)!.Value;
    }

    [AvaloniaFact]
    public void A_click_on_a_cell_that_the_filter_hides_clears_the_filter_selects_the_Script_and_scrolls_the_list_to_it()
    {
        var window = _folder.OpenRunView();
        var row = ((MainViewModel)window.DataContext!).Jobs!.SelectedRow!;
        row.FailedOrInterruptedOn = true;
        Dispatcher.UIThread.RunJobs();
        var list = window.FindControl<ListBox>("ScriptList")!;
        Assert.Equal(6, list.ItemCount);

        var map = window.FindControl<RunMap>("RunMap")!;
        var at = CellCentre(window, map, 7000);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.False(row.IsFiltered);
        Assert.Equal("All Scripts", window.FindControl<TextBlock>("ListHeading")!.Text);
        Assert.Equal(10_000, list.ItemCount);
        Assert.Equal("15_folder/07001_change.sql", (list.SelectedItem as ScriptRow)?.Path);
        Assert.NotNull(list.ContainerFromIndex(7000));
        Assert.Equal(7000, map.SelectedIndex);
    }

    [AvaloniaFact]
    public void A_click_on_a_cell_that_the_filter_shows_keeps_the_filter()
    {
        var window = _folder.OpenRunView();
        var row = ((MainViewModel)window.DataContext!).Jobs!.SelectedRow!;
        row.FailedOrInterruptedOn = true;
        Dispatcher.UIThread.RunJobs();

        // i % 997 == 500 failed: 500 is the first failed Script.
        var at = CellCentre(window, window.FindControl<RunMap>("RunMap")!, 500);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.True(row.FailedOrInterruptedOn);
        Assert.Equal("02_folder/00501_change.sql", (window.FindControl<ListBox>("ScriptList")!.SelectedItem as ScriptRow)?.Path);
    }

    [AvaloniaFact]
    public void The_tooltip_follows_the_pointer_and_gives_the_path_and_the_state_of_the_cell()
    {
        var window = _folder.OpenRunView();
        var map = window.FindControl<RunMap>("RunMap")!;

        window.MouseMove(CellCentre(window, map, 500));
        Assert.Equal("02_folder/00501_change.sql\n✕ Failed", ToolTip.GetTip(map));

        var at = CellCentre(window, map, 9999);
        window.MouseMove(at);
        Assert.Equal("20_folder/10000_change.sql\nPending", ToolTip.GetTip(map));
        var local = window.TranslatePoint(at, map)!.Value;
        Assert.Equal(local.X, ToolTip.GetHorizontalOffset(map), 0.01);
    }
}

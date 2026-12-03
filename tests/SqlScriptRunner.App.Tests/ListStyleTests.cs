using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace SqlScriptRunner.App.Tests;

/// <summary>Selected rows keep still and keep their pills visible, and the run strip colours stand out from Surface.</summary>
public sealed class ListStyleTests : IDisposable
{
    private readonly Screens screens = new();

    public void Dispose()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
        screens.Dispose();
    }

    private static Color Token(string key, ThemeVariant theme) =>
        Application.Current!.TryGetResource(key, theme, out var value) && value is ISolidColorBrush brush
            ? brush.Color : throw new KeyNotFoundException(key);

    // WCAG 2.2 relative luminance and contrast ratio.
    private static double Contrast(Color a, Color b)
    {
        static double Channel(byte c) => c / 255.0 <= 0.04045 ? c / 255.0 / 12.92 : Math.Pow((c / 255.0 + 0.055) / 1.055, 2.4);
        static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    [AvaloniaFact]
    public void Contrast_matches_known_values()
    {
        Assert.Equal(21.0, Contrast(Colors.Black, Colors.White), 2);
        Assert.Equal(1.90, Contrast(Color.Parse("#B4BDC7"), Colors.White), 2);
    }

    [AvaloniaTheory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void The_run_strip_colours_are_at_least_3_to_1_against_Surface_and_Earlier_differs_from_Succeeded(string name)
    {
        var theme = name == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        var surface = Token("Surface", theme);

        foreach (var key in new[] { "QueuedSig", "EarlierSig", "CancelledSig", "RunningSig", "SucceededSig", "FailedSig" })
            Assert.True(Contrast(Token(key, theme), surface) >= 3, $"{key} is {Contrast(Token(key, theme), surface):0.00}:1 in {name}");
        Assert.NotEqual(Token("SucceededSig", theme), Token("EarlierSig", theme));
    }

    [AvaloniaTheory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void An_Earlier_cell_and_a_Succeeded_cell_on_the_run_strip_are_at_least_1_5_to_1(string name)
    {
        var theme = name == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        var contrast = Contrast(Token("EarlierSig", theme), Token("SucceededSig", theme));

        Assert.True(contrast >= 1.5, $"EarlierSig is {contrast:0.00}:1 against SucceededSig in {name}");
    }

    private (Window Window, ListBox List) PlainList(params Control[] rows)
    {
        var list = new ListBox { Classes = { "plain" }, ItemsSource = rows };
        var window = screens.Show(new Window { Width = 400, Height = 300, Content = list });
        return (window, list);
    }

    [AvaloniaFact]
    public void A_row_keeps_its_x_position_when_it_is_selected()
    {
        var label = new TextBlock { Text = "Release 44" };
        var (window, list) = PlainList(label, new TextBlock { Text = "Hotfix" });
        var before = label.TranslatePoint(new Point(), window)!.Value.X;

        list.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(before, label.TranslatePoint(new Point(), window)!.Value.X);
    }

    [AvaloniaTheory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void A_pill_on_a_selected_row_has_a_visible_edge(string name)
    {
        var theme = name == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        Application.Current!.RequestedThemeVariant = theme;
        var tags = new[] { "Queued", "Running", "Succeeded", "Earlier", "Failed", "Cancelled" };
        var pills = tags.Select(t => new Border { Classes = { "pill" }, Tag = t, Child = new TextBlock { Text = t } }).ToArray();
        var (_, list) = PlainList(pills);
        var sizes = pills.Select(p => p.Bounds.Size).ToArray();

        list.SelectionMode = SelectionMode.Multiple;
        list.SelectAll();
        Dispatcher.UIThread.RunJobs();

        var selection = Token("Selection", theme);
        foreach (var pill in pills)
        {
            Assert.True(pill.BorderThickness.Left >= 1, $"{pill.Tag} has no edge");
            var edge = ((ISolidColorBrush)pill.BorderBrush!).Color;
            Assert.True(Contrast(edge, selection) >= 3, $"{pill.Tag} edge is {Contrast(edge, selection):0.00}:1 on Selection in {name}");
        }
        Assert.Equal(sizes, pills.Select(p => p.Bounds.Size).ToArray());
    }
}

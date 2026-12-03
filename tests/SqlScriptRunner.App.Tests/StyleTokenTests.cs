using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;

namespace SqlScriptRunner.App.Tests;

/// <summary>Colours come from the tokens in App.axaml, the shared styles are in Styles.axaml, and text uses one type scale.</summary>
public sealed class StyleTokenTests
{
    private static readonly string AppFolder = Path.Combine(Screens.RepositoryRoot(), "src", "SqlScriptRunner.App");

    private static IEnumerable<string> Axaml(string except) =>
        Directory.EnumerateFiles(AppFolder, "*.axaml").Where(f => Path.GetFileName(f) != except);

    [Fact]
    public void No_axaml_file_outside_App_axaml_has_a_colour_literal()
    {
        // A hex colour or a named colour (Transparent is not a colour).
        var literal = new Regex("\"#[0-9A-Fa-f]{3,8}\"|\"(White|Black|Red|Green|Blue|Gray|Grey|Yellow|Orange)\"");
        var found = Axaml("App.axaml")
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (File: Path.GetFileName(f), Line: i + 1, Text: line)))
            .Where(x => literal.IsMatch(x.Text))
            .Select(x => $"{x.File}:{x.Line}");
        Assert.Empty(found);
    }

    [Theory]
    [InlineData("StackPanel.fld")]
    [InlineData("Grid.setting")]
    public void A_shared_style_is_defined_only_in_Styles_axaml(string selector)
    {
        var style = $"Selector=\"{selector}\"";
        Assert.Empty(Axaml("Styles.axaml").Where(f => File.ReadAllText(f).Contains(style)).Select(Path.GetFileName));
        Assert.Contains(style, File.ReadAllText(Path.Combine(AppFolder, "Styles.axaml")));
    }

    private static IEnumerable<(string File, int Line, string Text)> Lines() =>
        Axaml(except: "").SelectMany(f => File.ReadLines(f).Select((line, i) => (Path.GetFileName(f), i + 1, line)));

    [Fact]
    public void No_axaml_element_sets_an_inline_font_size()
    {
        var inline = new Regex(@"\sFontSize=""");
        Assert.Empty(Lines().Where(x => inline.IsMatch(x.Text)).Select(x => $"{x.File}:{x.Line}"));
    }

    [Fact]
    public void Each_font_size_in_the_styles_is_on_the_five_size_scale()
    {
        int[] scale = [12, 14, 15, 18, 24];
        var setter = new Regex(@"Property=""FontSize""\s+Value=""([^""]+)""");
        var sizes = Lines().SelectMany(x => setter.Matches(x.Text).Select(m => (x.File, x.Line, Size: m.Groups[1].Value))).ToList();
        Assert.NotEmpty(sizes);
        Assert.Empty(sizes.Where(s => !scale.Contains(int.TryParse(s.Size, out var n) ? n : -1)).Select(s => $"{s.File}:{s.Line} {s.Size}"));
    }

    [AvaloniaFact]
    public async Task The_percentage_the_counters_the_times_and_the_number_column_have_fixed_width_digits()
    {
        using var screens = new Screens();
        var folder = screens.Folder("release", ("01.sql", "select 1"), ("02.sql", "select 2"));
        var connection = screens.Runner.AddConnection("SQL01 test", "sql01", "deploy_svc", "Sales");
        var job = screens.Runner.AddJob("Release 44", connection.Id, "Sales", folder);
        await screens.Runner.Start(job.Id, new SqlScriptRunner.Tests.Fakes.FakePassPrompts()).Completion;
        var viewModel = new MainViewModel(screens.Runner) { JobTab = MainViewModel.ExecutionTab };
        viewModel.SelectedJob!.SelectedScript = viewModel.SelectedJob.Scripts[0];
        var window = screens.MainWindow(viewModel);

        // A number on the Execution tab that changes while a Pass runs: a count, a percentage or a time.
        var number = new Regex(@"^(\d+|\d+%|\d\d:\d\d:\d\d)$");
        var numbers = window.GetVisualDescendants().OfType<ExecutionView>().Single().GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && number.IsMatch(t.Text ?? "")).ToList();
        Assert.Contains(numbers, t => t.Text!.EndsWith('%'));
        Assert.Contains(numbers, t => t.Text!.Contains(':'));
        Assert.Empty(numbers.Where(t => t.FontFeatures?.Any(f => f.Tag == "tnum" && f.Value == 1) != true)
            .Select(t => $"{string.Join('.', t.Classes)} \"{t.Text}\""));
    }
}

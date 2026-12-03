using System.Text.RegularExpressions;

namespace SqlScriptRunner.App.Tests;

/// <summary>Colours come from the tokens in App.axaml, and the shared styles are in Styles.axaml.</summary>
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
}

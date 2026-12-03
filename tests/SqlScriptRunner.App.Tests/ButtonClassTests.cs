using System.Text.RegularExpressions;

namespace SqlScriptRunner.App.Tests;

/// <summary>A destructive button looks the same everywhere, and each screen has at most one primary button.</summary>
public sealed class ButtonClassTests
{
    private static readonly string AppFolder = Path.Combine(Screens.RepositoryRoot(), "src", "SqlScriptRunner.App");

    private static IEnumerable<(string File, string Tag)> Buttons() =>
        Directory.EnumerateFiles(AppFolder, "*.axaml").SelectMany(f =>
            Regex.Matches(File.ReadAllText(f), "<Button\\b[^>]*>").Select(m => (Path.GetFileName(f), m.Value)));

    private static bool IsDanger(string tag) => Regex.IsMatch(tag, "Classes=\"[^\"]*\\bdanger\\b");

    private static bool IsPrimary(string tag) => Regex.IsMatch(tag, "Classes=\"[^\"]*\\bprimary\\b");

    private static bool IsDestructive(string tag) =>
        Regex.IsMatch(tag, "Content=\"(Delete|Force stop)")
        // The confirm dialog's act button gets its label in code; it confirms a delete or a Force stop.
        || tag.Contains("x:Name=\"ActButton\"");

    [Fact]
    public void Each_delete_and_force_stop_button_has_the_danger_class()
    {
        var destructive = Buttons().Where(b => IsDestructive(b.Tag)).ToList();
        Assert.Contains(destructive, b => b.Tag.Contains("Content=\"Delete Job…\""));
        Assert.Empty(destructive.Where(b => !IsDanger(b.Tag)).Select(b => $"{b.File}: {b.Tag}"));
    }

    [Fact]
    public void No_other_button_has_the_danger_class()
    {
        Assert.Empty(Buttons().Where(b => IsDanger(b.Tag) && !IsDestructive(b.Tag)).Select(b => $"{b.File}: {b.Tag}"));
    }

    [Fact]
    public void Each_screen_has_at_most_one_primary_button()
    {
        // One axaml file is one screen or dialog. The job list shows beside every Job tab, so it has none.
        var primaries = Buttons().Where(b => IsPrimary(b.Tag)).GroupBy(b => b.File).ToDictionary(g => g.Key, g => g.Count());
        Assert.Empty(primaries.Where(p => p.Value > 1).Select(p => $"{p.Key}: {p.Value}"));
        Assert.False(primaries.ContainsKey("JobList.axaml"));
    }

    [Fact]
    public void Delete_all_in_History_names_Executions()
    {
        Assert.Contains(Buttons(), b => b.File == "HistoryView.axaml" && b.Tag.Contains("Content=\"Delete all Executions…\""));
    }
}

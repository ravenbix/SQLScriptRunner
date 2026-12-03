using SqlScriptRunner.Core;
using SqlScriptRunner.Tests;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.App.Tests;

/// <summary>US-2 on the Setup tab: the right pane lists the Scripts in run order from the edits, before Save. Plain C#, without Avalonia.</summary>
public sealed class SetupScriptListTests : IDisposable
{
    private static readonly char S = Path.DirectorySeparatorChar;
    private readonly TempWorkspace workspace = new();
    private readonly ScriptRunner runner;

    public SetupScriptListTests()
    {
        runner = workspace.Runner(new FakeTargetDatabase());
        var dev = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        runner.AddJob("Release 44", dev.Id, "AppDb", workspace.ScriptFolder);
        workspace.Script("2_views/v.sql", "");
        workspace.Script("10_tables/t.sql", "");
        workspace.Script("10_tables/old/t.sql", "");
        workspace.Script("readme.txt", "");
    }

    public void Dispose() => workspace.Dispose();

    private JobItem Job() => new MainViewModel(runner).SelectedJob!;

    private static string[] Paths(IEnumerable<SetupFileItem> files) => files.Select(f => f.Path).ToArray();

    [Fact]
    public void The_right_pane_lists_the_matching_scripts_in_run_order_with_the_platform_separator()
    {
        var job = Job();

        Assert.Equal([$"10_tables{S}old{S}t.sql", $"10_tables{S}t.sql", $"2_views{S}v.sql"], Paths(job.SetupBar.Visible));
        Assert.All(job.SetupFiles, f => Assert.True(f.IsIncluded));
        Assert.Equal(("3 Scripts in run order", "All 3", "Excluded 0"), (job.SetupCountText, job.SetupBar.Chips[0].Text, job.SetupBar.Chips[2].Text));
        Assert.Null(job.SetupMessage);
        Assert.True(job.StartCommand.CanExecute(null));
    }

    [Fact]
    public void A_pattern_or_subfolder_change_updates_the_list_at_once_before_save()
    {
        var job = Job();

        job.SetupPattern = "10_TABLES/*.sql";
        Assert.Equal([$"10_tables{S}t.sql"], Paths(job.SetupFiles));

        job.SetupPattern = "*.sql";
        job.SetupIncludeSubfolders = false;
        Assert.Empty(job.SetupFiles);
        Assert.Equal(("*.sql", true), (runner.Jobs().Single().FilePattern, runner.Jobs().Single().IncludeSubfolders)); // not saved
    }

    [Fact]
    public void Clearing_the_checkbox_excludes_the_file_without_deleting_it_and_save_stores_it_with_slashes()
    {
        var job = Job();

        job.SetupFiles.Single(f => f.Path == $"10_tables{S}old{S}t.sql").IsIncluded = false;

        Assert.True(job.IsDirty);
        Assert.Equal(("2 Scripts in run order", "All 3", "Excluded 1"), (job.SetupCountText, job.SetupBar.Chips[0].Text, job.SetupBar.Chips[2].Text));
        Assert.True(File.Exists(Path.Combine(workspace.ScriptFolder, "10_tables", "old", "t.sql")));
        job.SaveCommand.Execute(null);
        Assert.Equal(["10_tables/old/t.sql"], runner.Jobs().Single().Exclusions);
        Assert.False(job.IsDirty);
    }

    [Fact]
    public void The_excluded_filter_shows_only_the_excluded_files()
    {
        var job = Job();
        job.SetupFiles[0].IsIncluded = false;

        job.SetupBar.Value = SetupFilter.Excluded;

        Assert.Equal([$"10_tables{S}old{S}t.sql"], Paths(job.SetupBar.Visible));
        Assert.True(job.SetupBar.Visible[0].IsExcluded);
        job.SetupBar.Value = SetupFilter.All;
        Assert.Equal(3, job.SetupBar.Visible.Count);
    }

    [Fact]
    public void An_exclusion_stays_when_the_pattern_changes()
    {
        var job = Job();
        job.SetupFiles.Single(f => f.Path == $"2_views{S}v.sql").IsIncluded = false;

        job.SetupPattern = "10_tables/*.sql";
        job.SetupPattern = "*.sql";

        Assert.False(job.SetupFiles.Single(f => f.Path == $"2_views{S}v.sql").IsIncluded);
    }

    [Fact]
    public void Discard_brings_back_the_saved_exclusions()
    {
        var job = Job();
        job.SetupFiles[0].IsIncluded = false;

        job.DiscardCommand.Execute(null);

        Assert.All(job.SetupFiles, f => Assert.True(f.IsIncluded));
        Assert.False(job.IsDirty);
    }

    [Fact]
    public void A_pattern_that_names_a_folder_with_subfolders_off_shows_a_notice_and_matches_nothing()
    {
        var job = Job();
        Assert.False(job.PatternNamesFolder);

        (job.SetupPattern, job.SetupIncludeSubfolders) = (@"10_tables\*.sql", false);

        Assert.True(job.PatternNamesFolder);
        Assert.Empty(job.SetupFiles);
    }

    [Fact]
    public async Task A_file_not_in_the_most_recent_execution_is_marked_new_with_a_filter_and_a_pattern_change_is_pointed_out()
    {
        workspace.Script("3_procs/p.sql", "");
        var before = Job();
        Assert.DoesNotContain(before.SetupFiles, f => f.IsNew);
        Assert.Equal(("New 0", 0), (before.SetupBar.Chips[1].Text, before.SetupPatternNotices.Count));
        await runner.Start(runner.Jobs().Single().Id, new FakePassPrompts()).Completion;
        workspace.Script("4_more/m.sql", "");

        var job = Job();
        job.SetupBar.Value = SetupFilter.New;

        Assert.Equal([$"4_more{S}m.sql"], Paths(job.SetupBar.Visible));
        Assert.Equal("New 1", job.SetupBar.Chips[1].Text);
        Assert.Empty(job.SetupPatternNotices);
        job.SetupFiles.Single(f => f.IsNew).IsIncluded = false; // an excluded file is not in the script list, so it is not New
        Assert.Equal("New 0", job.SetupBar.Chips[1].Text);
        Assert.Empty(job.SetupBar.Visible);
        job.SetupIncludeSubfolders = false;
        Assert.Equal(["Include subfolders changed since the last Execution (it was on)."], job.SetupPatternNotices);
    }

    [Fact]
    public void When_nothing_matches_a_message_shows_and_start_is_unavailable()
    {
        var job = Job();

        job.SetupPattern = "*.prc";

        Assert.Equal("No files match the pattern", job.SetupCountText);
        Assert.Equal("No file matches the file pattern *.prc. Start is unavailable.", job.SetupMessage);
        Assert.False(job.StartCommand.CanExecute(null));
        Assert.Equal("Unavailable: no Script matches the file pattern. Change the pattern or the Exclusions on Setup.", job.StartTip);
    }

    [Fact]
    public void When_every_matching_file_is_excluded_a_message_shows_and_start_is_unavailable()
    {
        var job = Job();

        job.SetupPattern = "v.sql";
        job.SetupFiles.Single().IsIncluded = false;

        Assert.Equal("0 Scripts in run order", job.SetupCountText);
        Assert.Equal("Every matching file is excluded. Start is unavailable.", job.SetupMessage);
        Assert.False(job.StartCommand.CanExecute(null));
    }
}

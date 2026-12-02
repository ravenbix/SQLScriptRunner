using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests;

/// <summary>US-2: the file pattern, subfolders, Exclusions and run order.</summary>
public sealed class ScriptListTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public void A_new_job_matches_sql_files_includes_subfolders_and_excludes_nothing()
    {
        var job = NewJob();

        Assert.Equal(("*.sql", true), (job.FilePattern, job.IncludeSubfolders));
        Assert.Empty(job.Exclusions);
    }

    [Fact]
    public void The_pattern_and_exclusions_are_saved_with_forward_slashes_and_the_folder_exactly_as_entered()
    {
        var job = NewJob() with { Folder = workspace.ScriptFolder + Path.DirectorySeparatorChar };

        workspace.Runner(target).UpdateJob(job with
        {
            FilePattern = @"04_Procs\*.sql;*.SQL",
            IncludeSubfolders = false,
            Exclusions = [@"01_Tables\old.sql"],
        });

        var saved = workspace.Runner(target).Jobs().Single();
        Assert.Equal((@"04_Procs/*.sql;*.SQL", false), (saved.FilePattern, saved.IncludeSubfolders));
        Assert.Equal(["01_Tables/old.sql"], saved.Exclusions);
        Assert.Equal(workspace.ScriptFolder + Path.DirectorySeparatorChar, saved.Folder);
    }

    [Fact]
    public void Scripts_in_subfolders_are_listed_relative_to_the_folder_in_run_order_one_folder_level_at_a_time()
    {
        workspace.Script("a-c.sql", "");
        workspace.Script("a/C.sql", "");
        workspace.Script("a/b.sql", "");
        workspace.Script("2_b/x.sql", "");
        workspace.Script("10_a/y.sql", "");
        workspace.Script("a/notes.txt", "");

        Assert.Equal(["10_a/y.sql", "2_b/x.sql", "a/b.sql", "a/C.sql", "a-c.sql"], ScriptRunner.ScriptList(NewJob()));
    }

    [Fact]
    public void Ten_sorts_before_two()
    {
        workspace.Script("2_views.sql", "");
        workspace.Script("10_procs.sql", "");

        Assert.Equal(["10_procs.sql", "2_views.sql"], ScriptRunner.ScriptList(NewJob()));
    }

    [Fact]
    public void With_subfolders_off_only_scripts_directly_in_the_folder_are_listed()
    {
        workspace.Script("a.sql", "");
        workspace.Script("sub/b.sql", "");

        Assert.Equal(["a.sql"], ScriptRunner.ScriptList(NewJob() with { IncludeSubfolders = false }));
    }

    [Fact]
    public void With_subfolders_off_a_pattern_with_a_folder_matches_nothing_and_names_a_folder()
    {
        workspace.Script("sub/b.sql", "");
        var job = NewJob() with { FilePattern = "sub/*.sql", IncludeSubfolders = false };

        Assert.Empty(ScriptRunner.MatchingFiles(job));
        Assert.True(ScriptRunner.PatternNamesFolderWithoutSubfolders(job));
        Assert.True(ScriptRunner.PatternNamesFolderWithoutSubfolders(job with { FilePattern = @"*.sql;sub\*.sql" }));
        Assert.False(ScriptRunner.PatternNamesFolderWithoutSubfolders(job with { IncludeSubfolders = true }));
        Assert.False(ScriptRunner.PatternNamesFolderWithoutSubfolders(job with { FilePattern = "*.sql" }));
    }

    [Fact]
    public void Several_name_patterns_separated_by_semicolons_match_file_names_at_every_depth_ignoring_case()
    {
        workspace.Script("a.sql", "");
        workspace.Script("b.TXT", "");
        workspace.Script("ab.txt", "");
        workspace.Script("sub/deep/cb.txt", "");
        workspace.Script("readme.md", "");

        Assert.Equal(["a.sql", "ab.txt", "sub/deep/cb.txt"], ScriptRunner.ScriptList(NewJob() with { FilePattern = "*.SQL; ?b.txt" }));
    }

    [Fact]
    public void A_pattern_with_a_folder_matches_one_level_inside_that_folder_and_star_does_not_cross_a_slash()
    {
        workspace.Script("04_Procs/a.sql", "");
        workspace.Script("04_Procs/old/a.sql", "");
        workspace.Script("05_Other/a.sql", "");
        workspace.Script("r.sql", "");

        Assert.Equal(["04_Procs/a.sql"], ScriptRunner.ScriptList(NewJob() with { FilePattern = @"04_PROCS\*.sql" }));
        Assert.Equal(["04_Procs/a.sql", "r.sql"], ScriptRunner.ScriptList(NewJob() with { FilePattern = "04_procs/*.sql;r.sql" }));
        // There is no **: it is two stars, each within one level.
        Assert.Equal(["04_Procs/a.sql", "05_Other/a.sql"], ScriptRunner.ScriptList(NewJob() with { FilePattern = "**/a.sql" }));
    }

    [Fact]
    public void An_excluded_script_is_still_a_matching_file_but_is_not_in_the_script_list()
    {
        workspace.Script("a.sql", "");
        workspace.Script("sub/b.sql", "");
        var job = NewJob() with { Exclusions = [@"SUB\B.sql"] };

        Assert.Equal(["a.sql", "sub/b.sql"], ScriptRunner.MatchingFiles(job));
        Assert.Equal(["a.sql"], ScriptRunner.ScriptList(job));
    }

    [Fact]
    public void Exclusions_are_kept_when_the_pattern_changes_so_a_file_that_matches_again_stays_excluded()
    {
        workspace.Script("a.sql", "");
        workspace.Script("b.sql", "");
        var runner = workspace.Runner(target);
        var job = runner.UpdateJob(NewJob() with { Exclusions = ["b.sql"] });

        runner.UpdateJob(job with { FilePattern = "a.sql" });
        runner.UpdateJob(runner.Jobs().Single() with { FilePattern = "*.sql" });

        Assert.Equal(["a.sql"], ScriptRunner.ScriptList(runner.Jobs().Single()));
        Assert.Equal(["a.sql", "b.sql"], Directory.GetFiles(workspace.ScriptFolder).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void Jobs_with_the_same_exclusions_in_another_order_are_equal()
    {
        var job = NewJob();

        Assert.Equal(job with { Exclusions = ["a.sql", "b.sql"] }, job with { Exclusions = ["b.sql", "a.sql"] });
        Assert.NotEqual(job with { Exclusions = ["a.sql"] }, job);
    }

    [Fact]
    public async Task A_script_not_in_the_most_recent_execution_is_new_and_nothing_is_new_before_the_first()
    {
        workspace.Script("a.sql", "select 1");
        var runner = workspace.Runner(target);
        var job = NewJob();
        Assert.Empty(ScriptRunner.NewScripts(["a.sql", "b.sql"], runner.LastExecution(job.Id)));

        await runner.StartAsync(job.Id, TempWorkspace.Password("pw"));
        workspace.Script("b.sql", "select 2");

        Assert.Equal(["b.sql"], ScriptRunner.NewScripts(ScriptRunner.ScriptList(job), runner.LastExecution(job.Id)));
        Assert.Empty(ScriptRunner.NewScripts(["A.SQL"], runner.LastExecution(job.Id)));

        await runner.StartAsync(job.Id, TempWorkspace.Password("pw"));

        Assert.Empty(ScriptRunner.NewScripts(ScriptRunner.ScriptList(job), runner.LastExecution(job.Id)));
    }

    [Fact]
    public async Task A_pattern_or_subfolder_change_since_the_most_recent_execution_is_pointed_out()
    {
        workspace.Script("a.sql", "select 1");
        var runner = workspace.Runner(target);
        var job = NewJob();
        Assert.Empty(ScriptRunner.PatternNotices(job with { FilePattern = "a.sql" }, runner.LastExecution(job.Id)));

        await runner.StartAsync(job.Id, TempWorkspace.Password("pw"));
        var last = runner.LastExecution(job.Id);

        Assert.Empty(ScriptRunner.PatternNotices(job, last));
        Assert.Empty(ScriptRunner.PatternNotices(job with { FilePattern = " *.SQL " }, last));
        Assert.Equal(["Pattern changed since the last Execution (it used *.sql)."],
            ScriptRunner.PatternNotices(job with { FilePattern = "a.sql" }, last));
        Assert.Equal(["Pattern changed since the last Execution (it used *.sql).", "Include subfolders changed since the last Execution (it was on)."],
            ScriptRunner.PatternNotices(job with { FilePattern = @"sub\*.sql", IncludeSubfolders = false }, last));
    }

    private Job NewJob()
    {
        var runner = workspace.Runner(target);
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        return runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder);
    }
}

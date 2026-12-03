using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App.Tests;

/// <summary>The Validate tab and Validate before running (US-10).</summary>
public sealed class ValidateTests : IDisposable
{
    private readonly Screens screens = new();

    public void Dispose() => screens.Dispose();

    private MainViewModel ViewModel()
    {
        var folder = screens.Folder("release", ("1.sql", "select 1"), ("2.sql", "selec 2"), ("3.sql", "select 3"));
        screens.Target.ParseError = sql => sql.Contains("selec ") ? "Incorrect syntax near '2'." : null;
        var connection = screens.Runner.AddConnection("SQL01 test", "sql01", "deploy_svc", "Sales");
        screens.Runner.AddJob("Release 44", connection.Id, "Sales", folder);
        return new MainViewModel(screens.Runner) { AskPassword = _ => Task.FromResult<string?>("pw") };
    }

    [AvaloniaFact]
    public async Task The_validate_button_and_its_tooltip_follow_the_validation()
    {
        var viewModel = ViewModel();
        viewModel.JobTab = MainViewModel.ValidateTab;
        var window = screens.MainWindow(viewModel);
        var password = new TaskCompletionSource<string?>();
        viewModel.AskPassword = _ => password.Task; // the window sets the Sign in dialog
        var validate = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Validate");
        (bool, string?) State()
        {
            Dispatcher.UIThread.RunJobs();
            return (validate.IsEffectivelyEnabled, ToolTip.GetTip(validate) as string);
        }
        var tip = "Check the Connection, the files and the syntax of each batch with the saved values. It changes nothing in the database. " + Shortcuts.Text("Ctrl+F5");

        Assert.Equal((true, tip), State());

        var run = viewModel.SelectedJob!.ValidateCommand.ExecuteAsync(null);
        Assert.Equal((false, "Unavailable: a Validation is in progress. " + Shortcuts.Text("Ctrl+F5")), State());

        password.SetResult("pw");
        await run;
        Assert.Equal((true, tip), State());
    }

    [AvaloniaFact]
    public async Task Validate_lists_each_script_in_run_order_with_the_summary_and_the_filters_and_runs_nothing()
    {
        var job = ViewModel().SelectedJob!;
        Assert.False(job.HasValidation);

        await job.ValidateCommand.ExecuteAsync(null);

        Assert.Matches(@"^Validated at \d\d:\d\d:\d\d, with saved values: 2 Valid, 1 Invalid$", job.ValidationSummary);
        Assert.Equal(["All 3", "Valid 2", "Invalid 1"], job.ValidationBar.Chips.Take(3).Select(c => c.Text));
        Assert.Equal([(1, "Valid", null), (2, "Invalid", "Line 1 (batch 1): Incorrect syntax near '2'."), (3, "Valid", null)],
            job.ValidationBar.Visible.Select(s => (s.Number, s.Status, s.Error)));
        job.ValidationBar.Value = ValidationFilter.Invalid;
        Assert.Equal([2], job.ValidationBar.Visible.Select(s => s.Number));
        Assert.Empty(screens.Target.Executed);
        Assert.Null(job.Shown.Execution);
    }

    [AvaloniaFact]
    public async Task Validate_is_available_during_the_jobs_active_pass()
    {
        var viewModel = ViewModel();
        screens.Target.ParseError = _ => null;
        var job = viewModel.SelectedJob!;
        var release = new TaskCompletionSource();
        screens.Target.WhileRunning = _ => release.Task;
        var start = job.StartCommand.ExecuteAsync(null);
        await WaitUntil(() => job.Shown.Running > 0);

        Assert.True(job.ValidateCommand.CanExecute(null));
        await job.ValidateCommand.ExecuteAsync(null);
        release.SetResult();
        await start;

        Assert.Equal((3, 0), (job.Validation!.Valid, job.Validation.Invalid));
    }

    [AvaloniaFact]
    public async Task A_connection_that_fails_shows_why_nothing_was_checked()
    {
        var job = ViewModel().SelectedJob!;
        screens.Target.ConnectError = _ => "Login failed for user 'deploy_svc'.";

        await job.ValidateCommand.ExecuteAsync(null);

        Assert.Equal("Nothing was checked: the connection failed. Login failed for user 'deploy_svc'.", job.ValidationError);
        Assert.False(job.HasValidation);
        Assert.Null(job.LastError);
    }

    [AvaloniaFact]
    public async Task Start_with_an_invalid_script_opens_the_validate_tab_with_the_results_and_records_no_execution()
    {
        var viewModel = ViewModel();
        var job = viewModel.SelectedJob!;

        await job.StartCommand.ExecuteAsync(null);

        Assert.Equal(MainViewModel.ValidateTab, viewModel.JobTab);
        Assert.Equal(1, job.Validation!.Invalid);
        Assert.Equal("Nothing ran. 1 Script is invalid. First: 2.sql", job.LastError);
        Assert.Null(job.Shown.Execution);
        Assert.Empty(screens.Target.Executed);
    }

    [AvaloniaFact]
    public async Task A_script_not_in_the_most_recent_execution_is_new_on_validate_with_the_pattern_notice_until_the_next_execution_starts()
    {
        var job = ViewModel().SelectedJob!;
        screens.Target.ParseError = _ => null;
        await job.ValidateCommand.ExecuteAsync(null);
        Assert.Equal("New 0", job.ValidationBar.Chips[3].Text); // nothing is New before the first Execution
        await job.StartCommand.ExecuteAsync(null);
        File.WriteAllText(Path.Combine(job.Job.Folder, "4.sql"), "select 4");
        job.RefreshFolder();
        (job.SetupIncludeSubfolders, job.SetupPattern) = (false, "*.SQL");
        job.SaveCommand.Execute(null);

        await job.ValidateCommand.ExecuteAsync(null);
        job.ValidationBar.Value = ValidationFilter.New;

        Assert.Equal(("New 1", true), (job.ValidationBar.Chips[3].Text, job.ValidationBar.Chips[3].IsOn));
        Assert.Equal([(4, true)], job.ValidationBar.Visible.Select(s => (s.Number, s.IsNew)));
        Assert.Equal(["Include subfolders changed since the last Execution (it was on)."], job.ValidatePatternNotices);
        Assert.Equal(["4.sql"], job.SetupFiles.Where(f => f.IsNew).Select(f => f.Path));

        await job.StartCommand.ExecuteAsync(null);

        Assert.Equal(2, job.Shown.Execution!.Number);
        Assert.Equal("New 0", job.ValidationBar.Chips[3].Text);
        Assert.Empty(job.ValidationBar.Visible);
        Assert.Empty(job.ValidatePatternNotices);
        Assert.DoesNotContain(job.SetupFiles, f => f.IsNew);
    }

    [AvaloniaFact]
    public async Task A_failed_validation_before_running_keeps_the_new_marks()
    {
        var job = ViewModel().SelectedJob!;
        screens.Target.ParseError = _ => null;
        await job.StartCommand.ExecuteAsync(null);
        File.WriteAllText(Path.Combine(job.Job.Folder, "4.sql"), "selec 4");
        job.RefreshFolder();
        screens.Target.ParseError = sql => sql.Contains("selec ") ? "Incorrect syntax near '4'." : null;

        await job.StartCommand.ExecuteAsync(null);

        Assert.Equal(1, job.Shown.Execution!.Number);
        Assert.Equal("New 1", job.ValidationBar.Chips[3].Text);
        Assert.True(job.ValidationBar.Items.Single(s => s.IsNew) is { Number: 4, Status: ValidationItem.Invalid });
        Assert.Equal("New 1", job.SetupBar.Chips[1].Text);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var timeout = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(timeout.Elapsed < TimeSpan.FromSeconds(10), "The condition did not come true within 10 seconds.");
            await Task.Delay(20);
        }
    }
}

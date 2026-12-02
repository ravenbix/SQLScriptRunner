using System.Diagnostics;
using Avalonia.Headless.XUnit;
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
    public async Task Validate_lists_each_script_in_run_order_with_the_summary_and_the_filters_and_runs_nothing()
    {
        var job = ViewModel().SelectedJob!;
        Assert.False(job.HasValidation);
        Assert.StartsWith("Check the Connection, the files and the syntax", job.ValidateTip);

        await job.ValidateCommand.ExecuteAsync(null);

        Assert.Matches(@"^Validated at \d\d:\d\d:\d\d, with saved values: 2 Valid, 1 Invalid$", job.ValidationSummary);
        Assert.Equal(["All 3", "Valid 2", "Invalid 1"], [job.ValidationAllText, job.ValidText, job.InvalidText]);
        Assert.Equal([(1, "Valid", null), (2, "Invalid", "Line 1 (batch 1): Incorrect syntax near '2'."), (3, "Valid", null)],
            job.VisibleValidationScripts.Select(s => (s.Number, s.Status, s.Error)));
        job.ShowValidationCommand.Execute("Invalid");
        Assert.Equal([2], job.VisibleValidationScripts.Select(s => s.Number));
        Assert.True(job.FilterInvalid);
        Assert.Empty(screens.Target.Executed);
        Assert.Null(job.Execution);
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
        await WaitUntil(() => job.Running > 0);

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
        Assert.Null(job.Execution);
        Assert.Empty(screens.Target.Executed);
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

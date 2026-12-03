using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.App.Tests;

/// <summary>The History tab, a past Execution on the Execution tab, the summary when a Pass ends, and CSV export (US-8, US-9).</summary>
public sealed class HistoryTests : IDisposable
{
    private readonly Screens screens = new();

    public void Dispose() => screens.Dispose();

    private readonly List<string> asked = [];

    /// <summary>A Job with three Scripts, Executed three times: Failed then resumed to Succeeded, Failed, and Succeeded.</summary>
    private async Task<(MainViewModel ViewModel, JobItem Job)> ExecutedThreeTimes()
    {
        var folder = screens.Folder("release", ("01_tables.sql", "select 1"), ("02_views.sql", "select 2"), ("03_procs.sql", "select 3"));
        screens.Runner.SaveGlobalDefaults(screens.Runner.GlobalDefaults() with { Threads = 1 });
        screens.Target.ServerName = _ => "SQL01";
        var connection = screens.Runner.AddConnection("SQL01 test", "sql01.corp.local", "deploy_svc", "Sales");
        screens.Runner.RememberPassword(connection.Id, "pw");
        var job = screens.Runner.AddJob("Release 44", connection.Id, "Sales", folder);
        screens.Target.BatchError = sql => sql == "select 2" ? "Invalid object name 'dbo.missing'." : null;
        var first = await screens.Runner.Start(job.Id, new FakePassPrompts()).Completion;
        screens.Target.BatchError = _ => null;
        await screens.Runner.Resume(first!.Id, new FakePassPrompts()).Completion;
        screens.Target.BatchError = sql => sql == "select 3" ? "Could not find stored procedure 'dbo.p'." : null;
        await screens.Runner.Start(job.Id, new FakePassPrompts()).Completion;
        screens.Target.BatchError = _ => null;
        await screens.Runner.Start(job.Id, new FakePassPrompts()).Completion;
        var viewModel = new MainViewModel(screens.Runner) { AskConfirm = Confirm(true) };
        return (viewModel, viewModel.SelectedJob!);
    }

    private Func<string, Task<bool>> Confirm(bool answer) => question =>
    {
        asked.Add(question);
        return Task.FromResult(answer);
    };

    [AvaloniaFact]
    public async Task History_lists_the_executions_newest_first_and_the_passes_of_the_selected_one()
    {
        var (_, job) = await ExecutedThreeTimes();

        Assert.Equal("History (3)", job.HistoryHeader);
        Assert.Equal(["Execution 3", "Execution 2", "Execution 1"], job.History.Select(e => e.Title));
        Assert.Equal([("Succeeded", "Succeeded"), ("Failed", "Failed"), ("Succeeded", "Succeeded")], job.History.Select(e => (e.ResultText, e.ResultKey)));
        Assert.All(job.History, e => Assert.Matches(@"^\d{1,2} \w+ \d{4}, \d\d:\d\d, took \d+:\d\d\.\d$", e.WhenText));

        job.SelectedHistory = job.History[2];
        var execution = job.SelectedHistory;
        Assert.Equal("Passes of Execution 1", execution.PassesTitle);
        Assert.Matches(@"^Target SQL01, Sales\. Started \d{1,2} \w+ \d{4}, \d\d:\d\d:\d\d\. 2 Passes, 3 Scripts\.$", execution.SummaryText);
        Assert.Equal([("Succeeded 3", "Succeeded")], execution.Counts.Select(c => (c.Text, c.Key)));
        Assert.Equal([("Pass 1: Start", "Failed"), ("Pass 2: Resume", "Succeeded")], execution.Passes.Select(p => (p.Title, p.OutcomeKey)));
        Assert.Matches(@"^Started \d\d:\d\d:\d\d by .+ as deploy_svc, 3 Scripts$", execution.Passes[0].Detail);
        Assert.Matches(@"^Started \d\d:\d\d:\d\d by .+ as deploy_svc, 2 Scripts$", execution.Passes[1].Detail);
        Assert.Matches(@"^\d+:\d\d\.\d$", execution.Passes[1].DurationText);
        Assert.Equal([("Succeeded 2", "Succeeded"), ("Failed 1", "Failed")], job.History[1].Counts.Select(c => (c.Text, c.Key)));
    }

    [AvaloniaFact]
    public async Task Show_scripts_opens_a_past_execution_where_only_start_is_available_and_the_bar_goes_back_to_the_most_recent()
    {
        var (viewModel, job) = await ExecutedThreeTimes();
        viewModel.JobTab = 3;
        job.SelectedHistory = job.History[1];

        job.OpenExecutionCommand.Execute(null);

        Assert.Equal(MainViewModel.ExecutionTab, viewModel.JobTab);
        Assert.True(job.IsPast);
        Assert.Equal((2, "Failed"), (job.Execution!.Number, job.ResultText));
        Assert.Equal(["Succeeded", "Succeeded", "Failed"], job.Scripts.Select(s => s.StatusLabel));
        Assert.Equal("You are looking at Execution 2, a past Execution. Only the most recent Execution can be resumed or rerun.", job.PastText);
        Assert.Equal("Show Execution 3", job.ShowLatestText);
        Assert.False(job.ResumeCommand.CanExecute(null) || job.RerunSelectedCommand.CanExecute(null) || job.CancelCommand.CanExecute(null)
            || job.ForceStopCommand.CanExecute(null));
        Assert.True(job.StartCommand.CanExecute(null));
        Assert.Equal(("Succeeded", "Succeeded"), (job.ListStatus, job.ListKey)); // the job list still shows the most recent

        job.ShowLatestCommand.Execute(null);

        Assert.False(job.IsPast);
        Assert.Equal(3, job.Execution!.Number);
    }

    [AvaloniaFact]
    public async Task A_past_execution_shows_every_attempt_and_the_messages_of_each_script()
    {
        var (_, job) = await ExecutedThreeTimes();
        job.SelectedHistory = job.History[2];

        job.OpenHistory(job.History[2]);

        var views = job.Scripts[1]; // 02_views.sql
        Assert.Equal(["Pass 1: Failed", "Pass 2: Succeeded"], views.Attempts.Select(a => a.Text));
        Assert.Equal("Succeeded", views.StatusLabel);
    }

    [AvaloniaFact]
    public async Task Deleting_an_execution_asks_first_and_deleting_the_most_recent_shows_the_one_before()
    {
        var (viewModel, job) = await ExecutedThreeTimes();
        viewModel.AskConfirm = Confirm(false);
        job.SelectedHistory = job.History[0];

        await job.DeleteExecutionCommand.ExecuteAsync(null);
        Assert.Equal("Delete the history of Execution 3 of Release 44? This cannot be undone.", asked.Single());
        Assert.Equal(3, job.History.Count);

        viewModel.AskConfirm = Confirm(true);
        await job.DeleteExecutionCommand.ExecuteAsync(null);

        Assert.Equal(["Execution 2", "Execution 1"], job.History.Select(e => e.Title));
        Assert.Equal("History (2)", job.HistoryHeader);
        Assert.Same(job.History[0], job.SelectedHistory);
        Assert.Equal((2, "Failed"), (job.Execution!.Number, job.ListStatus));
        Assert.False(job.IsPast);
        Assert.True(job.ResumeCommand.CanExecute(null)); // Execution 2 is the most recent now
    }

    [AvaloniaFact]
    public async Task Deleting_the_past_execution_on_show_goes_back_to_the_most_recent_and_delete_all_empties_the_history()
    {
        var (_, job) = await ExecutedThreeTimes();
        job.OpenHistory(job.History[2]);
        job.SelectedHistory = job.History[2];

        await job.DeleteExecutionCommand.ExecuteAsync(null);
        Assert.False(job.IsPast);
        Assert.Equal(3, job.Execution!.Number);

        await job.DeleteAllExecutionsCommand.ExecuteAsync(null);

        Assert.Equal("Delete the history of all 2 Executions of Release 44? This cannot be undone.", asked[^1]);
        Assert.Empty(job.History);
        Assert.Null(job.SelectedHistory);
        Assert.Equal("History (0)", job.HistoryHeader);
        Assert.False(job.HasExecution);
        Assert.Equal("Not executed yet", job.ListStatus);
        Assert.False(job.DeleteAllExecutionsCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task While_a_pass_runs_its_execution_cannot_be_deleted_delete_all_is_unavailable_and_past_executions_do_not_open()
    {
        var (_, job) = await ExecutedThreeTimes();
        var release = new TaskCompletionSource();
        screens.Target.WhileRunning = _ => release.Task;
        var start = job.StartCommand.ExecuteAsync(null);
        await WaitUntil(() => job.History.Count == 4 && job.Running == 1);

        Assert.Equal(("Execution 4", "In progress", "Running"), (job.History[0].Title, job.History[0].ResultText, job.History[0].ResultKey));
        job.SelectedHistory = job.History[0];
        Assert.False(job.DeleteExecutionCommand.CanExecute(null));
        Assert.False(job.DeleteAllExecutionsCommand.CanExecute(null));
        job.SelectedHistory = job.History[1];
        Assert.False(job.OpenExecutionCommand.CanExecute(null));

        release.SetResult();
        await start;

        Assert.Equal(("Succeeded", "Succeeded"), (job.History[0].ResultText, job.History[0].ResultKey));
        Assert.True(job.DeleteAllExecutionsCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task When_a_pass_ends_a_summary_shows_the_result_the_counts_and_the_total_duration()
    {
        var (_, job) = await ExecutedThreeTimes();
        screens.Target.BatchError = sql => sql == "select 1" ? "Invalid object name 'dbo.missing'." : null;

        await job.StartCommand.ExecuteAsync(null);

        Assert.Matches(@"^Execution 4 Failed: 0 Succeeded, 1 Failed, 2 Cancelled\. Total duration \d+:\d\d\.\d\.$", job.SummaryText);
        Assert.Equal("Failed", job.ResultKey);
    }

    [AvaloniaFact]
    public async Task Export_csv_writes_the_selected_execution_to_the_chosen_file()
    {
        var (viewModel, job) = await ExecutedThreeTimes();
        var file = Path.Combine(screens.Folder("exports"), "out.csv");
        string? suggested = null;
        viewModel.AskSaveCsv = name =>
        {
            suggested = name;
            return Task.FromResult<string?>(file);
        };
        job.SelectedHistory = job.History[2];

        await job.ExportCsvCommand.ExecuteAsync(null);

        Assert.Equal("Release 44 - Execution 1.csv", suggested);
        var lines = File.ReadAllLines(file);
        Assert.Equal(1 + 5, lines.Length); // three Scripts, two of them in two Passes
        Assert.StartsWith("Job,Server,", lines[0]);
        Assert.Equal(screens.Runner.ExportCsv(job.History[2].Execution.Id), File.ReadAllText(file));
    }

    [AvaloniaFact]
    public async Task The_export_csv_button_and_its_tooltip_follow_the_selected_execution()
    {
        var (viewModel, job) = await ExecutedThreeTimes();
        viewModel.JobTab = 3;
        var window = screens.MainWindow(viewModel);
        var export = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Export CSV…");
        (bool, string?) State()
        {
            Dispatcher.UIThread.RunJobs();
            return (export.IsEffectivelyEnabled, ToolTip.GetTip(export) as string);
        }

        job.SelectedHistory = null;
        Assert.Equal((false, "Unavailable: select an Execution."), State());

        job.SelectedHistory = job.History[2];
        Assert.Equal((true, "Export every Pass and Attempt of this Execution to a CSV file, to share it."), State());
    }

    [AvaloniaFact]
    public async Task Screens_history_tab_and_past_execution()
    {
        var (viewModel, job) = await ExecutedThreeTimes();
        viewModel.JobTab = 3;
        var window = screens.MainWindow(viewModel);
        job.SelectedHistory = job.History[2];
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("History (3)", window.GetLogicalDescendants().OfType<TabItem>().Last().Header);
        Assert.True(File.Exists(Screens.Png(window, "history")));

        job.OpenExecutionCommand.Execute(null);
        Assert.True(File.Exists(Screens.Png(window, "execution-past")));

        job.ShowLatestCommand.Execute(null);
        Assert.True(File.Exists(Screens.Png(window, "execution-summary")));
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

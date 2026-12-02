using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.App.Tests;

/// <summary>Resume and Rerun selected on the Execution tab (US-7).</summary>
public sealed class ResumeTests : IDisposable
{
    private readonly Screens screens = new();

    public void Dispose() => screens.Dispose();

    private int passwordsAsked;

    private MainViewModel ViewModel(int scripts, int threads = 1, bool stopOnFailure = true)
    {
        var folder = screens.Folder("release", Enumerable.Range(1, scripts).Select(i => ($"{i:000}.sql", $"select {i}")).ToArray());
        screens.Runner.SaveGlobalDefaults(screens.Runner.GlobalDefaults() with { Threads = threads, StopOnFailure = stopOnFailure });
        var connection = screens.Runner.AddConnection("SQL01 test", "sql01", "deploy_svc", "Sales");
        screens.Runner.AddJob("Release 44", connection.Id, "Sales", folder);
        return new MainViewModel(screens.Runner) { AskPassword = AskPassword };
    }

    private Task<string?> AskPassword(Connection _)
    {
        passwordsAsked++;
        return Task.FromResult<string?>("pw");
    }

    [AvaloniaFact]
    public async Task Resume_is_available_only_after_failed_or_cancelled_scripts_and_a_script_that_succeeded_earlier_says_so()
    {
        var viewModel = ViewModel(scripts: 3);
        var job = viewModel.SelectedJob!;
        Assert.False(job.ResumeCommand.CanExecute(null));
        Assert.Equal("Unavailable: the Job has not been executed yet.", job.ResumeTip);
        var broken = true;
        screens.Target.BatchError = sql => broken && sql == "select 2" ? "Deploy check failed" : null;
        await job.StartCommand.ExecuteAsync(null);
        Assert.Equal(["Succeeded", "Failed", "Cancelled"], job.Scripts.Select(s => s.StatusLabel));
        Assert.True(job.ResumeCommand.CanExecute(null));
        Assert.StartsWith("Run the Failed and Cancelled Scripts again", job.ResumeTip);

        broken = false;
        var release = new TaskCompletionSource();
        screens.Target.WhileRunning = _ => release.Task;
        var resume = job.ResumeCommand.ExecuteAsync(null);
        await WaitUntil(() => job.Running == 1);

        Assert.False(job.ResumeCommand.CanExecute(null));
        Assert.Equal("Unavailable while a Pass is in progress.", job.ResumeTip);
        Assert.Equal("Unavailable while a Pass is in progress.", job.RerunSelectedTip);
        Assert.Equal(["Succeeded earlier", "Running", "Queued"], job.Scripts.Select(s => s.StatusLabel));
        Assert.Equal(["Earlier", "Running", "Queued"], job.Scripts.Select(s => s.StatusKey));
        Assert.Equal(["1", "2", "1"], job.Scripts.Select(s => s.AttemptsText));
        Assert.Matches(@"^Pass 2: Resume, started \d\d:\d\d:\d\d by .+ as deploy_svc$", job.PassText);
        Assert.Equal((1, 1, 1), (job.Succeeded, job.Running, job.Queued));
        release.SetResult();
        await resume;

        Assert.Equal(["Succeeded earlier", "Succeeded", "Succeeded"], job.Scripts.Select(s => s.StatusLabel));
        Assert.Equal(("Succeeded", 1), (job.ResultText, job.Execution!.Number));
        Assert.Equal(2, passwordsAsked); // no password is remembered, so each Pass asks
        Assert.False(job.ResumeCommand.CanExecute(null));
        Assert.Equal("Unavailable: no Script of the most recent Execution failed or was cancelled.", job.ResumeTip);
    }

    [AvaloniaFact]
    public async Task Rerun_selected_runs_only_the_chosen_failed_or_cancelled_scripts()
    {
        var viewModel = ViewModel(scripts: 3, stopOnFailure: false);
        screens.Target.BatchError = _ => "Deploy check failed";
        var job = viewModel.SelectedJob!;
        await job.StartCommand.ExecuteAsync(null);
        Assert.False(job.RerunSelectedCommand.CanExecute(null));
        Assert.Equal("Unavailable: select one or more Failed or Cancelled Scripts. Use Ctrl or Shift to select more than one.", job.RerunSelectedTip);
        screens.Target.BatchError = _ => null;
        screens.Target.Executed.Clear();

        job.SelectedScripts = [job.Scripts[0], job.Scripts[2]];
        Assert.True(job.RerunSelectedCommand.CanExecute(null));
        Assert.StartsWith("Run the 2 selected Failed or Cancelled Scripts again", job.RerunSelectedTip);
        await job.RerunSelectedCommand.ExecuteAsync(null);

        Assert.Equal(["select 1", "select 3"], screens.Target.Executed.Select(e => e.Sql));
        Assert.Equal(["Succeeded", "Failed", "Succeeded"], job.Scripts.Select(s => s.StatusLabel));
        Assert.Matches("^Pass 2: Rerun selected,", job.PassText);
        Assert.Equal("Failed", job.ResultText);
    }

    [AvaloniaFact]
    public async Task Resume_and_rerun_selected_ask_about_unsaved_changes_first_and_cancel_runs_nothing()
    {
        var viewModel = ViewModel(scripts: 2, stopOnFailure: false);
        screens.Target.BatchError = _ => "Deploy check failed";
        var job = viewModel.SelectedJob!;
        await job.StartCommand.ExecuteAsync(null);
        screens.Target.Executed.Clear();
        var asked = 0;
        viewModel.AskUnsaved = () =>
        {
            asked++;
            return Task.FromResult(UnsavedChoice.Cancel);
        };
        job.SetupName = "Release 45";
        job.SelectedScripts = [job.Scripts[0]];

        await job.ResumeCommand.ExecuteAsync(null);
        await job.RerunSelectedCommand.ExecuteAsync(null);

        Assert.Equal(2, asked);
        Assert.Empty(screens.Target.Executed);
        Assert.Single(job.Execution!.Passes);
        Assert.True(job.IsDirty);
    }

    [AvaloniaFact]
    public async Task The_selected_script_shows_each_attempt_as_a_pill_with_its_start_time_and_error_in_the_tooltip()
    {
        var viewModel = ViewModel(scripts: 1);
        screens.Target.BatchError = _ => "Deploy check failed";
        var job = viewModel.SelectedJob!;
        await job.StartCommand.ExecuteAsync(null);
        screens.Target.BatchError = _ => null;
        await job.ResumeCommand.ExecuteAsync(null);

        job.SelectedScript = job.Scripts[0];

        var attempts = job.SelectedScript.Attempts;
        Assert.Equal([("Pass 1: Failed", "Failed"), ("Pass 2: Succeeded", "Succeeded")], attempts.Select(a => (a.Text, a.Key)));
        Assert.Matches(@"^Started \d\d:\d\d:\d\d\nTook 0:\d\d\.\d\nLine 1 \(batch 1\): Deploy check failed$", attempts[0].Tip);
        Assert.DoesNotContain("Deploy", attempts[1].Tip);
    }

    [AvaloniaFact]
    public async Task After_a_restart_the_most_recent_execution_loads_and_can_be_resumed()
    {
        var viewModel = ViewModel(scripts: 2);
        screens.Target.BatchError = sql => sql == "select 1" ? "Deploy check failed" : null;
        await viewModel.SelectedJob!.StartCommand.ExecuteAsync(null);
        screens.Target.BatchError = _ => null;

        var restarted = new MainViewModel(screens.Runner) { AskPassword = AskPassword };
        var job = restarted.SelectedJob!;
        Assert.Equal(["Failed", "Cancelled"], job.Scripts.Select(s => s.StatusLabel));
        Assert.True(job.ResumeCommand.CanExecute(null));
        await job.ResumeCommand.ExecuteAsync(null);

        Assert.Equal(["Succeeded", "Succeeded"], job.Scripts.Select(s => s.StatusLabel));
        Assert.Equal((1, 2), (job.Execution!.Number, job.Execution.Passes.Count));
    }

    [AvaloniaFact]
    public async Task The_scripts_list_selects_more_than_one_script_with_ctrl_and_shift()
    {
        var viewModel = ViewModel(scripts: 5, stopOnFailure: false);
        screens.Target.BatchError = _ => "Deploy check failed";
        var window = screens.MainWindow(viewModel);
        viewModel.AskPassword = AskPassword; // The window set the Sign in dialog.
        var job = viewModel.SelectedJob!;
        await job.StartCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ScriptsList");

        void Click(int script, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            var row = list.ContainerFromItem(job.Scripts[script])!;
            var point = row.TranslatePoint(new Point(10, row.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left, modifiers);
            window.MouseUp(point, MouseButton.Left, modifiers);
            Dispatcher.UIThread.RunJobs();
        }
        Click(0);
        Click(2, RawInputModifiers.Shift);
        Click(4, RawInputModifiers.Control);

        Assert.Equal(["001.sql", "002.sql", "003.sql", "005.sql"], job.SelectedScripts.Select(s => s.Path).Order());
        Assert.Same(job.Scripts[4], job.SelectedScript);
        Assert.StartsWith("Run the 4 selected", job.RerunSelectedTip);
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

using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;

namespace SqlScriptRunner.App.Tests;

/// <summary>#54: keyboard shortcuts for the frequent actions, pressed on the headless window.</summary>
public sealed class ShortcutTests : IDisposable
{
    private readonly Screens screens = new();

    public void Dispose() => screens.Dispose();

    /// <summary>Cmd on macOS, Ctrl on Windows and Linux, as the platform's hotkey configuration says.</summary>
    private static RawInputModifiers Command => (RawInputModifiers)Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers;

    private MainWindow Window()
    {
        var folder = screens.Folder("release-44", ("01_tables.sql", "create table t (x int)"));
        var connection = screens.Runner.AddConnection("SQL01 test", "sql01", "deploy_svc", "Sales");
        screens.Runner.AddJob("Release 44", connection.Id, "Sales", folder);
        var window = screens.MainWindow(new MainViewModel(screens.Runner));
        ViewModel(window).AskPassword = _ => Task.FromResult<string?>("pw"); // the window sets the Sign in dialog
        return window;
    }

    private static MainViewModel ViewModel(MainWindow window) => (MainViewModel)window.DataContext!;

    private static void Press(MainWindow window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Command_S_saves_the_job()
    {
        var window = Window();
        var job = ViewModel(window).SelectedJob!;
        job.SetupName = "Release 45";

        Press(window, PhysicalKey.S, Command);

        Assert.False(job.IsDirty);
        Assert.Equal("Release 45", screens.Runner.Jobs().Single().Name);
    }

    [AvaloniaFact]
    public void Command_S_saves_the_connection_and_the_global_defaults_from_their_sections()
    {
        var window = Window();
        var viewModel = ViewModel(window);
        viewModel.GoCommand.Execute(Section.Connections);
        viewModel.SelectedConnection!.EditName = "SQL01 live";
        Press(window, PhysicalKey.S, Command);
        viewModel.GoCommand.Execute(Section.Settings);
        viewModel.SettingsTab.EditThreads = 2;
        Press(window, PhysicalKey.S, Command);

        Assert.Equal(("SQL01 live", 2), (screens.Runner.Connections().Single().Name, screens.Runner.GlobalDefaults().Threads));
        Assert.False(viewModel.HasUnsavedChanges);
    }

    [AvaloniaFact]
    public void Command_S_does_nothing_when_nothing_is_unsaved()
    {
        var window = Window();
        var viewModel = ViewModel(window);
        screens.Runner.AddJob("Hotfix", viewModel.Connections[0].Id, "Sales", screens.Folder("hotfix"));
        // A Save puts its Job first in the list, so a Save of the selected Release 44 would move it before Hotfix.
        Assert.Equal(["Hotfix", "Release 44"], screens.Runner.Jobs().Select(j => j.Name));

        Press(window, PhysicalKey.S, Command);

        Assert.Equal(["Hotfix", "Release 44"], screens.Runner.Jobs().Select(j => j.Name));
    }

    [AvaloniaFact]
    public async Task F5_starts_the_selected_job()
    {
        var window = Window();
        var job = ViewModel(window).SelectedJob!;

        Press(window, PhysicalKey.F5);
        await WaitUntil(() => job.ListKey == "Succeeded");

        Assert.Equal(MainViewModel.ExecutionTab, ViewModel(window).JobTab);
    }

    [AvaloniaFact]
    public void F5_does_nothing_when_start_is_unavailable()
    {
        var window = Window();
        var job = ViewModel(window).SelectedJob!;
        File.Delete(Path.Combine(job.Job.Folder, "01_tables.sql"));
        job.RefreshFolder();
        Assert.False(job.StartCommand.CanExecute(null));

        Press(window, PhysicalKey.F5);

        Assert.Null(screens.Runner.LastExecution(job.Job.Id));
        Assert.Equal(MainViewModel.SetupTab, ViewModel(window).JobTab);
    }

    [AvaloniaFact]
    public async Task Command_F5_validates_the_selected_job()
    {
        var window = Window();
        var job = ViewModel(window).SelectedJob!;

        Press(window, PhysicalKey.F5, Command);
        await WaitUntil(() => job.HasValidation && !job.ValidateCommand.IsRunning);

        Assert.Null(screens.Runner.LastExecution(job.Job.Id));
    }

    [AvaloniaFact]
    public void Command_N_adds_a_job_on_jobs_and_a_connection_on_connections()
    {
        var window = Window();
        var viewModel = ViewModel(window);
        var asked = new List<string>();
        viewModel.AskAddJob = () =>
        {
            asked.Add("job");
            return Task.FromResult<Core.Job?>(null);
        };
        viewModel.AskNewConnection = () =>
        {
            asked.Add("connection");
            return Task.FromResult<Core.Connection?>(null);
        };

        Press(window, PhysicalKey.N, Command);
        viewModel.GoCommand.Execute(Section.Connections);
        Press(window, PhysicalKey.N, Command);

        Assert.Equal(["job", "connection"], asked);
    }

    [AvaloniaFact]
    public void Command_F_moves_the_focus_to_the_job_search_box()
    {
        var window = Window();

        Press(window, PhysicalKey.F, Command);

        var focused = Assert.IsType<Avalonia.Controls.TextBox>(window.FocusManager!.GetFocusedElement());
        Assert.Equal("Search Jobs", Avalonia.Automation.AutomationProperties.GetName(focused));
    }

    [AvaloniaFact]
    public void Command_1_to_4_open_setup_validate_execution_and_history()
    {
        var window = Window();
        var tabs = new List<int>();

        foreach (var key in new[] { PhysicalKey.Digit3, PhysicalKey.Digit2, PhysicalKey.Digit4, PhysicalKey.Digit1 })
        {
            Press(window, key, Command);
            tabs.Add(ViewModel(window).JobTab);
        }

        Assert.Equal([2, 1, 3, 0], tabs);
    }

    [AvaloniaFact]
    public async Task A_shortcut_does_nothing_while_a_dialog_is_open()
    {
        var window = Window();
        var viewModel = ViewModel(window);
        var job = viewModel.SelectedJob!;
        var delete = job.DeleteCommand.ExecuteAsync(null); // the window shows the Delete confirmation
        Dispatcher.UIThread.RunJobs();
        Assert.Single(window.OwnedWindows);
        job.SetupName = "Release 45";

        Press(window, PhysicalKey.S, Command);
        Press(window, PhysicalKey.Digit3, Command);
        Press(window, PhysicalKey.F5);

        Assert.Equal(("Release 44", MainViewModel.SetupTab), (screens.Runner.Jobs().Single().Name, viewModel.JobTab));
        Assert.Null(screens.Runner.LastExecution(job.Job.Id));
        window.OwnedWindows[0].Close();
        await delete;
    }

    [AvaloniaFact]
    public void The_tooltip_of_each_action_with_a_shortcut_ends_with_the_shortcut()
    {
        var window = Window();
        var viewModel = ViewModel(window);
        var mod = Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta ? "Cmd" : "Ctrl";
        string Tip(Func<Avalonia.Controls.Control, bool> match)
        {
            Dispatcher.UIThread.RunJobs();
            var controls = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<Avalonia.Controls.Control>();
            return Assert.IsType<string>(Avalonia.Controls.ToolTip.GetTip(controls.First(c => c.IsEffectivelyVisible && match(c))));
        }
        static Func<Avalonia.Controls.Control, bool> Named(string content) =>
            c => c is Avalonia.Controls.ContentControl { Content: string s } && s == content;
        var tips = new List<string>();
        foreach (var header in new[] { "Setup", "Validate", "Execution" })
            tips.Add(Tip(c => c is Avalonia.Controls.TabItem { Header: string h } && h == header));
        tips.Add(Tip(c => c is Avalonia.Controls.TabItem { Header: string h } && h.StartsWith("History", StringComparison.Ordinal)));
        tips.Add(Tip(Named("Save")));
        tips.Add(Tip(Named("Add Job…")));
        tips.Add(Tip(c => c is Avalonia.Controls.TextBox && Avalonia.Automation.AutomationProperties.GetName(c) == "Search Jobs"));
        viewModel.JobTab = MainViewModel.ValidateTab;
        tips.Add(Tip(c => c is Avalonia.Controls.Button { Content: "Validate" }));
        viewModel.JobTab = MainViewModel.ExecutionTab;
        tips.Add(Tip(Named("Start")));
        viewModel.GoCommand.Execute(Section.Connections);
        tips.Add(Tip(Named("Save")));
        tips.Add(Tip(Named("New Connection…")));
        viewModel.GoCommand.Execute(Section.Settings);
        tips.Add(Tip(Named("Save")));

        Assert.Equal([.. new[] { "1", "2", "3", "4", "S", "N", "F" }.Select(k => $"({mod}+{k})"), $"({mod}+F5)", "(F5)", $"({mod}+S)", $"({mod}+N)", $"({mod}+S)"],
            tips.Select(t => t[t.LastIndexOf('(')..]));
        Assert.Equal("Start a new Execution with the saved values. It runs the Scripts in run order as they are on disk now. (F5)", tips[8]);
    }

    /// <summary>The PNG for a person to check: the Start tooltip with its shortcut, open over the Execution tab.</summary>
    [AvaloniaFact]
    public void Screenshot_of_the_start_tooltip_with_its_shortcut()
    {
        var window = Window();
        ViewModel(window).JobTab = MainViewModel.ExecutionTab;
        Dispatcher.UIThread.RunJobs();
        var start = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<Avalonia.Controls.Button>()
            .Single(b => b.Content as string == "Start");
        Avalonia.Controls.ToolTip.SetIsOpen(start, true);

        Assert.True(File.Exists(Screens.Png(window, "shortcut-start-tooltip")));
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(timeout.Elapsed < TimeSpan.FromSeconds(10), "The condition did not come true within 10 seconds.");
            await Task.Delay(20);
        }
    }
}

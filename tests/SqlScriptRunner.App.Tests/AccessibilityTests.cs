using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.App.Tests;

/// <summary>A screen reader can name every field and hears errors and progress.</summary>
public sealed class AccessibilityTests : IDisposable
{
    private const int HistoryTab = 3;
    private readonly Screens screens = new();

    public void Dispose() => screens.Dispose();

    /// <summary>One Job with Scripts and an Execution, selected, and a second Connection.</summary>
    private async Task<MainViewModel> OneJob()
    {
        var runner = screens.Runner;
        var test = runner.AddConnection("SQL01 test", "sql01.corp.local", "deploy_svc", "Sales");
        var job = runner.AddJob("Release 44", test.Id, "Sales", screens.Folder("release-44",
            ("01_tables.sql", "create table dbo.customers (id int)"), ("02_views.sql", "create view dbo.v as select 1")));
        await runner.Start(job.Id, new FakePassPrompts()).Completion;
        var viewModel = new MainViewModel(runner);
        viewModel.SelectedJob = viewModel.Jobs.Single();
        return viewModel;
    }

    /// <summary>The name from AutomationProperties.Name, the LabeledBy label or the content.</summary>
    private static string? AccessibleName(Control control)
    {
        if (AutomationProperties.GetName(control) is { Length: > 0 } name) return name;
        if (AutomationProperties.GetLabeledBy(control) is TextBlock { Text.Length: > 0 } label) return label.Text;
        return (control as ContentControl)?.Content switch
        {
            string text => text,
            Control content => content.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).FirstOrDefault(t => !string.IsNullOrEmpty(t)),
            _ => null,
        };
    }

    /// <summary>The fields of the window, without the parts of control templates such as the TextBox in a NumericUpDown.</summary>
    private static IEnumerable<Control> Fields(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        return window.GetVisualDescendants().OfType<Control>()
            .Where(c => c is TextBox or ComboBox or NumericUpDown or ToggleSwitch or CheckBox && c.TemplatedParent is null);
    }

    /// <summary>Asserts that each field has an accessible name; with <paramref name="buttons"/>, each button too.</summary>
    private static void AssertNamed(Window window, string screen, bool buttons = false)
    {
        var fields = Fields(window).Concat(buttons
            ? window.GetVisualDescendants().OfType<Button>().Where(b => b.TemplatedParent is null) : []).ToList();
        Assert.NotEmpty(fields);
        var unnamed = fields.Where(f => string.IsNullOrWhiteSpace(AccessibleName(f))).Select(f => $"{f.GetType().Name} {f.Name}").ToList();
        Assert.True(unnamed.Count == 0, $"{screen}: no accessible name for {string.Join(", ", unnamed)}");
    }

    [AvaloniaFact]
    public async Task Every_field_on_each_section_and_tab_has_an_accessible_name()
    {
        var viewModel = await OneJob();
        var window = screens.MainWindow(viewModel);
        foreach (var tab in new[] { MainViewModel.SetupTab, MainViewModel.ValidateTab, MainViewModel.ExecutionTab, HistoryTab })
        {
            viewModel.JobTab = tab;
            Dispatcher.UIThread.RunJobs();
            foreach (var expander in window.GetVisualDescendants().OfType<Expander>()) expander.IsExpanded = true;
            AssertNamed(window, $"Jobs tab {tab}");
        }
        viewModel.JobTab = MainViewModel.SetupTab;
        Assert.Contains(Fields(window), f => f is CheckBox && AccessibleName(f) == "Include 01_tables.sql");
        Assert.Contains(Fields(window), f => f is ToggleSwitch && AccessibleName(f) == "Include subfolders");

        await viewModel.GoCommand.ExecuteAsync(Section.Connections);
        viewModel.SelectedConnection = viewModel.ConnectionItems.Single();
        AssertNamed(window, "Connections");

        await viewModel.GoCommand.ExecuteAsync(Section.Settings);
        AssertNamed(window, "Settings");
        Assert.Contains(Fields(window), f => f is ToggleSwitch && AccessibleName(f) == "Stop on first failure");
        Assert.Contains(Fields(window), f => f is ToggleSwitch && AccessibleName(f) == "Validate before running");
    }

    [AvaloniaFact]
    public async Task No_two_buttons_on_one_screen_have_the_same_accessible_name_even_with_every_band_shown()
    {
        screens.Target.BatchError = _ => "Invalid object name 'dbo.missing'."; // the Job gets an error to review
        var viewModel = await OneJob();
        viewModel.CrashWarning = "1 Script was interrupted and may be partly applied.";
        viewModel.TransferError = "The export failed: the disk is full.";
        var window = screens.MainWindow(viewModel);
        Assert.True(viewModel.SelectedJob!.HasError);

        void AssertDistinct(string screen)
        {
            Dispatcher.UIThread.RunJobs();
            var names = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.TemplatedParent is null)
                .Select(AccessibleName).ToList();
            var twice = names.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            Assert.True(twice.Count == 0, $"{screen}: more than one button is named {string.Join(", ", twice)}");
        }
        foreach (var tab in new[] { MainViewModel.SetupTab, MainViewModel.ValidateTab, MainViewModel.ExecutionTab, HistoryTab })
        {
            viewModel.JobTab = tab;
            AssertDistinct($"Jobs tab {tab}");
        }
        await viewModel.GoCommand.ExecuteAsync(Section.Connections);
        viewModel.SelectedConnection = viewModel.ConnectionItems.Single();
        AssertDistinct("Connections");
        await viewModel.GoCommand.ExecuteAsync(Section.Settings);
        AssertDistinct("Settings");
    }

    [AvaloniaFact]
    public async Task Every_field_and_button_in_each_dialog_has_an_accessible_name()
    {
        var viewModel = await OneJob();
        AssertNamed(screens.Show(new AddJobDialog(screens.Runner)), "Add Job", buttons: true);
        AssertNamed(screens.Show(new ConnectionDialog(screens.Runner)), "New Connection", buttons: true);
        AssertNamed(screens.Show(new SignInDialog(screens.Runner.Connections().Single(), canRemember: true)), "Sign in", buttons: true);
        AssertNamed(screens.Show(new UnsavedDialog()), "Unsaved changes", buttons: true);
        AssertNamed(screens.Show(new ConfirmDialog(new("Delete the Job 'Release 44'?", "Delete", "Keep"))), "Confirm", buttons: true);

        TransferChoice? export = null, import = null;
        var path = Path.Combine(screens.Folder("exports"), "export.json");
        (viewModel.AskSaveExport, viewModel.AskOpenExport) = (() => Task.FromResult<string?>(path), () => Task.FromResult<string?>(path));
        viewModel.AskTransfer = choice =>
        {
            if (choice.Title == "Export") export = choice;
            else import = choice;
            return Task.FromResult(choice.Title == "Export");
        };
        await viewModel.ExportCommand.ExecuteAsync(null);
        await viewModel.ImportCommand.ExecuteAsync(null);
        AssertNamed(screens.Show(new TransferDialog(export!)), "Export", buttons: true);
        AssertNamed(screens.Show(new TransferDialog(import!)), "Import", buttons: true);
    }

    /// <summary>The visible buttons of the window whose accessible name is one of <paramref name="names"/>, with their tooltip.</summary>
    private static List<(string? Name, object? Tip)> Tips(Window window, params string[] names)
    {
        Dispatcher.UIThread.RunJobs();
        return window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.TemplatedParent is null)
            .Select(b => (Name: AccessibleName(b), Tip: ToolTip.GetTip(b))).Where(b => names.Contains(b.Name)).ToList();
    }

    [AvaloniaFact]
    public async Task A_button_whose_label_says_everything_has_no_tooltip()
    {
        var viewModel = await OneJob();
        viewModel.CrashWarning = "1 Script was interrupted and may be partly applied.";
        viewModel.TransferError = "The export failed: the disk is full.";
        var window = screens.MainWindow(viewModel);
        var found = Tips(window, "Browse…", "Details", "Dismiss the import or export error");
        await viewModel.GoCommand.ExecuteAsync(Section.Settings);
        found.AddRange(Tips(window, "Show in folder"));
        found.AddRange(Tips(screens.Show(new AddJobDialog(screens.Runner)), "Cancel"));
        found.AddRange(Tips(screens.Show(new ConnectionDialog(screens.Runner)), "Cancel"));
        found.AddRange(Tips(screens.Show(new SignInDialog(screens.Runner.Connections().Single(), canRemember: true)), "Cancel"));
        found.AddRange(Tips(screens.Show(new UnsavedDialog()), "Save and continue", "Cancel"));
        found.AddRange(Tips(screens.Show(new ConfirmDialog(new("Delete the Job 'Release 44'?", "Delete", "Keep"))), "Delete", "Keep"));

        Assert.Equal(11, found.Count);
        var repeated = found.Where(b => b.Tip is not null).Select(b => $"{b.Name}: {b.Tip}").ToList();
        Assert.True(repeated.Count == 0, $"tooltips that repeat the label: {string.Join("; ", repeated)}");
    }

    [AvaloniaFact]
    public async Task Error_and_warning_banners_are_assertive_and_progress_and_test_result_are_polite()
    {
        var viewModel = await OneJob();
        var job = viewModel.SelectedJob!;
        // The banners show only on failures that are slow to cause, so each gets a marker text.
        foreach (var property in new[] { "LastError", "SaveError", "ValidationError", "HistoryError" })
            typeof(JobItem).GetProperty(property)!.SetValue(job, $"banner {property}");
        (viewModel.TransferError, viewModel.CrashWarning) = ("banner TransferError", "banner CrashWarning");
        var window = screens.MainWindow(viewModel);
        Dispatcher.UIThread.RunJobs();

        var banners = new HashSet<Border>(); // JobsView LastError and SaveError, Validate, History, TopBar Transfer and Crash
        foreach (var tab in new[] { MainViewModel.SetupTab, MainViewModel.ValidateTab, HistoryTab })
        {
            viewModel.JobTab = tab;
            Dispatcher.UIThread.RunJobs();
            banners.UnionWith(BannersWithMarker(window));
        }
        await viewModel.GoCommand.ExecuteAsync(Section.Connections);
        var connection = viewModel.SelectedConnection = viewModel.ConnectionItems.Single();
        typeof(ConnectionItem).GetProperty("SaveError")!.SetValue(connection, "banner SaveError");
        screens.Target.ConnectError = _ => "Login failed for user 'deploy_svc'.";
        await connection.TestCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        banners.UnionWith(BannersWithMarker(window)); // and the Connection's SaveError

        Assert.Equal(7, banners.Count);
        Assert.All(banners, b => Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(b)));
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(TextBlockWith(window, connection.TestResult!)));
        await viewModel.GoCommand.ExecuteAsync(Section.Jobs);
        viewModel.JobTab = MainViewModel.ExecutionTab;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(TextBlockWith(window, job.Shown.ProgressPercentText)));
    }

    [AvaloniaFact]
    public async Task Every_dialog_field_has_its_label_above_it()
    {
        await OneJob();
        foreach (var (dialog, screen) in new (Window, string)[]
                 {
                     (screens.Show(new AddJobDialog(screens.Runner)), "Add Job"),
                     (screens.Show(new ConnectionDialog(screens.Runner)), "New Connection"),
                     (screens.Show(new SignInDialog(screens.Runner.Connections().Single(), canRemember: true)), "Sign in"),
                 })
        {
            var labelled = Fields(dialog).Where(f => AutomationProperties.GetLabeledBy(f) is TextBlock).ToList();
            Assert.NotEmpty(labelled);
            foreach (var field in labelled)
            {
                var label = (TextBlock)AutomationProperties.GetLabeledBy(field)!;
                var labelAt = label.TranslatePoint(new(0, label.Bounds.Height), dialog)!.Value;
                var fieldAt = field.TranslatePoint(new(0, 0), dialog)!.Value;
                Assert.True(labelAt.Y <= fieldAt.Y && Math.Abs(labelAt.X - fieldAt.X) < 1,
                    $"{screen}: the label '{label.Text}' is not above its field {field.Name}");
            }
        }
    }

    [AvaloniaFact]
    public async Task Dialog_error_banners_are_assertive_and_the_test_result_is_polite_with_a_status_dot()
    {
        await OneJob();
        foreach (var dialog in new Window[] { screens.Show(new AddJobDialog(screens.Runner)), screens.Show(new ConnectionDialog(screens.Runner)) })
        {
            dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var banner = dialog.Get<Border>("Problem");
            Assert.True(banner.IsVisible, $"{dialog.Title}: no error banner");
            Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(banner));
        }

        var connection = screens.Show(new ConnectionDialog(screens.Runner));
        screens.Target.ConnectError = _ => "Login failed for user 'deploy_svc'.";
        connection.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Test Connection")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        var result = connection.Get<TextBlock>("TestResult");
        Assert.StartsWith("The connection failed.", result.Text);
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(result));
        var dot = connection.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Single(e => e.Classes.Contains("dot"));
        Assert.True(dot.IsEffectivelyVisible);
        Assert.Equal("Failed", dot.Tag);
    }

    private static List<Border> BannersWithMarker(Window window) => window.GetVisualDescendants().OfType<TextBlock>()
        .Where(t => t.Text?.StartsWith("banner ") == true)
        .Select(t => t.GetVisualAncestors().OfType<Border>().First(b => b.Classes.Contains("notice")))
        .Distinct().ToList();

    private static TextBlock TextBlockWith(Window window, string text) =>
        window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == text && t.IsEffectivelyVisible);

    [AvaloniaFact]
    public async Task Every_h1_and_h2_is_a_heading()
    {
        var viewModel = await OneJob();
        var window = screens.MainWindow(viewModel);
        var headings = new HashSet<TextBlock>();
        foreach (var tab in new[] { MainViewModel.SetupTab, MainViewModel.ValidateTab, MainViewModel.ExecutionTab, HistoryTab })
        {
            viewModel.JobTab = tab;
            Dispatcher.UIThread.RunJobs();
            headings.UnionWith(Headings(window));
        }
        await viewModel.GoCommand.ExecuteAsync(Section.Connections);
        viewModel.SelectedConnection = viewModel.ConnectionItems.Single();
        Dispatcher.UIThread.RunJobs();
        headings.UnionWith(Headings(window));
        await viewModel.GoCommand.ExecuteAsync(Section.Settings);
        Dispatcher.UIThread.RunJobs();
        headings.UnionWith(Headings(window));

        Assert.Contains(headings, t => t.Classes.Contains("h1"));
        Assert.All(headings, t => Assert.Equal(t.Classes.Contains("h1") ? 1 : 2, AutomationProperties.GetHeadingLevel(t)));
    }

    private static IEnumerable<TextBlock> Headings(Window window) =>
        window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("h1") || t.Classes.Contains("h2"));
}

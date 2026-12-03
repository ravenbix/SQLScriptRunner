using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.App.Tests;

public sealed class WindowTests : IDisposable
{
    private readonly Screens screens = new();

    public void Dispose() => screens.Dispose();

    [AvaloniaFact]
    public void The_window_opens_at_1280_by_720_in_the_centre_with_a_minimum_of_1280_by_600_and_the_logo_as_its_icon()
    {
        var window = screens.MainWindow();

        // 1280 x 600 fits a 1080p laptop at 150% scaling.
        Assert.Equal((1280, 720, 1280, 600), (window.Width, window.Height, window.MinWidth, window.MinHeight));
        Assert.Equal(WindowStartupLocation.CenterScreen, window.WindowStartupLocation);
        Assert.NotNull(window.Icon);
    }

    private async Task<MainViewModel> ExecutedJob(int scripts)
    {
        var connection = screens.Runner.AddConnection("SQL01 test", "sql01", "deploy_svc", "Sales");
        var job = screens.Runner.AddJob("Release 44", connection.Id, "Sales",
            screens.Folder("release", Enumerable.Range(1, scripts).Select(i => ($"{i:000}.sql", $"select {i}")).ToArray()));
        await screens.Runner.Start(job.Id, new FakePassPrompts()).Completion;
        return new MainViewModel(screens.Runner);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task At_1280_by_600_the_execution_tab_shows_at_least_8_scripts(bool errorBanner)
    {
        if (errorBanner) screens.Target.BatchError = sql => sql == "select 30" ? "Invalid object name 'missing'." : null;
        var viewModel = await ExecutedJob(scripts: 30);
        Assert.Equal(errorBanner, viewModel.SelectedJob!.HasError);
        viewModel.JobTab = MainViewModel.ExecutionTab;
        var window = screens.MainWindow(viewModel);
        window.Height = 600;
        Dispatcher.UIThread.RunJobs();

        var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ScriptsList");
        var row = list.ContainerFromIndex(0)!;
        Assert.True(list.Bounds.Height / row.Bounds.Height >= 8, $"{list.Bounds.Height / row.Bounds.Height:0.0} rows");
    }

    [AvaloniaTheory]
    [InlineData(MainViewModel.SetupTab)]
    [InlineData(MainViewModel.ValidateTab)]
    [InlineData(MainViewModel.HistoryTab)]
    public async Task At_1280_by_600_every_control_on_the_tab_is_in_the_window_or_in_a_scroll_viewer(int tab)
    {
        var viewModel = await ExecutedJob(scripts: 30);
        viewModel.JobTab = tab;
        var window = screens.MainWindow(viewModel);
        window.Height = 600;
        Dispatcher.UIThread.RunJobs();

        var outside = window.GetVisualDescendants().OfType<Avalonia.Input.InputElement>()
            .Where(c => c is Button or TextBox or ComboBox or ToggleSwitch or CheckBox or ListBox or NumericUpDown && c.IsEffectivelyVisible)
            .Where(c => !c.GetVisualAncestors().OfType<ScrollViewer>().Any())
            .Where(c => c.TranslatePoint(new Point(0, c.Bounds.Height), window) is not { } bottom || bottom.Y > window.ClientSize.Height + 0.5)
            .Select(c => $"{c.GetType().Name} {(c as ContentControl)?.Content}").ToList();
        Assert.Empty(outside);
    }

    [AvaloniaFact]
    public async Task The_header_buttons_open_their_sections()
    {
        var viewModel = new MainViewModel(screens.Runner);
        var nav = screens.MainWindow(viewModel).GetLogicalDescendants().OfType<Button>().Where(b => b.Classes.Contains("nav")).ToList();

        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)nav[2].Command!).ExecuteAsync(nav[2].CommandParameter);
        Assert.Equal((Section.Settings, true), (viewModel.Section, viewModel.IsSettings));
        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)nav[1].Command!).ExecuteAsync(nav[1].CommandParameter);
        Assert.Equal(Section.Connections, viewModel.Section);
        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)nav[0].Command!).ExecuteAsync(nav[0].CommandParameter);
        Assert.Equal(Section.Jobs, viewModel.Section);
    }

    [AvaloniaFact]
    public void The_confirm_dialog_names_its_action_and_what_stays_and_the_safe_button_is_the_default()
    {
        var buttons = new ConfirmDialog(new("The Job Release 44 has a Pass in progress on the same Target, sql01, Sales. Continue this Pass?",
            "Continue this Pass", "Keep waiting")).GetLogicalDescendants().OfType<Button>().ToList();

        Assert.Equal(["Continue this Pass", "Keep waiting"], buttons.Select(b => b.Content as string));
        Assert.Equal([false, true], buttons.Select(b => b.IsDefault));
        Assert.DoesNotContain("undone", ToolTip.GetTip(buttons[0]) as string); // the tooltip fits every question it asks
    }

    [AvaloniaFact]
    public void Only_a_delete_or_force_stop_confirmation_has_a_danger_act_button()
    {
        bool Danger(Confirmation question) => new ConfirmDialog(question).GetLogicalDescendants().OfType<Button>().First().Classes.Contains("danger");

        Assert.True(Danger(Confirmation.Delete("Delete the Job 'Release 44'?")));
        Assert.True(Danger(JobItem.ForceStopQuestion));
        Assert.True(Danger(MainViewModel.ClosePassQuestion));
        Assert.False(Danger(JobItem.CancelQuestion));
        Assert.False(Danger(new("The Job Release 44 has a Pass in progress on the same Target, sql01, Sales. Continue this Pass?",
            "Continue this Pass", "Keep waiting")));
    }

    [AvaloniaFact]
    public async Task Every_connection_detail_and_the_settings_section_have_the_same_width()
    {
        screens.Runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        screens.Runner.AddConnection("SQL02 integrated with a long name", "sql02.corp.local", "", "Sales", signIn: Core.SignIn.Windows);
        var viewModel = new MainViewModel(screens.Runner);
        var window = screens.MainWindow(viewModel);
        await viewModel.GoCommand.ExecuteAsync(Section.Connections);

        double Width(Control view) => ((Control)view.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.IsEffectivelyVisible && s.Content is StackPanel).Content!).Bounds.Width;
        var widths = new List<double>();
        foreach (var connection in viewModel.ConnectionItems)
        {
            viewModel.SelectedConnection = connection;
            Dispatcher.UIThread.RunJobs();
            widths.Add(Width(window.GetVisualDescendants().OfType<ConnectionsView>().Single()));
        }
        await viewModel.GoCommand.ExecuteAsync(Section.Settings);
        Dispatcher.UIThread.RunJobs();
        widths.Add(Width(window.GetVisualDescendants().OfType<SettingsView>().Single()));

        Assert.Single(widths.Distinct());
    }

    [AvaloniaTheory]
    [InlineData(FontWeight.Normal)]
    [InlineData(FontWeight.SemiBold)]
    public void Body_text_is_the_embedded_inter_in_each_weight_the_app_uses(FontWeight weight)
    {
        var body = (FontFamily)Application.Current!.FindResource("Body")!;

        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(body, FontStyle.Normal, weight), out var glyphs));
        Assert.StartsWith("Inter", glyphs.FamilyName); // the SemiBold file names its family "Inter SemiBold"
        Assert.Equal(weight, glyphs.Weight);
    }

    [AvaloniaFact]
    public async Task The_text_in_each_text_box_and_number_box_is_centred_vertically()
    {
        var viewModel = new MainViewModel(screens.Runner);
        var window = screens.MainWindow(viewModel);
        await viewModel.GoCommand.ExecuteAsync(Section.Settings);
        Dispatcher.UIThread.RunJobs();
        var dialog = screens.Show(new ConnectionDialog(screens.Runner));

        var boxes = window.GetVisualDescendants().Concat(dialog.GetVisualDescendants()).OfType<TemplatedControl>()
            .Where(c => c is TextBox or NumericUpDown && c.IsEffectivelyVisible).ToList();

        Assert.Contains(boxes, b => b is NumericUpDown);
        Assert.All(boxes, b => Assert.Equal(VerticalAlignment.Center, b is TextBox t ? t.VerticalContentAlignment : ((NumericUpDown)b).VerticalContentAlignment));
    }

    // On the UI thread: disposing Screens touches the dispatcher, and from a test thread that runs before the first AvaloniaFact it
    // would bind the dispatcher to that thread, so later Avalonia tests fail at setup.
    [AvaloniaFact]
    public void The_data_folder_is_the_local_application_data_folder_unless_data_folder_names_another()
    {
        var other = Path.Combine(Path.GetTempPath(), "ssr-smoke");

        var normal = AppOptions.Parse([]);
        var smoke = AppOptions.Parse(["--data-folder", other]);

        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SqlScriptRunner"), normal.DataFolder);
        Assert.Equal("SQL Script Runner", normal.WindowTitle);
        Assert.Equal(other, smoke.DataFolder);
        Assert.Equal($"SQL Script Runner · {other}", smoke.WindowTitle);
    }
}

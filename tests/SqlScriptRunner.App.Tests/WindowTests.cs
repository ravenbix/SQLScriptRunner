using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;

namespace SqlScriptRunner.App.Tests;

public sealed class WindowTests : IDisposable
{
    private readonly Screens screens = new();

    public void Dispose() => screens.Dispose();

    [AvaloniaFact]
    public void The_window_opens_at_1280_by_720_in_the_centre_and_that_is_its_minimum_size_with_the_logo_as_its_icon()
    {
        var window = screens.MainWindow();

        Assert.Equal((1280, 720, 1280, 720), (window.Width, window.Height, window.MinWidth, window.MinHeight));
        Assert.Equal(WindowStartupLocation.CenterScreen, window.WindowStartupLocation);
        Assert.NotNull(window.Icon);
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
    public void The_yes_tooltip_of_the_confirm_dialog_fits_every_question_it_asks()
    {
        var yes = new ConfirmDialog("The Job Release 44 has a Pass in progress on the same Target, sql01, Sales. Continue this Pass?")
            .GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == "Yes");

        Assert.DoesNotContain("undone", ToolTip.GetTip(yes) as string);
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

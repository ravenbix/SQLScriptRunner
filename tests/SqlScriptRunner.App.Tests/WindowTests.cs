using Avalonia.Controls;
using Avalonia.Headless.XUnit;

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

using Avalonia.Headless.XUnit;
using SQLScriptRunner.Views;
using Xunit;

namespace SQLScriptRunner.UITests;

public class MainWindowTests
{
    [AvaloniaFact]
    public void The_main_window_opens()
    {
        var window = new MainWindow();

        window.Show();

        Assert.True(window.IsVisible);
    }
}

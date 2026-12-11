using Avalonia;
using Avalonia.Headless;
using SQLScriptRunner.UITests;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace SQLScriptRunner.UITests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

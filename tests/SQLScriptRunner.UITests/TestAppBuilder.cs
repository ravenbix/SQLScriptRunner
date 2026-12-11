using Avalonia;
using Avalonia.Headless;
using SQLScriptRunner.UITests;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace SQLScriptRunner.UITests;

public static class TestAppBuilder
{
    // Skia draws the frames, so that the tests can measure a render.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

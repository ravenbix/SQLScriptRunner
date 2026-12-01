using Avalonia;
using Avalonia.Headless;
using SqlScriptRunner.App.Tests;

[assembly: AvaloniaTestApplication(typeof(TestApp))]

namespace SqlScriptRunner.App.Tests;

/// <summary>The real App with its themes and styles, rendered by Skia without a screen.</summary>
public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

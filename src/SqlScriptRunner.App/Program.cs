using Avalonia;

namespace SqlScriptRunner.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        App.Options = AppOptions.Parse(args);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Used by the visual designer as well.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}

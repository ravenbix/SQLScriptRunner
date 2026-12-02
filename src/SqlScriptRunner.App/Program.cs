using Avalonia;

namespace SqlScriptRunner.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        App.Options = AppOptions.Parse(args);
        // A second launch with the same data folder brings the open window to the front and exits.
        using var instance = SingleInstance.Start(App.Options.DataFolder, App.BringToFront);
        if (instance is null) return;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Used by the visual designer as well.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}

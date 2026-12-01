using Avalonia;

namespace SqlScriptRunner.Prototype;

internal static class Program
{
    public static string StartVariant { get; private set; } = "A";
    public static string? ScreenshotFolder { get; private set; }

    // Usage: dotnet run --project prototype/MainWindow -- [--variant A|B|C] [--screenshots <folder>]
    [STAThread]
    public static void Main(string[] args)
    {
        for (var i = 0; i + 1 < args.Length; i++)
        {
            if (args[i] == "--variant") StartVariant = args[i + 1].ToUpperInvariant();
            if (args[i] == "--screenshots") ScreenshotFolder = Path.GetFullPath(args[i + 1]);
        }
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}

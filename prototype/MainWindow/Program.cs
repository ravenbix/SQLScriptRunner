using Avalonia;

namespace SqlScriptRunner.Prototype;

internal static class Program
{
    public static string StartVariant { get; private set; } = "A";
    public static string? ScreenshotFolder { get; private set; }
    public static (int W, int H)? StartSize { get; private set; }

    // Usage: dotnet run --project prototype/MainWindow -- [--variant A|B|C] [--size 800x600] [--screenshots <folder>]
    [STAThread]
    public static void Main(string[] args)
    {
        for (var i = 0; i + 1 < args.Length; i++)
        {
            if (args[i] == "--variant") StartVariant = args[i + 1].ToUpperInvariant();
            if (args[i] == "--screenshots") ScreenshotFolder = Path.GetFullPath(args[i + 1]);
            if (args[i] == "--size" && args[i + 1].Split('x') is [var w, var h] && int.TryParse(w, out var wi) && int.TryParse(h, out var hi))
                StartSize = (wi, hi);
        }
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}

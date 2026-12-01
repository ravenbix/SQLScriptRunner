using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace SqlScriptRunner.Prototype;

public sealed class App : Application
{
    public static Window MainWindow { get; private set; } = null!;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = MainWindow = new ShellWindow(Program.StartVariant, Program.ScreenshotFolder);
        base.OnFrameworkInitializationCompleted();
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using SqlScriptRunner.Core;
using SqlScriptRunner.SqlServer;

namespace SqlScriptRunner.App;

public sealed class App : Application
{
    public static AppOptions Options { get; set; } = AppOptions.Parse([]);

    /// <summary>Brings the main window to the front, from any thread. Does nothing before the main window exists.</summary>
    public static void BringToFront()
    {
        if (Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } window }) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        });
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <summary>Applies Light, Dark or the operating system's setting to every window.</summary>
    public static void Apply(Appearance appearance) => Current!.RequestedThemeVariant = appearance switch
    {
        Appearance.Light => ThemeVariant.Light,
        Appearance.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Null (Linux without a secret service): Remember is unavailable and the password is asked each time a Pass starts.
            ISecretStore? secrets =
                OperatingSystem.IsWindows() ? new WindowsSecretStore()
                : OperatingSystem.IsMacOS() ? new KeychainSecretStore()
                : OperatingSystem.IsLinux() ? SecretServiceSecretStore.IfAvailable()
                : null;
            var clock = TimeProvider.System;
            var runner = new ScriptRunner(ScriptRunner.DatabasePath(Options.DataFolder), new SqlServerTargetDatabase(), clock, secrets);
            // Program holds the data folder for this instance, so no other window's Pass is in progress here.
            var crashWarning = runner.RecoverInterrupted();
            Apply(runner.Appearance());
            desktop.MainWindow = new MainWindow(new MainViewModel(runner, clock) { CrashWarning = crashWarning }) { Title = Options.WindowTitle };
        }
        base.OnFrameworkInitializationCompleted();
    }
}

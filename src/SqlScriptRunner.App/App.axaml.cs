using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SqlScriptRunner.Core;
using SqlScriptRunner.SqlServer;

namespace SqlScriptRunner.App;

public sealed class App : Application
{
    public static AppOptions Options { get; set; } = AppOptions.Parse([]);

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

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
            var runner = new ScriptRunner(ScriptRunner.DatabasePath(Options.DataFolder), new SqlServerTargetDatabase(), secretStore: secrets);
            desktop.MainWindow = new MainWindow(new MainViewModel(runner)) { Title = Options.WindowTitle };
        }
        base.OnFrameworkInitializationCompleted();
    }
}

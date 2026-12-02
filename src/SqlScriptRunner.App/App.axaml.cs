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
            // shortcut: DPAPI on Windows only; elsewhere the password is asked each time a Pass starts. #35 adds the Keychain and Secret Service.
            ISecretStore? secrets = OperatingSystem.IsWindows() ? new WindowsSecretStore() : null;
            var runner = new ScriptRunner(ScriptRunner.DatabasePath(Options.DataFolder), new SqlServerTargetDatabase(), secretStore: secrets);
            desktop.MainWindow = new MainWindow(new MainViewModel(runner)) { Title = Options.WindowTitle };
        }
        base.OnFrameworkInitializationCompleted();
    }
}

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
            // No secret store yet: the password is asked each time a Pass starts.
            var runner = new ScriptRunner(ScriptRunner.DatabasePath(Options.DataFolder), new SqlServerTargetDatabase());
            desktop.MainWindow = new MainWindow(new MainViewModel(runner)) { Title = Options.WindowTitle };
        }
        base.OnFrameworkInitializationCompleted();
    }
}

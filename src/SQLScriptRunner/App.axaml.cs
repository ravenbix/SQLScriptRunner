using System.Linq;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SQLScriptRunner.ViewModels;
using SQLScriptRunner.Views;

namespace SQLScriptRunner;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainViewModel(AppState.DefaultPath, desktop.Args?.FirstOrDefault()),
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
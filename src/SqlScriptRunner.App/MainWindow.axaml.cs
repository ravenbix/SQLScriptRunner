using Avalonia.Controls;

namespace SqlScriptRunner.App;

public sealed partial class MainWindow : Window
{
    // For the XAML previewer.
    public MainWindow() => InitializeComponent();

    /// <summary>Opens at 16:9, 1280 x 720, in the centre of the screen; that is also the minimum size (see the XAML).</summary>
    public MainWindow(MainViewModel viewModel) : this()
    {
        Icon = Logo.WindowIcon();
        DataContext = viewModel;
        viewModel.AskAddJob = () => new AddJobDialog(viewModel.Runner).ShowDialog<Core.Job?>(this);
        viewModel.AskPassword = connection => new SignInDialog(connection).ShowDialog<string?>(this);
    }
}

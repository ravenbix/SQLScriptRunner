using Avalonia.Controls;
using Avalonia.Threading;
using SQLScriptRunner.ViewModels;

namespace SQLScriptRunner.Views;

public partial class ConnectionsView : UserControl
{
    public ConnectionsView()
    {
        InitializeComponent();

        // The view model refuses a mode that is not enabled, but the binding does not read the value back during its
        // own write. Show the value of the view model after the write.
        Authentication.SelectionChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (DataContext is ConnectionsViewModel viewModel && !Equals(Authentication.SelectedItem, viewModel.Authentication))
                Authentication.SelectedItem = viewModel.Authentication;
        });
    }
}

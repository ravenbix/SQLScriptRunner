using Avalonia.Controls;
using Avalonia.Interactivity;
using SQLScriptRunner.ViewModels;

namespace SQLScriptRunner.Views;

public partial class JobEditorView : UserControl
{
    public JobEditorView() => InitializeComponent();

    private async void BrowseClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window && await window.PickFolder() is { } folder
            && DataContext is JobsViewModel viewModel)
        {
            viewModel.ScriptFolder = folder;
        }
    }
}

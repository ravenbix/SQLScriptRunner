using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using SQLScriptRunner.Engine;
using SQLScriptRunner.ViewModels;

namespace SQLScriptRunner.Views;

public partial class ValidateView : UserControl
{
    public ValidateView() => InitializeComponent();

    private async void CopyAllClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ValidateViewModel viewModel && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(viewModel.CopyText);
    }

    private async void OpenInEditorClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ValidateResult result } && DataContext is ValidateViewModel viewModel
            && TopLevel.GetTopLevel(this) is MainWindow window)
        {
            await viewModel.OpenInEditor(result, window.OpenInEditor);
        }
    }
}

using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SqlScriptRunner.App;

/// <summary>Asks Save and continue, Discard changes or Cancel (US-14). Closing the window cancels.</summary>
public sealed partial class UnsavedDialog : Window
{
    public UnsavedDialog() => InitializeComponent();

    private void SaveAndContinue(object? sender, RoutedEventArgs e) => Close(UnsavedChoice.SaveAndContinue);

    private void DiscardChanges(object? sender, RoutedEventArgs e) => Close(UnsavedChoice.DiscardChanges);

    private void Cancel(object? sender, RoutedEventArgs e) => Close(UnsavedChoice.Cancel);
}

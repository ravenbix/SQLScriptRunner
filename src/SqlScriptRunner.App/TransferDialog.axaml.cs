using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SqlScriptRunner.App;

/// <summary>The Import or Export dialog: ticks Jobs and Connections in the <see cref="TransferChoice"/>. Closes with true to go on.</summary>
public sealed partial class TransferDialog : Window
{
    // For the XAML previewer.
    public TransferDialog() => InitializeComponent();

    public TransferDialog(TransferChoice choice) : this() => DataContext = choice;

    private void OnGo(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}

using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SQLScriptRunner.ViewModels;

namespace SQLScriptRunner.Views;

public partial class MainWindow : Window
{
    private IInputElement? _dialogOpener;

    /// <summary>Gives the path of the Workspace file to open (false) or to make (true), or null. The default is the OS file picker.</summary>
    public Func<bool, Task<string?>> PickWorkspaceFile { get; set; }

    /// <summary>Gives the path of a folder, or null. The default is the OS folder picker.</summary>
    public Func<Task<string?>> PickFolder { get; set; }

    /// <summary>Opens a file with the default program of the OS. Gives false when no program opened it.</summary>
    public Func<string, Task<bool>> OpenInEditor { get; set; }

    /// <summary>Gives the path of the Export file to write, or null. The default is the OS file picker.</summary>
    public Func<Task<string?>> PickExportFile { get; set; }

    public MainWindow()
    {
        InitializeComponent();
        PickExportFile = async () => (await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "Export to a file",
            DefaultExtension = "json",
            FileTypeChoices = [new("Export file") { Patterns = ["*.json"] }],
        }))?.TryGetLocalPath();
        PickWorkspaceFile = PickWithTheOs;
        OpenInEditor = path => Launcher.LaunchFileInfoAsync(new System.IO.FileInfo(path));
        PickFolder = async () =>
            (await StorageProvider.OpenFolderPickerAsync(new() { Title = "Script folder" })).FirstOrDefault()?.TryGetLocalPath();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel viewModel)
            {
                Body.ColumnDefinitions[0].Width = new GridLength(Math.Clamp(viewModel.State.LeftListWidth, 160, 520));
                viewModel.ViewRequested += jobs => (jobs ? JobsTab : ConnectionsTab).IsChecked = true;
            }

            ApplyTheme();
        };
        Classes.Set("reduced-motion", ReducedMotion.OsAsks());

        // The app state file holds the selection (section 5.7 of the spec). The view model stores it.
        ThemeSelector.SelectionChanged += (_, _) => ApplyTheme();

        // Avalonia opens a tooltip for the pointer only. Open it for keyboard focus also, after the same delay.
        var focusTip = new DispatcherTimer();
        Control? focused = null;
        focusTip.Tick += (_, _) =>
        {
            focusTip.Stop();
            if (focused is not { IsFocused: true })
                return;
            // The default place is at the pointer, and the pointer can be anywhere. Show the tooltip at the control.
            if (ToolTip.GetPlacement(focused) == PlacementMode.Pointer)
                ToolTip.SetPlacement(focused, PlacementMode.Bottom);
            ToolTip.SetIsOpen(focused, true);
        };
        AddHandler(GotFocusEvent, (_, e) =>
        {
            focusTip.Stop();
            if (e.Source is Control control && ToolTip.GetTip(control) is not null
                && e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional)
            {
                focused = control;
                focusTip.Interval = TimeSpan.FromMilliseconds(ToolTip.GetShowDelay(control));
                focusTip.Start();
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(LostFocusEvent, (_, e) =>
        {
            if (e.Source == focused && focused is not null)
                ToolTip.SetIsOpen(focused, false);
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        // The dialog host. Focus moves into the dialog, Tab stays in it (TabNavigation="Cycle"), Escape goes to its
        // IsCancel button, and focus returns to the command that opened it.
        DialogHost.PropertyChanged += (_, e) =>
        {
            if (e.Property != ContentControl.ContentProperty)
                return;
            var open = DialogHost.Content is not null;
            if (open && !DialogBackdrop.IsVisible)
                _dialogOpener = FocusManager?.GetFocusedElement();
            // The Validate panel (also in the pre-run summary) has a list and sets its own width. Each other dialog wraps its text at 520.
            Dialog.MaxWidth = DialogHost.Content is ValidateViewModel or PreRunViewModel ? double.PositiveInfinity : 520;
            DialogBackdrop.IsVisible = open;
            Shell.IsEnabled = !open;
            if (open)
            {
                UpdateLayout();
                // A dialog with a new view (not the first dialog) gets its view after this handler: try again then.
                if (!FocusDialog())
                    Dispatcher.UIThread.Post(() => FocusDialog());
            }
            else
            {
                _dialogOpener?.Focus();
                _dialogOpener = null;
            }
        };
    }

    private bool FocusDialog() =>
        DialogHost.Content is not null && Dialog.GetVisualDescendants().OfType<InputElement>()
            .FirstOrDefault(c => c.Focusable && c.IsEffectivelyEnabled && c.IsEffectivelyVisible)?.Focus() == true;

    private void ApplyTheme() => Application.Current!.RequestedThemeVariant = (DataContext as MainViewModel)?.Theme switch
    {
        "Light" => ThemeVariant.Light,
        "Dark" => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    protected override void OnClosed(EventArgs e)
    {
        (DataContext as MainViewModel)?.Close(Body.ColumnDefinitions[0].Width.Value);
        base.OnClosed(e);
    }

    private async void OpenWorkspaceClick(object? sender, RoutedEventArgs e)
    {
        if (await PickWorkspaceFile(false) is { } path)
            ((MainViewModel)DataContext!).OpenWorkspace(path);
    }

    private async void NewWorkspaceClick(object? sender, RoutedEventArgs e)
    {
        if (await PickWorkspaceFile(true) is { } path)
            ((MainViewModel)DataContext!).NewWorkspace(path);
    }

    private async void ExportClick(object? sender, RoutedEventArgs e)
    {
        // With no file, the Export dialog stays open.
        if (await PickExportFile() is { } path)
            ((MainViewModel)DataContext!).Export(path);
    }

    private void CloseDialogClick(object? sender, RoutedEventArgs e) => ((MainViewModel)DataContext!).Dialog = null;

    // The user selects the Job again: the Run view goes back to the newest Run (section 12.6 of the spec).
    private void JobListTapped(object? sender, TappedEventArgs e) => ((MainViewModel)DataContext!).Jobs?.GoToNewest();

    private async Task<string?> PickWithTheOs(bool create)
    {
        FilePickerFileType[] types = [new("Workspace") { Patterns = ["*.ssrw"] }];
        var file = create
            ? await StorageProvider.SaveFilePickerAsync(new() { Title = "New Workspace", DefaultExtension = "ssrw", FileTypeChoices = types })
            : (await StorageProvider.OpenFilePickerAsync(new() { Title = "Open a Workspace", FileTypeFilter = types })).FirstOrDefault();
        return file?.TryGetLocalPath();
    }
}

using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace SqlScriptRunner.App;

public sealed partial class MainWindow : Window
{
    // For the XAML previewer.
    public MainWindow() => InitializeComponent();

    /// <summary>Opens at 16:9, 1280 x 720, in the centre of the screen. The minimum is 1280 x 600, to fit a 1080p laptop at 150% (see the XAML).</summary>
    public MainWindow(MainViewModel viewModel) : this()
    {
        Icon = Logo.WindowIcon();
        DataContext = viewModel;
        viewModel.AskAddJob = () => new AddJobDialog(viewModel.Runner).ShowDialog<Core.Job?>(this);
        viewModel.AskPassword = async connection =>
            await new SignInDialog(connection, viewModel.Runner.CanRememberPasswords).ShowDialog<SignInAnswer?>(this) is { } answer
                ? viewModel.SignedIn(connection, answer) : null;
        viewModel.AskUnsaved = () => new UnsavedDialog().ShowDialog<UnsavedChoice>(this);
        viewModel.AskNewConnection = () => new ConnectionDialog(viewModel.Runner).ShowDialog<Core.Connection?>(this);
        viewModel.AskConfirm = question => new ConfirmDialog(question).ShowDialog<bool>(this);
        viewModel.AskFolder = async () =>
            await StorageProvider.OpenFolderPickerAsync(new() { Title = "Choose the folder with the Scripts" }) is [var folder, ..]
                ? folder.TryGetLocalPath() : null;
        viewModel.AskSaveCsv = async name =>
            await StorageProvider.SaveFilePickerAsync(new()
            {
                Title = "Export the Execution to CSV", SuggestedFileName = name, DefaultExtension = "csv",
                FileTypeChoices = [new FilePickerFileType("CSV file") { Patterns = ["*.csv"] }],
            }) is { } file ? file.TryGetLocalPath() : null;
        viewModel.AskTransfer = choice => new TransferDialog(choice).ShowDialog<bool>(this);
        FilePickerFileType exportType = new("SQL Script Runner export") { Patterns = ["*.json"] };
        viewModel.AskSaveExport = async () =>
            await StorageProvider.SaveFilePickerAsync(new()
            {
                Title = "Export Jobs and Connections", SuggestedFileName = "SQL Script Runner export", DefaultExtension = "json",
                FileTypeChoices = [exportType],
            }) is { } file ? file.TryGetLocalPath() : null;
        viewModel.AskOpenExport = async () =>
            await StorageProvider.OpenFilePickerAsync(new() { Title = "Import Jobs and Connections", FileTypeFilter = [exportType, FilePickerFileTypes.All] })
                is [var file, ..] ? file.TryGetLocalPath() : null;
        viewModel.ApplyAppearance = App.Apply;
        viewModel.ShowFolder = folder => Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder));
        // There is no file-system watcher: the folder state is read again when the window gets focus.
        Activated += (_, _) => viewModel.RefreshFolders();
    }

    private bool closeConfirmed, confirming;

    // Closing with unsaved changes (US-14) or during a Pass (US-6) asks first.
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (closeConfirmed || DataContext is not MainViewModel viewModel || !viewModel.HasUnsavedChanges && !viewModel.PassInProgress) return;
        e.Cancel = true;
        if (!confirming) _ = CloseWhenConfirmedAsync(viewModel);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        (DataContext as MainViewModel)?.StopValidations();
    }

    private async Task CloseWhenConfirmedAsync(MainViewModel viewModel)
    {
        confirming = true;
        try
        {
            if (!await viewModel.ConfirmCloseAsync()) return;
        }
        finally
        {
            confirming = false;
        }
        closeConfirmed = true;
        Close();
    }
}

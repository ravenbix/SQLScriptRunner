// PROTOTYPE, throwaway. Code-behind for the shared parts and pages.
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;

namespace SqlScriptRunner.Prototype;

public partial class TopBar : UserControl { public TopBar() => InitializeComponent(); }
public partial class SaveBar : UserControl { public SaveBar() => InitializeComponent(); }
public partial class JobList : UserControl { public JobList() => InitializeComponent(); }
public partial class TargetBar : UserControl { public TargetBar() => InitializeComponent(); }
public partial class SetupForm : UserControl { public SetupForm() => InitializeComponent(); }
public partial class ValidationView : UserControl { public ValidationView() => InitializeComponent(); }
public partial class HistoryView : UserControl
{
    public HistoryView()
    {
        InitializeComponent();
        Executions.DoubleTapped += (_, _) => (DataContext as MainViewModel)?.OpenExecutionCommand.Execute(Executions.SelectedItem);
    }
}
public partial class Notices : UserControl { public Notices() => InitializeComponent(); }
public partial class ConnectionForm : UserControl { public ConnectionForm() => InitializeComponent(); }
public partial class ConnectionsPage : UserControl { public ConnectionsPage() => InitializeComponent(); }
public partial class SettingsPage : UserControl { public SettingsPage() => InitializeComponent(); }

public partial class Counters : UserControl
{
    public Counters()
    {
        InitializeComponent();
        // A click on a run-strip cell selects its Script, and shows it even when a filter hides it.
        Strip.PointerPressed += (_, e) =>
        {
            if (e.Source is Control { DataContext: ScriptRow row } && base.DataContext is MainViewModel vm)
            {
                if (vm.ScriptFilter != "All" && vm.ScriptFilter != row.Status.ToString()) vm.ScriptFilter = "All";
                vm.SelectedScript = row;
            }
        };
    }
}

public partial class ScriptList : UserControl
{
    MainViewModel? _vm;

    public ScriptList()
    {
        InitializeComponent();
        List.SelectionChanged += (_, _) =>
        {
            if (_vm != null) _vm.SelectedScripts = List.SelectedItems!.Cast<ScriptRow>().ToList();
        };
        DataContextChanged += (_, _) =>
        {
            if (_vm != null) _vm.PropertyChanged -= OnVm;
            _vm = DataContext as MainViewModel;
            if (_vm != null) _vm.PropertyChanged += OnVm;
        };
        DetachedFromVisualTree += (_, _) => { if (_vm != null) _vm.PropertyChanged -= OnVm; };
    }

    void OnVm(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedScript) && _vm?.SelectedScript is { } s) List.ScrollIntoView(s);
    }
}

public partial class ScriptDetail : UserControl
{
    public ScriptDetail()
    {
        InitializeComponent();
        // Follow new messages while a Script runs.
        MessagesScroll.ScrollChanged += (_, e) => { if (e.ExtentDelta.Y > 0) MessagesScroll.ScrollToEnd(); };
        CopyButton.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard && (base.DataContext as MainViewModel)?.SelectedScript is { } s)
                await clipboard.SetTextAsync(s.Messages);
        };
    }
}

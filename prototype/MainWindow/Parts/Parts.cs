// PROTOTYPE, throwaway. Code-behind for the shared parts.
using Avalonia.Controls;

namespace SqlScriptRunner.Prototype;

public partial class JobList : UserControl { public JobList() => InitializeComponent(); }
public partial class Counters : UserControl { public Counters() => InitializeComponent(); }
public partial class TargetBar : UserControl { public TargetBar() => InitializeComponent(); }
public partial class SetupForm : UserControl { public SetupForm() => InitializeComponent(); }
public partial class ValidationView : UserControl { public ValidationView() => InitializeComponent(); }
public partial class HistoryView : UserControl { public HistoryView() => InitializeComponent(); }
public partial class Notices : UserControl { public Notices() => InitializeComponent(); }

public partial class ScriptList : UserControl
{
    public ScriptList()
    {
        InitializeComponent();
        List.SelectionChanged += (_, _) =>
        {
            if (DataContext is MainViewModel vm) vm.SelectedScripts = List.SelectedItems!.Cast<ScriptRow>().ToList();
        };
    }
}

public partial class ScriptDetail : UserControl
{
    public ScriptDetail()
    {
        InitializeComponent();
        // Follow new messages while a Script runs.
        MessagesScroll.ScrollChanged += (_, e) => { if (e.ExtentDelta.Y > 0) MessagesScroll.ScrollToEnd(); };
    }
}

using Avalonia.Controls;

namespace SqlScriptRunner.App;

public sealed partial class TopBar : UserControl
{
    public TopBar() => InitializeComponent();
}

public sealed partial class JobList : UserControl
{
    public JobList() => InitializeComponent();
}

public sealed partial class TargetBar : UserControl
{
    public TargetBar() => InitializeComponent();
}

public sealed partial class JobsView : UserControl
{
    public JobsView() => InitializeComponent();
}

public sealed partial class ExecutionView : UserControl
{
    // Below this window height the progress band is compact. The minimum window, 1280 x 720, is below it.
    private const double ShortHeight = 760;

    public ExecutionView() => InitializeComponent();

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Band.Classes.Set("compact", (TopLevel.GetTopLevel(this)?.ClientSize.Height ?? e.NewSize.Height) < ShortHeight);
    }
}

public sealed partial class ConnectionsView : UserControl
{
    public ConnectionsView() => InitializeComponent();
}

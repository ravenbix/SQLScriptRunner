// PROTOTYPE, throwaway. Code-behind for the three variants.
using Avalonia.Controls;

namespace SqlScriptRunner.Prototype;

public partial class VariantA : UserControl
{
    // Below this window height the progress band is compact. The minimum window, 1280 x 720, is below it.
    const double ShortHeight = 760;

    public VariantA() => InitializeComponent();

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        ExecCounters.Classes.Set("compact", (TopLevel.GetTopLevel(this)?.ClientSize.Height ?? e.NewSize.Height) < ShortHeight);
    }
}

public partial class VariantB : UserControl { public VariantB() => InitializeComponent(); }
public partial class VariantC : UserControl { public VariantC() => InitializeComponent(); }

using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;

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

public sealed partial class SettingRows : UserControl
{
    public SettingRows() => InitializeComponent();
}

public sealed partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();
}

public sealed partial class JobsView : UserControl
{
    public JobsView() => InitializeComponent();
}

public sealed partial class ExecutionView : UserControl
{
    private JobItem? job;

    public ExecutionView()
    {
        InitializeComponent();
        // The list follows SelectedScript here, not with a binding: a filter that hides the Script clears the list's selection, and a
        // binding would not select it again when the Script shows again.
        DataContextChanged += (_, _) =>
        {
            if (job is not null)
            {
                job.PropertyChanged -= OnJobChanged;
                job.ScriptBar.PropertyChanged -= OnJobChanged;
            }
            job = DataContext as JobItem;
            if (job is not null)
            {
                job.PropertyChanged += OnJobChanged;
                job.ScriptBar.PropertyChanged += OnJobChanged;
            }
            ShowSelection();
        };
        // The Selected Script pane shows the Script selected last; Rerun selected takes them all.
        ScriptsList.SelectionChanged += (_, e) =>
        {
            if (job is null) return;
            job.SelectedScripts = ScriptsList.SelectedItems?.OfType<ScriptItem>().ToList() ?? [];
            if (e.AddedItems.OfType<ScriptItem>().LastOrDefault() is { } script) job.SelectedScript = script;
        };
        // A click on a strip cell selects its Script in the list.
        Strip.PointerPressed += (_, e) =>
        {
            if (job is null || Strip.ItemAt(e.GetPosition(Strip)) is not { } script) return;
            job.SelectScript(script);
            ScriptsList.ScrollIntoView(script);
        };
        // Follow new messages while a Script runs.
        MessagesScroll.ScrollChanged += (_, e) =>
        {
            if (e.ExtentDelta.Y > 0) MessagesScroll.ScrollToEnd();
        };
        CopyButton.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard && job?.SelectedScript is { } script)
                await clipboard.SetTextAsync(script.Messages);
        };
    }

    private void OnJobChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(JobItem.SelectedScript) or nameof(JobItem.ScriptBar.Visible)) ShowSelection();
    }

    // After the list has its new items. A Script that the filter hides leaves the list without a selection. A Script that is already
    // selected keeps the other selected Scripts.
    private void ShowSelection() => Dispatcher.UIThread.Post(() =>
    {
        if (job?.SelectedScript is not { } script || ScriptsList.SelectedItems?.Contains(script) != true) ScriptsList.SelectedItem = job?.SelectedScript;
    });
}

public sealed partial class ValidateView : UserControl
{
    public ValidateView() => InitializeComponent();
}

public sealed partial class ConnectionsView : UserControl
{
    public ConnectionsView() => InitializeComponent();
}

internal static class ThemeBrushes
{
    /// <summary>The brush of the resource key in the control's current theme variant, or null.</summary>
    // The brushes are in theme dictionaries, which FindResource without a theme variant does not search.
    public static Avalonia.Media.IBrush? ThemeBrush(this Control control, string key) =>
        control.TryFindResource(key, control.ActualThemeVariant, out var brush) ? brush as Avalonia.Media.IBrush : null;
}

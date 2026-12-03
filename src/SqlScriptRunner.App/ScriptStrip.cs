using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace SqlScriptRunner.App;

/// <summary>
/// One cell for each Script, in run order, coloured by status, with the Script and its status as the cell's tooltip.
/// Drawn in one pass instead of one control per cell: 500 cell controls block the UI thread for about a second.
/// </summary>
public sealed class ScriptStrip : Control
{
    public static readonly StyledProperty<IReadOnlyList<ScriptItem>?> ItemsProperty =
        AvaloniaProperty.Register<ScriptStrip, IReadOnlyList<ScriptItem>?>(nameof(Items));

    /// <summary>Changes when a Script's status changes, so the strip draws again: for example the Execution on show.</summary>
    public static readonly StyledProperty<object?> VersionProperty = AvaloniaProperty.Register<ScriptStrip, object?>(nameof(Version));

    public static readonly StyledProperty<Size> CellSizeProperty = AvaloniaProperty.Register<ScriptStrip, Size>(nameof(CellSize), new Size(10, 16));

    /// <summary>The space to the right of and below each cell.</summary>
    public static readonly StyledProperty<Size> GapProperty = AvaloniaProperty.Register<ScriptStrip, Size>(nameof(Gap), new Size(2, 3));

    static ScriptStrip()
    {
        AffectsMeasure<ScriptStrip>(ItemsProperty, CellSizeProperty, GapProperty);
        AffectsRender<ScriptStrip>(VersionProperty);
    }

    public ScriptStrip() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    public IReadOnlyList<ScriptItem>? Items { get => GetValue(ItemsProperty); set => SetValue(ItemsProperty, value); }
    public object? Version { get => GetValue(VersionProperty); set => SetValue(VersionProperty, value); }
    public Size CellSize { get => GetValue(CellSizeProperty); set => SetValue(CellSizeProperty, value); }
    public Size Gap { get => GetValue(GapProperty); set => SetValue(GapProperty, value); }

    private Size Pitch => new(CellSize.Width + Gap.Width, CellSize.Height + Gap.Height);

    private int Columns(double width) => Math.Max(1, (int)((width + Gap.Width) / Pitch.Width));

    /// <summary>The Script whose cell is at the point, or null.</summary>
    public ScriptItem? ItemAt(Point point)
    {
        if (Items is not { } items || point.X < 0 || point.Y < 0) return null;
        var (column, row) = ((int)(point.X / Pitch.Width), (int)(point.Y / Pitch.Height));
        var index = row * Columns(Bounds.Width) + column;
        return column < Columns(Bounds.Width) && index < items.Count ? items[index] : null;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = Items?.Count ?? 0;
        if (count == 0) return default;
        var width = double.IsInfinity(availableSize.Width) ? count * Pitch.Width : availableSize.Width;
        var columns = Columns(width);
        return new Size(width, (count + columns - 1) / columns * Pitch.Height);
    }

    public override void Render(DrawingContext context)
    {
        // Transparent, so the pointer finds the strip between cells too.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Items is not { } items) return;
        var columns = Columns(Bounds.Width);
        var radius = CellSize.Width > 6 ? 2 : 1;
        var brushes = new Dictionary<string, IBrush?>();
        for (var i = 0; i < items.Count; i++)
        {
            var key = items[i].StatusKey;
            if (!brushes.TryGetValue(key, out var brush))
                brushes[key] = brush = this.TryFindResource(key + "Sig", ActualThemeVariant, out var value) ? value as IBrush : null;
            var cell = new Rect(new Point(i % columns * Pitch.Width, i / columns * Pitch.Height), CellSize);
            context.DrawRectangle(brush, null, new RoundedRect(cell, radius));
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        ToolTip.SetTip(this, ItemAt(e.GetPosition(this))?.CellTip);
    }
}

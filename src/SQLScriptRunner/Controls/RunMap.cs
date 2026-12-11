using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using SQLScriptRunner.Engine;

namespace SQLScriptRunner.Controls;

/// <summary>The Run map: one cell for each Script, in Script order, in rows.</summary>
public class RunMap : Control
{
    public static readonly StyledProperty<IReadOnlyList<ScriptState>?> StatesProperty =
        AvaloniaProperty.Register<RunMap, IReadOnlyList<ScriptState>?>(nameof(States));

    /// <summary>A change of this value draws the map again: the states can change in place.</summary>
    public static readonly StyledProperty<int> VersionProperty = AvaloniaProperty.Register<RunMap, int>(nameof(Version));

    /// <summary>The path of each Script, for the tooltip.</summary>
    public static readonly StyledProperty<IReadOnlyList<string>?> PathsProperty =
        AvaloniaProperty.Register<RunMap, IReadOnlyList<string>?>(nameof(Paths));

    /// <summary>The index of the selected Script, or -1. Its cell has an outline. A click on a cell sets it.</summary>
    public static readonly StyledProperty<int> SelectedIndexProperty =
        AvaloniaProperty.Register<RunMap, int>(nameof(SelectedIndex), -1, defaultBindingMode: BindingMode.TwoWay);

    private int _tipIndex = -1;

    static RunMap()
    {
        AffectsMeasure<RunMap>(StatesProperty);
        AffectsRender<RunMap>(StatesProperty, VersionProperty, SelectedIndexProperty);
    }

    // The tooltip sits above the pointer: the offsets are from the top left corner of the map.
    public RunMap() => ToolTip.SetPlacement(this, PlacementMode.TopEdgeAlignedLeft);

    public IReadOnlyList<string>? Paths
    {
        get => GetValue(PathsProperty);
        set => SetValue(PathsProperty, value);
    }

    public int SelectedIndex
    {
        get => GetValue(SelectedIndexProperty);
        set => SetValue(SelectedIndexProperty, value);
    }

    public int Version
    {
        get => GetValue(VersionProperty);
        set => SetValue(VersionProperty, value);
    }

    public IReadOnlyList<ScriptState>? States
    {
        get => GetValue(StatesProperty);
        set => SetValue(StatesProperty, value);
    }

    /// <summary>The cell side is 10 px. It gets smaller, to 2 px, to keep the map 90 px high or less.</summary>
    public static (double Side, int Columns) CellLayout(double width, int count)
    {
        var side = 10;
        while (side > 2 && Math.Ceiling(count / Math.Max(1, Math.Floor(width / side))) * side > 90)
            side--;
        return (side, (int)Math.Max(1, Math.Floor(width / side)));
    }

    // The index of the cell at this point, or -1.
    private int CellAt(Point point)
    {
        var count = States?.Count ?? 0;
        var (side, columns) = CellLayout(Bounds.Width, count);
        var column = (int)Math.Floor(point.X / side);
        var index = (int)Math.Floor(point.Y / side) * columns + column;
        return point.X < 0 || point.Y < 0 || column >= columns || index >= count ? -1 : index;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && CellAt(e.GetPosition(this)) is >= 0 and var index)
        {
            SetCurrentValue(SelectedIndexProperty, index);
            e.Handled = true;
        }
    }

    // The tooltip shows at the pointer and moves with it from cell to cell.
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);
        var index = CellAt(point);
        ToolTip.SetHorizontalOffset(this, point.X);
        ToolTip.SetVerticalOffset(this, point.Y - 6);
        if (index == _tipIndex)
            return;
        _tipIndex = index;
        ToolTip.SetTip(this, index >= 0 && Paths is { } paths && index < paths.Count
            ? $"{paths[index]}\n{StateTag.Text(States![index])}"
            : null);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _tipIndex = -1;
        ToolTip.SetTip(this, null);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty)
            InvalidateVisual();
        else if (change.Property == VersionProperty)
            _tipIndex = -1; // the next pointer move gives the tooltip the new state
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = States?.Count ?? 0;
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        var (side, columns) = CellLayout(width, count);
        return new Size(width, Math.Max(side, Math.Ceiling(count / (double)columns) * side));
    }

    public override void Render(DrawingContext context)
    {
        if (States is not { Count: > 0 } states)
            return;

        var (side, columns) = CellLayout(Bounds.Width, states.Count);
        var gap = side > 3 ? 1 : 0.5;
        var radius = side > 5 ? 1.5 : 0;
        var brushes = new IBrush?[Enum.GetValues<ScriptState>().Length];
        for (var i = 0; i < brushes.Length; i++)
            brushes[i] = this.FindResource(ActualThemeVariant, BrushKey((ScriptState)i)) as IBrush;

        for (var i = 0; i < states.Count; i++)
        {
            var cell = new Rect(i % columns * side, i / columns * side, side - gap, side - gap);
            context.DrawRectangle(brushes[(int)states[i]], null, cell, radius, radius);
        }

        if (SelectedIndex >= 0 && SelectedIndex < states.Count)
        {
            // The outline is outside the cell, so that a 2 px cell keeps its colour.
            var i = SelectedIndex;
            var cell = new Rect(i % columns * side - 1, i / columns * side - 1, side - gap + 2, side - gap + 2);
            context.DrawRectangle(null, new Pen(this.FindResource(ActualThemeVariant, "Ink") as IBrush, 1.5), cell, radius, radius);
        }
    }

    private static string BrushKey(ScriptState state) => state switch
    {
        ScriptState.ResolvedManually or ScriptState.Skipped => "Marked",
        _ => state.ToString(),
    };
}

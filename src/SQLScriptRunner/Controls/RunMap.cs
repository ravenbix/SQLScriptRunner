using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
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

    static RunMap()
    {
        AffectsMeasure<RunMap>(StatesProperty);
        AffectsRender<RunMap>(StatesProperty, VersionProperty);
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

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty)
            InvalidateVisual();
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
    }

    private static string BrushKey(ScriptState state) => state switch
    {
        ScriptState.ResolvedManually or ScriptState.Skipped => "Marked",
        _ => state.ToString(),
    };
}

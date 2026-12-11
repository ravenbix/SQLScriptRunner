using System;
using Avalonia;
using Avalonia.Controls;
using SQLScriptRunner.Engine;

namespace SQLScriptRunner.Controls;

/// <summary>The tag of a Script state. Each state has a symbol or a word, never colour only. The styles are in App.axaml.</summary>
public class StateTag : Border
{
    public static readonly StyledProperty<ScriptState> StateProperty =
        AvaloniaProperty.Register<StateTag, ScriptState>(nameof(State));

    private readonly TextBlock _text = new();

    public StateTag()
    {
        Child = _text;
        Show(State);
    }

    public ScriptState State
    {
        get => GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StateProperty)
            Show(State);
    }

    /// <summary>The symbol and the name of the state.</summary>
    public static string Text(ScriptState state) => state switch
    {
        ScriptState.Running => "▶ Running",
        ScriptState.Failed => "✕ Failed",
        ScriptState.Interrupted => "! Interrupted",
        ScriptState.ResolvedManually => "✓ Resolved manually",
        ScriptState.Skipped => "– Skipped",
        _ => state.ToString(),
    };

    private void Show(ScriptState state)
    {
        _text.Text = Text(state);
        foreach (var s in Enum.GetValues<ScriptState>())
            Classes.Set(s.ToString(), s == state);
    }
}

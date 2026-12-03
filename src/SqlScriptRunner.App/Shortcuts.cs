using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Input;

namespace SqlScriptRunner.App;

/// <summary>The keyboard shortcuts: the platform command modifier, and the tooltips that end with the shortcut, so users can find them.</summary>
public static class Shortcuts
{
    /// <summary>Cmd on macOS, Ctrl on Windows and Linux, from Avalonia's hotkey configuration.</summary>
    public static KeyModifiers Modifier => Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;

    /// <summary>The shortcut, written with "Ctrl", as the platform shows it in brackets: "(Cmd+S)" on macOS.</summary>
    public static string Text(string shortcut) => $"({(Modifier == KeyModifiers.Meta ? shortcut.Replace("Ctrl", "Cmd") : shortcut)})";

    /// <summary>The bound tooltip with the shortcut of the converter parameter at its end.</summary>
    public static readonly IValueConverter Tip = new FuncValueConverter<string?, string, string>((tip, shortcut) => $"{tip} {Text(shortcut!)}");
}

// PROTOTYPE, throwaway. Hosts one variant at a time. Debug builds add the floating variant switcher.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace SqlScriptRunner.Prototype;

public sealed class ShellWindow : Window
{
    static readonly (string Key, string Name, Func<Control> Make)[] Variants =
        [("A", "Tabs", () => new VariantA()), ("B", "Execution panel", () => new VariantB()), ("C", "Three panes", () => new VariantC())];

    readonly ContentControl _host = new();
    readonly MainViewModel _vm = new();
    readonly TextBlock _label = new() { Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, MinWidth = 170, TextAlignment = TextAlignment.Center };
    int _index;

    public ShellWindow(string startVariant, string? screenshotFolder)
    {
        Width = 1440;
        Height = 900;
        DataContext = _vm;
        var root = new Grid();
        root.Children.Add(_host);
#if DEBUG
        root.Children.Add(Switcher());
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
#endif
        Content = root;
        ShowVariant(Math.Max(0, Array.FindIndex(Variants, v => v.Key == startVariant)));
        if (screenshotFolder != null) Opened += async (_, _) => await TakeScreenshots(screenshotFolder);
    }

    void ShowVariant(int i)
    {
        _index = (i + Variants.Length) % Variants.Length;
        var v = Variants[_index];
        _host.Content = v.Make();
        _label.Text = $"{v.Key} ({v.Name})";
        Title = $"SQL Script Runner · PROTOTYPE variant {_label.Text}";
    }

    Border Switcher()
    {
        Button Arrow(string text, int step)
        {
            var b = new Button { Content = text, Focusable = false, Foreground = Brushes.White, Background = Brushes.Transparent, FontSize = 16, Padding = new Thickness(10, 2) };
            b.Click += (_, _) => ShowVariant(_index + step);
            return b;
        }
        return new Border
        {
            Background = new SolidColorBrush(Color.Parse("#E6111111")),
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(6, 4),
            Margin = new Thickness(0, 0, 0, 18),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            BoxShadow = BoxShadows.Parse("0 4 16 0 #66000000"),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { Arrow("←", -1), _label, Arrow("→", 1) } },
        };
    }

    void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right) || FocusManager?.GetFocusedElement() is TextBox) return;
        ShowVariant(_index + (e.Key == Key.Left ? -1 : 1));
        e.Handled = true;
    }

    // --screenshots <folder>: render each variant and each dialog to PNG, then exit.
    async Task TakeScreenshots(string folder)
    {
        Directory.CreateDirectory(folder);
        await Task.Delay(1500);
        _vm.ValidateCommand.Execute(null);
        for (var i = 0; i < Variants.Length; i++)
        {
            ShowVariant(i);
            await Task.Delay(1500);
            Save(this, Path.Combine(folder, $"variant-{Variants[i].Key}.png"));
        }
        ShowVariant(0);
        await Task.Delay(500);
        var tabs = this.GetVisualDescendants().OfType<TabControl>().First();
        foreach (var (index, name) in (ValueTuple<int, string>[])[(0, "setup"), (1, "validate"), (3, "history")])
        {
            tabs.SelectedIndex = index;
            await Task.Delay(700);
            Save(this, Path.Combine(folder, $"variant-A-{name}.png"));
        }
        foreach (var (name, make) in Dialogs.All(_vm))
        {
            var d = make();
            d.Show(this);
            await Task.Delay(800);
            Save(d, Path.Combine(folder, $"dialog-{name}.png"));
            d.Close();
        }
        Close();
    }

    static void Save(TopLevel t, string path)
    {
        using var bmp = new RenderTargetBitmap(new PixelSize((int)t.ClientSize.Width, (int)t.ClientSize.Height));
        bmp.Render(t);
        bmp.Save(path);
    }
}

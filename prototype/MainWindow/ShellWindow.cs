// PROTOTYPE, throwaway. App header plus one section: Jobs (a variant), Connections or Settings.
// Debug builds add the floating variant switcher on the Jobs section.
using System.ComponentModel;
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
    readonly Border _switcher;
    Control _variant = null!;
    ConnectionsPage? _connections;
    SettingsPage? _settings;
    int _index;

    public ShellWindow(string startVariant, string? screenshotFolder)
    {
        // Launch at 16:9, at the smallest size where a 50-Script Execution shows every part of the Execution tab.
        // It is also the minimum size; --size below it is raised to it.
        (MinWidth, MinHeight) = (1280, 720);
        (Width, Height) = Program.StartSize ?? (1280, 720);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = Logo.WindowIcon();
        DataContext = _vm;
        var body = new Grid();
        body.Children.Add(_host);
        _switcher = Switcher();
#if DEBUG
        body.Children.Add(_switcher);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
#endif
        var root = new DockPanel();
        var top = new TopBar();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(body);
        Content = root;
        _vm.PropertyChanged += OnVm;
        ShowVariant(Math.Max(0, Array.FindIndex(Variants, v => v.Key == startVariant)));
        if (screenshotFolder != null) Opened += async (_, _) => await TakeScreenshots(screenshotFolder);
    }

    void OnVm(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.Section)) return;
        _host.Content = _vm.Section switch
        {
            "connections" => _connections ??= new ConnectionsPage(),
            "settings" => _settings ??= new SettingsPage(),
            _ => _variant,
        };
        _switcher.IsVisible = _vm.IsJobs;
    }

    void ShowVariant(int i)
    {
        _index = (i + Variants.Length) % Variants.Length;
        var v = Variants[_index];
        _variant = v.Make();
        if (_vm.IsJobs) _host.Content = _variant;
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
        if (!_vm.IsJobs || e.Key is not (Key.Left or Key.Right) || FocusManager?.GetFocusedElement() is TextBox) return;
        ShowVariant(_index + (e.Key == Key.Left ? -1 : 1));
        e.Handled = true;
    }

    // --screenshots <folder>: render each variant, page and dialog to PNG, in light and dark, then exit.
    async Task TakeScreenshots(string folder)
    {
        Directory.CreateDirectory(folder);
        _vm.Settings.Theme = 1;
        await Task.Delay(1500);
        _vm.ValidateCommand.Execute(null);
        for (var i = 0; i < Variants.Length; i++)
        {
            ShowVariant(i);
            await Shot(folder, $"variant-{Variants[i].Key}");
        }
        ShowVariant(0);
        await Task.Delay(500);
        var tabs = this.GetVisualDescendants().OfType<TabControl>().First();
        foreach (var (index, name) in (ValueTuple<int, string>[])[(0, "setup"), (1, "validate"), (3, "history")])
        {
            tabs.SelectedIndex = index;
            await Shot(folder, $"variant-A-{name}");
        }
        tabs.SelectedIndex = 0;
        await Task.Delay(300);
        foreach (var x in this.GetVisualDescendants().OfType<Expander>()) x.IsExpanded = true;
        await Shot(folder, "variant-A-setup-settings");
        _vm.OpenExecutionCommand.Execute(_vm.SelectedJob!.Executions[2]);
        await Shot(folder, "variant-A-past-execution");
        _vm.BackToCurrentCommand.Execute(null);

        _vm.Settings.Theme = 2;
        tabs.SelectedIndex = 2;
        await Shot(folder, "variant-A-dark");
        tabs.SelectedIndex = 0;
        await Shot(folder, "variant-A-setup-dark");
        _vm.Section = "settings";
        await Shot(folder, "page-settings-dark");
        _vm.Settings.Theme = 1;
        await Shot(folder, "page-settings");
        _vm.Section = "connections";
        await Shot(folder, "page-connections");

        // Window sizes: the Execution tab of variant A at each size.
        _vm.Section = "jobs";
        _vm.JobTab = 2;
        ShowVariant(0);
        // The 50-Script Job at 16:9 and 4:3 candidate sizes, to choose the launch and minimum size.
        var (minW, minH) = (MinWidth, MinHeight);
        (MinWidth, MinHeight) = (0, 0);
        _vm.SelectedJob = _vm.Jobs.First(j => j.Name.StartsWith("Weekly"));
        foreach (var (w, h) in (ValueTuple<int, int>[])[(1024, 576), (1152, 648), (1280, 720), (1366, 768), (1600, 900), (1024, 768), (1152, 864), (1280, 960)])
        {
            (Width, Height) = (w, h);
            await Shot(folder, $"size-{w}x{h}");
        }
        // The usual case: no crash warning and no Pass error.
        (Width, Height) = (1280, 720);
        var (crash, error) = (_vm.CrashWarning, _vm.SelectedJob!.LastError);
        (_vm.CrashWarning, _vm.SelectedJob.LastError) = (null, null);
        await Shot(folder, "size-1280x720-no-warnings");
        (_vm.CrashWarning, _vm.SelectedJob.LastError) = (crash, error);
        (MinWidth, MinHeight) = (minW, minH);
        (Width, Height) = (1440, 920);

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

    async Task Shot(string folder, string name)
    {
        await Task.Delay(1200);
        Save(this, Path.Combine(folder, name + ".png"));
    }

    static void Save(TopLevel t, string path)
    {
        using var bmp = new RenderTargetBitmap(new PixelSize((int)t.ClientSize.Width, (int)t.ClientSize.Height));
        bmp.Render(t);
        bmp.Save(path);
    }
}

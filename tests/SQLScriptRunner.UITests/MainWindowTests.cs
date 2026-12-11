using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SQLScriptRunner.ViewModels;
using SQLScriptRunner.Views;
using Xunit;

namespace SQLScriptRunner.UITests;

public class MainWindowTests
{
    internal static MainWindow OpenShell()
    {
        var window = new MainWindow { DataContext = new MainViewModel() };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static Point CentreOf(Control control, Window window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    [AvaloniaFact]
    public void The_top_bar_shows_the_name_and_the_three_views()
    {
        var window = OpenShell();

        var topBar = window.FindControl<Control>("TopBar")!;
        var texts = topBar.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        var views = topBar.GetVisualDescendants().OfType<RadioButton>().Select(b => b.Content).ToList();

        Assert.Contains("SQL Script Runner", texts);
        Assert.Equal(["Jobs", "Connections", "Settings"], views);
    }

    [AvaloniaFact]
    public void The_Settings_view_has_no_left_list_and_no_band()
    {
        var window = OpenShell();
        Assert.True(window.FindControl<Control>("LeftList")!.IsEffectivelyVisible);
        Assert.True(window.FindControl<Control>("Band")!.IsEffectivelyVisible);

        window.FindControl<RadioButton>("SettingsTab")!.IsChecked = true;

        Assert.False(window.FindControl<Control>("LeftList")!.IsEffectivelyVisible);
        Assert.False(window.FindControl<Control>("Grip")!.IsEffectivelyVisible);
        Assert.False(window.FindControl<Control>("Band")!.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void The_band_shows_WARNING_for_a_Job_with_Display_warning()
    {
        var window = OpenShell();
        var band = window.FindControl<Border>("Band")!;
        Assert.DoesNotContain("warn", band.Classes);

        var viewModel = (MainViewModel)window.DataContext!;
        viewModel.SelectedJob = viewModel.Jobs.First(j => j.DisplayWarning);
        Dispatcher.UIThread.RunJobs();

        Assert.Contains("warn", band.Classes);
        Assert.Contains(band.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "WARNING" && t.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void The_arrow_keys_on_the_grip_change_the_width_of_the_left_list_from_160_to_520()
    {
        var window = OpenShell();
        var leftList = window.FindControl<Control>("LeftList")!;
        var grip = window.FindControl<GridSplitter>("Grip")!;
        Assert.Equal(248, leftList.Bounds.Width);

        Assert.True(grip.Focus(NavigationMethod.Tab));
        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(264, leftList.Bounds.Width);

        for (var i = 0; i < 40; i++)
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(520, leftList.Bounds.Width);

        for (var i = 0; i < 40; i++)
            window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(160, leftList.Bounds.Width);
    }

    [AvaloniaFact]
    public void A_drag_of_the_grip_stops_at_520()
    {
        var window = OpenShell();
        var leftList = window.FindControl<Control>("LeftList")!;
        var from = CentreOf(window.FindControl<Control>("Grip")!, window);

        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from.WithX(900));
        window.MouseUp(from.WithX(900), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(520, leftList.Bounds.Width);
    }

    [AvaloniaFact]
    public async Task The_tooltip_shows_on_a_disabled_command_after_the_delay_of_400_ms()
    {
        var window = OpenShell();
        var run = window.FindControl<Button>("RunCommand")!;
        Assert.False(run.IsEffectivelyEnabled);
        Assert.Equal(400, ToolTip.GetShowDelay(run));

        window.MouseMove(CentreOf(run, window));
        Assert.False(ToolTip.GetIsOpen(run));
        await Task.Delay(700);

        Assert.True(ToolTip.GetIsOpen(run));
    }

    [AvaloniaFact]
    public async Task The_tooltip_shows_on_keyboard_focus_after_the_delay()
    {
        var window = OpenShell();
        var stop = window.FindControl<Button>("StopCommand")!;

        stop.Focus(NavigationMethod.Tab);
        Assert.False(ToolTip.GetIsOpen(stop));
        await Task.Delay(700);
        Assert.True(ToolTip.GetIsOpen(stop));
        // At the command, not at the pointer: the pointer can be anywhere.
        Assert.Equal(PlacementMode.Bottom, ToolTip.GetPlacement(stop));

        window.FindControl<Button>("ForceStopCommand")!.Focus(NavigationMethod.Tab);
        Assert.False(ToolTip.GetIsOpen(stop));
    }

    [AvaloniaFact]
    public void Keyboard_focus_shows_an_outline()
    {
        var window = OpenShell();
        var stop = window.FindControl<Button>("StopCommand")!;
        var adorners = AdornerLayer.GetAdornerLayer(stop)!;
        Assert.Empty(adorners.Children);

        stop.Focus(NavigationMethod.Tab);
        Dispatcher.UIThread.RunJobs();

        Assert.NotEmpty(adorners.Children);
    }

    [AvaloniaFact]
    public void Force_stop_keeps_its_red_on_hover()
    {
        var window = OpenShell();
        var forceStop = window.FindControl<Button>("ForceStopCommand")!;

        window.MouseMove(CentreOf(forceStop, window));
        Dispatcher.UIThread.RunJobs();

        Assert.True(forceStop.IsPointerOver);
        var background = forceStop.GetVisualDescendants().OfType<ContentPresenter>().First().Background;
        Assert.Equal(Color.Parse("#ad2020"), Assert.IsAssignableFrom<ISolidColorBrush>(background).Color);
    }

    [AvaloniaFact]
    public void A_dialog_shows_with_a_blurred_backdrop()
    {
        var window = OpenShell();
        var backdrop = window.FindControl<Border>("DialogBackdrop")!;
        var forceStop = window.FindControl<Button>("ForceStopCommand")!;
        Assert.False(backdrop.IsEffectivelyVisible);

        var at = CentreOf(forceStop, window);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.True(backdrop.IsEffectivelyVisible);
        Assert.True(window.FindControl<Control>("Dialog")!.IsEffectivelyVisible);
        Assert.Equal(6, Assert.IsAssignableFrom<IBlurEffect>(backdrop.BackdropEffect).Radius);
        Assert.False(forceStop.IsEffectivelyEnabled);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.False(backdrop.IsEffectivelyVisible);
        Assert.True(forceStop.IsEffectivelyEnabled);
    }

    [AvaloniaTheory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task The_spinner_does_not_turn_when_the_OS_asks_for_reduced_motion(bool reducedMotion, bool turns)
    {
        var window = OpenShell();
        window.Classes.Set("reduced-motion", reducedMotion);
        var spinner = window.FindControl<Arc>("Spinner")!;
        Assert.True(spinner.IsEffectivelyVisible);

        // Task.Delay gives the UI thread back, so that the dispatcher timers of the animation clock fire.
        var transforms = new HashSet<Matrix>();
        for (var i = 0; i < 5; i++)
        {
            await Task.Delay(30);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            transforms.Add(spinner.RenderTransform?.Value ?? Matrix.Identity);
        }

        Assert.Equal(turns, transforms.Count > 1);
    }

    [AvaloniaTheory]
    [InlineData("Light", "WindowGround", "#e8ebf2")]
    [InlineData("Dark", "WindowGround", "#14161b")]
    [InlineData("Light", "Card", "#ffffff")]
    [InlineData("Dark", "Card", "#20232b")]
    [InlineData("Light", "Ink", "#1b2030")]
    [InlineData("Dark", "Ink", "#f1f3f8")]
    [InlineData("Light", "Quiet", "#626b7e")]
    [InlineData("Dark", "Quiet", "#9da6b8")]
    [InlineData("Light", "Pending", "#aab2c2")]
    [InlineData("Dark", "Pending", "#4a5162")]
    [InlineData("Light", "Accent", "#2a62f0")]
    [InlineData("Dark", "Running", "#2a62f0")]
    [InlineData("Light", "Succeeded", "#1f7a4d")]
    [InlineData("Dark", "Failed", "#c62828")]
    [InlineData("Light", "Interrupted", "#b45309")]
    [InlineData("Dark", "Marked", "#5a6672")]
    [InlineData("Light", "TopBar", "#15171c")]
    [InlineData("Dark", "TopBar", "#15171c")]
    public void The_themes_use_the_reference_values(string theme, string key, string colour)
    {
        var window = OpenShell();
        window.RequestedThemeVariant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;

        var brush = Assert.IsAssignableFrom<ISolidColorBrush>(window.FindResource(window.ActualThemeVariant, key));

        Assert.Equal(Color.Parse(colour), brush.Color);
    }

    [AvaloniaFact]
    public void The_theme_follows_the_OS_at_the_start_and_the_window_uses_the_theme()
    {
        var window = OpenShell();
        Assert.Equal(ThemeVariant.Default, Application.Current!.RequestedThemeVariant);

        window.RequestedThemeVariant = ThemeVariant.Dark;
        Assert.Equal(Color.Parse("#14161b"), Assert.IsAssignableFrom<ISolidColorBrush>(window.Background).Color);
        window.RequestedThemeVariant = ThemeVariant.Light;
        Assert.Equal(Color.Parse("#e8ebf2"), Assert.IsAssignableFrom<ISolidColorBrush>(window.Background).Color);
        Assert.Equal(13, window.FontSize);
    }
}

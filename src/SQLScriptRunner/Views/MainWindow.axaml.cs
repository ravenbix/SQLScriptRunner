using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;

namespace SQLScriptRunner.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Classes.Set("reduced-motion", ReducedMotion.OsAsks());

        // The app state file will hold the selection (section 5.7 of the spec).
        ThemeSelector.SelectionChanged += (_, _) => Application.Current!.RequestedThemeVariant = ThemeSelector.SelectedIndex switch
        {
            1 => ThemeVariant.Light,
            2 => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };

        // Avalonia opens a tooltip for the pointer only. Open it for keyboard focus also, after the same delay.
        var focusTip = new DispatcherTimer();
        Control? focused = null;
        focusTip.Tick += (_, _) =>
        {
            focusTip.Stop();
            if (focused is not { IsFocused: true })
                return;
            // The default place is at the pointer, and the pointer can be anywhere. Show the tooltip at the control.
            if (ToolTip.GetPlacement(focused) == PlacementMode.Pointer)
                ToolTip.SetPlacement(focused, PlacementMode.Bottom);
            ToolTip.SetIsOpen(focused, true);
        };
        AddHandler(GotFocusEvent, (_, e) =>
        {
            focusTip.Stop();
            if (e.Source is Control control && ToolTip.GetTip(control) is not null
                && e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional)
            {
                focused = control;
                focusTip.Interval = TimeSpan.FromMilliseconds(ToolTip.GetShowDelay(control));
                focusTip.Start();
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(LostFocusEvent, (_, e) =>
        {
            if (e.Source == focused && focused is not null)
                ToolTip.SetIsOpen(focused, false);
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        DialogBackdrop.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && DialogBackdrop.IsVisible)
                DialogCancel.Focus();
        };
    }
}

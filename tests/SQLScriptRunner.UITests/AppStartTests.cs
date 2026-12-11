using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SQLScriptRunner.Engine;
using SQLScriptRunner.ViewModels;
using SQLScriptRunner.Views;
using Xunit;

namespace SQLScriptRunner.UITests;

public sealed class AppStartTests : IDisposable
{
    private const string LockHeld =
        "This Workspace is open in a different SQL Script Runner window. Close it there, then try again.";

    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static void Click(Window window, string name)
    {
        var control = window.FindControl<Control>(name)!;
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void ClickDialogButton(Window window, string text)
    {
        var button = DialogButtons(window).Single(b => Equals(b.Content, text));
        var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static Button[] DialogButtons(Window window) =>
        [.. window.FindControl<Control>("Dialog")!.GetVisualDescendants().OfType<Button>()];

    private static string[] DialogTexts(Window window) =>
        [.. window.FindControl<Control>("Dialog")!.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "")];

    private static bool Shows(Window window, string name) => window.FindControl<Control>(name)!.IsEffectivelyVisible;

    private static bool IsOnTheStartScreen(Window window) => Shows(window, "StartScreen") && !Shows(window, "Body");

    private string NewWorkspaceFile(string name = "releases.ssrw")
    {
        Workspace.Create(_folder.PathOf(name)).Dispose();
        return _folder.PathOf(name);
    }

    [AvaloniaFact]
    public void First_start_then_New_Workspace_then_a_restart_with_the_last_Workspace()
    {
        var path = _folder.PathOf("releases.ssrw");

        // First start: the top bar with the logo and no views, and one centred card with the two commands.
        var window = _folder.Start(picked: path);
        Assert.True(IsOnTheStartScreen(window));
        var topBar = window.FindControl<Control>("TopBar")!;
        Assert.True(topBar.IsEffectivelyVisible);
        Assert.Contains(topBar.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "SQL Script Runner" && t.IsEffectivelyVisible);
        Assert.DoesNotContain(topBar.GetVisualDescendants().OfType<RadioButton>(), b => b.IsEffectivelyVisible);
        var card = window.FindControl<Control>("StartScreen")!;
        Assert.Equal(
            ["Open a Workspace", "New Workspace"],
            card.GetVisualDescendants().OfType<Button>().Select(b => b.Content));
        var centre = card.TranslatePoint(new Point(card.Bounds.Width / 2, card.Bounds.Height / 2), window)!.Value;
        Assert.Equal(window.ClientSize.Width / 2, centre.X, 1.0);

        // New Workspace: the views show, and the top bar has the file name in the monospace face.
        Click(window, "NewWorkspaceCommand");
        Assert.True(File.Exists(path));
        Assert.True(Shows(window, "Body"));
        Assert.False(Shows(window, "StartScreen"));
        Assert.Equal(3, topBar.GetVisualDescendants().OfType<RadioButton>().Count(b => b.IsEffectivelyVisible));
        var fileName = window.FindControl<TextBlock>("WorkspaceFileName")!;
        Assert.Equal("releases.ssrw", fileName.Text);
        Assert.Contains("Mono", fileName.FontFamily.Name);
        using (var state = JsonDocument.Parse(File.ReadAllText(_folder.AppStatePath)))
            Assert.Equal(path, state.RootElement.GetProperty("LastWorkspacePath").GetString());

        // Restart: the last Workspace opens.
        window.Close();
        var restarted = _folder.Start();
        Assert.True(Shows(restarted, "Body"));
        Assert.Equal("releases.ssrw", restarted.FindControl<TextBlock>("WorkspaceFileName")!.Text);
    }

    [AvaloniaFact]
    public void A_path_argument_wins_over_the_last_Workspace()
    {
        _folder.Start(NewWorkspaceFile("last.ssrw")).Close();

        var window = _folder.Start(NewWorkspaceFile("argument.ssrw"));

        Assert.Equal("argument.ssrw", window.FindControl<TextBlock>("WorkspaceFileName")!.Text);
    }

    [AvaloniaFact]
    public void The_start_screen_shows_with_no_message_when_the_last_Workspace_is_gone_or_its_lock_is_held()
    {
        var path = NewWorkspaceFile();
        _folder.Start(path).Close();

        using (Workspace.Open(path))
        {
            var locked = _folder.Start();
            Assert.True(IsOnTheStartScreen(locked));
            Assert.False(Shows(locked, "DialogBackdrop"));
        }

        File.Delete(path);
        var gone = _folder.Start();
        Assert.True(IsOnTheStartScreen(gone));
        Assert.False(Shows(gone, "DialogBackdrop"));
    }

    [AvaloniaFact]
    public void Open_a_Workspace_opens_the_file_of_the_file_picker()
    {
        var window = _folder.Start(picked: NewWorkspaceFile());

        Click(window, "OpenWorkspaceCommand");

        Assert.True(Shows(window, "Body"));
        Assert.Equal("releases.ssrw", window.FindControl<TextBlock>("WorkspaceFileName")!.Text);
    }

    [AvaloniaFact]
    public void A_cancel_of_the_file_picker_changes_nothing()
    {
        var window = _folder.Start(picked: null);

        Click(window, "NewWorkspaceCommand");

        Assert.True(IsOnTheStartScreen(window));
        Assert.False(Shows(window, "DialogBackdrop"));
    }

    [AvaloniaTheory]
    [InlineData("")]
    [InlineData("{ this is not JSON")]
    [InlineData("""{ "LeftListWidth": "wide" }""")]
    public void A_missing_or_damaged_app_state_file_gives_the_defaults_and_no_error(string content)
    {
        if (content.Length > 0)
            File.WriteAllText(_folder.AppStatePath, content);

        var window = _folder.Start();
        Assert.True(IsOnTheStartScreen(window));
        Assert.False(Shows(window, "DialogBackdrop"));

        Click(window, "NewWorkspaceCommand"); // the picker gives no file
        Assert.Equal(248, ((MainViewModel)window.DataContext!).State.LeftListWidth);
    }

    [AvaloniaFact]
    public void The_width_of_the_left_list_is_the_stored_value_after_a_restart()
    {
        var path = NewWorkspaceFile();
        var window = _folder.Start(path);
        Assert.Equal(248, window.FindControl<Control>("LeftList")!.Bounds.Width);

        window.FindControl<GridSplitter>("Grip")!.Focus(NavigationMethod.Tab);
        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        window.Close();

        using (var state = JsonDocument.Parse(File.ReadAllText(_folder.AppStatePath)))
            Assert.Equal(280, state.RootElement.GetProperty("LeftListWidth").GetDouble());
        Assert.Equal(280, _folder.Start().FindControl<Control>("LeftList")!.Bounds.Width);
    }

    [AvaloniaFact]
    public void A_stored_width_out_of_range_stays_in_160_to_520()
    {
        File.WriteAllText(_folder.AppStatePath, """{ "LeftListWidth": -5 }""");

        var window = _folder.Start(NewWorkspaceFile());

        Assert.Equal(160, window.FindControl<Control>("LeftList")!.Bounds.Width);
    }

    [AvaloniaFact]
    public void Lock_held_shows_the_message_with_Retry_and_Cancel()
    {
        var path = NewWorkspaceFile();
        var window = _folder.Start(picked: path);

        using (Workspace.Open(path))
        {
            Click(window, "OpenWorkspaceCommand");
            Assert.Contains(LockHeld, DialogTexts(window));
            Assert.Equal(["Retry", "Cancel"], DialogButtons(window).Select(b => b.Content));

            ClickDialogButton(window, "Retry");
            Assert.Contains(LockHeld, DialogTexts(window));
            Assert.True(IsOnTheStartScreen(window));
        }

        ClickDialogButton(window, "Retry");
        Assert.False(Shows(window, "DialogBackdrop"));
        Assert.True(Shows(window, "Body"));
    }

    [AvaloniaFact]
    public void Cancel_of_the_lock_held_message_goes_back_to_the_start_screen()
    {
        var path = NewWorkspaceFile();
        using var other = Workspace.Open(path);
        var window = _folder.Start(path);
        Assert.Contains(LockHeld, DialogTexts(window));

        ClickDialogButton(window, "Cancel");

        Assert.False(Shows(window, "DialogBackdrop"));
        Assert.True(IsOnTheStartScreen(window));
    }

    private static readonly string[] NextVersion =
        [.. WorkspaceSchema.Migrations, "ALTER TABLE job ADD COLUMN added_in_the_next_version TEXT"];

    // 2026-12-11 14:30:15 local time.
    private sealed class FixedTime : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => new(2026, 12, 11, 14, 30, 15, TimeSpan.Zero);
    }

    private static Workspace OpenWithTheNextVersion(string path) => Workspace.Open(path, NextVersion, new FixedTime());

    private void AssertRefused(Window window, string expectedInTheMessage)
    {
        Assert.True(Shows(window, "DialogBackdrop"));
        Assert.Contains(DialogTexts(window), t => t.Contains(expectedInTheMessage, StringComparison.Ordinal));
        Assert.Equal(["Close"], DialogButtons(window).Select(b => b.Content));

        ClickDialogButton(window, "Close");
        Assert.True(IsOnTheStartScreen(window));
        Assert.False(File.Exists(_folder.AppStatePath));
    }

    [AvaloniaFact]
    public void A_newer_schema_version_shows_an_error_and_the_Workspace_does_not_open()
    {
        var path = NewWorkspaceFile();
        OpenWithTheNextVersion(path).Dispose();

        AssertRefused(_folder.Start(path), "is from a newer version of SQL Script Runner");
    }

    [AvaloniaFact]
    public void A_backup_failure_shows_an_error_and_the_Workspace_does_not_open()
    {
        var path = NewWorkspaceFile();
        // VACUUM INTO fails when its target file has content.
        File.WriteAllText(_folder.PathOf("releases.backup-v1-20261211-143015.ssrw"), "in the way");

        AssertRefused(_folder.Start(path, open: OpenWithTheNextVersion), "The Upgrade backup");
    }

    [AvaloniaFact]
    public void A_lock_file_that_cannot_be_created_shows_the_OS_error_and_the_Workspace_does_not_open()
    {
        var path = NewWorkspaceFile();
        Directory.CreateDirectory(path + ".lock");
        var osError = Assert.Throws<UnauthorizedAccessException>(() => Workspace.Open(path)).Message;

        AssertRefused(_folder.Start(path), osError);
    }

    [AvaloniaFact]
    public void A_successful_upgrade_shows_one_notice_with_the_path_of_the_Upgrade_backup()
    {
        var window = _folder.Start(NewWorkspaceFile(), open: OpenWithTheNextVersion);

        var backupPath = _folder.PathOf("releases.backup-v1-20261211-143015.ssrw");
        Assert.True(File.Exists(backupPath));
        Assert.Contains(DialogTexts(window), t => t.Contains(backupPath, StringComparison.Ordinal));

        ClickDialogButton(window, "Close");
        Assert.False(Shows(window, "DialogBackdrop"));
        Assert.True(Shows(window, "Body"));
    }

    // The shared dialog host and its four keyboard rules.
    [AvaloniaFact]
    public async Task The_dialog_host_takes_the_focus_keeps_Tab_inside_closes_on_Escape_and_gives_the_focus_back()
    {
        var window = await _folder.OpenActiveRunAsync(); // Force stop asks first
        var opener = window.FindControl<Button>("ForceStopCommand")!;
        opener.Focus(NavigationMethod.Tab);
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Shows(window, "DialogBackdrop"));

        Button Focused() => Assert.IsType<Button>(window.FocusManager!.GetFocusedElement());
        void Tab(RawInputModifiers modifiers)
        {
            window.KeyPressQwerty(PhysicalKey.Tab, modifiers);
            Dispatcher.UIThread.RunJobs();
        }

        // 1. Focus moves into the dialog.
        Assert.Equal("Cancel", Focused().Content);
        // 2. Tab and Shift+Tab stay inside it.
        Tab(RawInputModifiers.None);
        Assert.Equal("Force stop", Focused().Content);
        Assert.NotSame(opener, Focused());
        Tab(RawInputModifiers.None);
        Assert.Equal("Cancel", Focused().Content);
        Tab(RawInputModifiers.Shift);
        Assert.Equal("Force stop", Focused().Content);
        Assert.NotSame(opener, Focused());
        // 3. Escape closes it as Cancel.
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.False(Shows(window, "DialogBackdrop"));
        Assert.Null(((MainViewModel)window.DataContext!).Dialog);
        // 4. Focus returns to the command that opened it.
        Assert.Same(opener, Focused());
    }

    [AvaloniaFact]
    public void Enter_and_Space_select_a_top_bar_entry()
    {
        var window = _folder.OpenShell();
        var connections = window.FindControl<RadioButton>("ConnectionsTab")!;
        var settings = window.FindControl<RadioButton>("SettingsTab")!;

        connections.Focus(NavigationMethod.Tab);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.True(connections.IsChecked);

        settings.Focus(NavigationMethod.Tab);
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Assert.True(settings.IsChecked);
    }

    [AvaloniaFact]
    public void The_main_window_has_a_minimum_size()
    {
        var window = _folder.Start();

        Assert.Equal(960, window.MinWidth);
        Assert.Equal(600, window.MinHeight);
    }

    // Owner decision E: the focus of the Fluent2 TextBox and ComboBox must show clearly in the two themes.
    [AvaloniaTheory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Keyboard_focus_on_a_TextBox_and_a_ComboBox_shows_in_the_accent_colour(string theme)
    {
        var window = _folder.OpenShell();
        window.RequestedThemeVariant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        window.FindControl<RadioButton>("ConnectionsTab")!.IsChecked = true;
        ((MainViewModel)window.DataContext!).Connections!.NewCommand.Execute(null); // the form shows
        Dispatcher.UIThread.RunJobs();

        foreach (var control in new Control[]
        {
            window.GetVisualDescendants().OfType<TextBox>().First(c => c.IsEffectivelyVisible),
            window.GetVisualDescendants().OfType<ComboBox>().First(c => c.IsEffectivelyVisible),
        })
        {
            window.FindControl<Control>("Grip")!.Focus(NavigationMethod.Tab);
            var before = BluePixels(window, control);
            control.Focus(NavigationMethod.Tab);
            var after = BluePixels(window, control);

            // More than the full width of the control, so a small mark is not sufficient.
            Assert.True(after - before > control.Bounds.Width, $"{control.GetType().Name}: {before} to {after} accent pixels");
        }
    }

    private static int BluePixels(Window window, Control control)
    {
        Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame()!;
        using var pixels = frame.Lock();
        var red = pixels.Format == PixelFormat.Rgba8888 ? 0 : 2; // if not, BGRA
        var row = new byte[pixels.RowBytes];
        var bounds = new Rect(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        var count = 0;
        for (var y = (int)bounds.Top; y < (int)bounds.Bottom; y++)
        {
            Marshal.Copy(pixels.Address + y * pixels.RowBytes, row, 0, row.Length);
            for (var x = (int)bounds.Left; x < (int)bounds.Right; x++)
            {
                int r = row[x * 4 + red], g = row[x * 4 + 1], b = row[x * 4 + 2 - red];
                if (b > r + 60 && b > g + 30)
                    count++;
            }
        }

        return count;
    }
}

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SQLScriptRunner.Engine;
using Xunit;

namespace SQLScriptRunner.UITests;

public sealed class StorageWarningTests : IDisposable
{
    private const string DoNotWarnAgain = "Do not warn again for this file";

    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static StorageProbeResult Network(string path) => new(StorageKind.Network, "The file system type is cifs.");

    private static Button[] DialogButtons(Window window) =>
        [.. window.FindControl<Control>("Dialog")!.GetVisualDescendants().OfType<Button>()];

    private static string DialogText(Window window) => string.Join(
        "\n", window.FindControl<Control>("Dialog")!.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    private static void ClickDialogButton(Window window, string text)
    {
        var button = DialogButtons(window).Single(b => Equals(b.Content, text));
        var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static bool Shows(Window window, string name) => window.FindControl<Control>(name)!.IsEffectivelyVisible;

    private string NewWorkspaceFile(string name = "releases.ssrw")
    {
        Workspace.Create(_folder.PathOf(name)).Dispose();
        return _folder.PathOf(name);
    }

    [AvaloniaTheory]
    [InlineData(StorageKind.Network, "network storage")]
    [InlineData(StorageKind.Synced, "synced storage")]
    public void A_Workspace_on_network_or_synced_storage_opens_and_shows_the_warning(StorageKind kind, string storage)
    {
        var window = _folder.Start(NewWorkspaceFile(), probe: _ => new(kind, "The reason of the probe."));

        // The Workspace is open: the warning does not block.
        Assert.True(Shows(window, "Body"));
        Assert.Equal("releases.ssrw", window.FindControl<TextBlock>("WorkspaceFileName")!.Text);
        Assert.True(Shows(window, "DialogBackdrop"));
        Assert.Contains(storage, DialogText(window), StringComparison.Ordinal);
        Assert.Contains("The reason of the probe.", DialogText(window), StringComparison.Ordinal);
        Assert.Equal([DoNotWarnAgain, "Close"], DialogButtons(window).Select(b => b.Content));

        ClickDialogButton(window, "Close");
        Assert.False(Shows(window, "DialogBackdrop"));
        Assert.True(Shows(window, "Body"));
    }

    [AvaloniaTheory]
    [InlineData(StorageKind.Local)]
    [InlineData(StorageKind.Unknown)]
    public void Local_storage_or_a_probe_error_shows_no_warning(StorageKind kind)
    {
        var window = _folder.Start(NewWorkspaceFile(), probe: _ => new(kind, "The reason of the probe."));

        Assert.True(Shows(window, "Body"));
        Assert.False(Shows(window, "DialogBackdrop"));
    }

    [AvaloniaFact]
    public void Close_of_the_warning_shows_it_again_at_the_next_open()
    {
        var path = NewWorkspaceFile();
        var window = _folder.Start(path, probe: Network);
        ClickDialogButton(window, "Close");
        window.Close();

        Assert.True(Shows(_folder.Start(probe: Network), "DialogBackdrop"));
    }

    [AvaloniaFact]
    public void Do_not_warn_again_puts_the_file_in_the_app_state_file_and_the_warning_does_not_show_again_for_it()
    {
        var path = NewWorkspaceFile();
        var other = NewWorkspaceFile("other.ssrw");
        var window = _folder.Start(path, probe: Network);

        ClickDialogButton(window, DoNotWarnAgain);

        Assert.False(Shows(window, "DialogBackdrop"));
        using (var state = JsonDocument.Parse(File.ReadAllText(_folder.AppStatePath)))
        {
            Assert.Equal(
                [path],
                state.RootElement.GetProperty("NoStorageWarningPaths").EnumerateArray().Select(e => e.GetString()));
        }

        window.Close();
        var restarted = _folder.Start(probe: Network);
        Assert.True(Shows(restarted, "Body"));
        Assert.False(Shows(restarted, "DialogBackdrop"));
        restarted.Close();

        // The list is for each file.
        Assert.True(Shows(_folder.Start(other, probe: Network), "DialogBackdrop"));
    }

    [AvaloniaFact]
    public void A_null_list_in_the_app_state_file_gives_the_warning_and_no_error()
    {
        File.WriteAllText(_folder.AppStatePath, """{ "NoStorageWarningPaths": null }""");

        var window = _folder.Start(NewWorkspaceFile(), probe: Network);

        ClickDialogButton(window, DoNotWarnAgain);
        Assert.False(Shows(window, "DialogBackdrop"));
    }

    [AvaloniaFact]
    public void The_warning_shows_after_the_notice_of_the_Upgrade_backup()
    {
        string[] nextVersion = [.. WorkspaceSchema.Migrations, "ALTER TABLE job ADD COLUMN added_in_the_next_version TEXT"];
        var window = _folder.Start(
            NewWorkspaceFile(), open: p => Workspace.Open(p, nextVersion, TimeProvider.System), probe: Network);
        Assert.Contains("Upgrade backup", DialogText(window), StringComparison.Ordinal);

        ClickDialogButton(window, "Close");

        Assert.Contains("network storage", DialogText(window), StringComparison.Ordinal);
        Assert.Equal([DoNotWarnAgain, "Close"], DialogButtons(window).Select(b => b.Content));
    }
}

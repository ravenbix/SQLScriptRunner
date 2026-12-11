using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SQLScriptRunner.Engine;
using SQLScriptRunner.ViewModels;
using SQLScriptRunner.Views;
using Xunit;

namespace SQLScriptRunner.UITests;

public sealed class ConnectionsViewTests : IDisposable
{
    private static readonly Connection SalesUat = new(
        0, "Sales UAT", "sql-uat-02.corp.example", "SalesDb_UAT", AuthMode.Sql, "deploy_uat", false, null, false);

    private static readonly Connection Production = new(
        0, "Production", "sql-prod-01.corp.example", "SalesDb", AuthMode.Entra, null, true, 8, true);

    private readonly TestFolder _folder = new();

    private string WorkspacePath => _folder.PathOf("releases.ssrw");

    public void Dispose() => _folder.Dispose();

    /// <summary>App start in the Connections view. The first call makes the Workspace with <paramref name="connections"/>.</summary>
    private MainWindow Open(params Connection[] connections)
    {
        if (!File.Exists(WorkspacePath))
        {
            using var workspace = Workspace.Create(WorkspacePath);
            foreach (var connection in connections)
                workspace.SaveConnection(connection);
        }

        var window = _folder.Start(WorkspacePath);
        window.FindControl<RadioButton>("ConnectionsTab")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    // The form is in its own view, so FindControl of the window does not see its names.
    private static T Find<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Click(Window window, string name)
    {
        var control = Find<Control>(window, name);
        Assert.True(control.IsEffectivelyVisible && control.IsEffectivelyEnabled, $"{name} is not available");
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void ClickDialogButton(Window window, string text)
    {
        var button = window.FindControl<Control>("Dialog")!.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, text));
        var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Replaces the text of a field with keyboard input.</summary>
    private static void Type(Window window, string name, string text)
    {
        // Database is an editable combo box: its text field is a part of it.
        var named = Find<Control>(window, name);
        var field = named as TextBox ?? named.GetVisualDescendants().OfType<TextBox>().Single();
        Assert.True(field.Focus());
        field.SelectAll();
        if (text.Length == 0)
            window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        else
            window.KeyTextInput(text);
        Dispatcher.UIThread.RunJobs();
    }

    private static string[] VisibleTexts(Control control) =>
        [.. control.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "")];

    /// <summary>One entry for each row of the left list: the name, "!" for the warning triangle, and the database.</summary>
    private static string[] Rows(Window window) =>
    [
        .. window.FindControl<ListBox>("ConnectionList")!.GetVisualDescendants().OfType<ListBoxItem>().Select(row =>
            string.Join("|", VisibleTexts(row).Take(1)
                .Concat(row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Where(p => p.IsEffectivelyVisible).Select(_ => "!"))
                .Concat(VisibleTexts(row).Skip(1)))),
    ];

    private static string[] Labels(Window window) =>
    [
        .. Find<Control>(window, "ConnectionForm").GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.Classes.Contains("label") && t.IsEffectivelyVisible).Select(t => t.Text ?? ""),
    ];

    private static ConnectionsViewModel ViewModelOf(Window window) => ((MainViewModel)window.DataContext!).Connections!;

    [AvaloniaFact]
    public void The_user_creates_a_Connection_and_it_is_there_after_a_reopen()
    {
        var window = Open();
        Assert.Empty(Rows(window));
        Assert.False(Find<Control>(window, "ConnectionForm").IsEffectivelyVisible);

        Click(window, "NewConnectionCommand");
        Type(window, "ConnectionName", "Sales UAT");
        Type(window, "ConnectionServer", "sql-uat-02.corp.example");
        Type(window, "ConnectionLogin", "deploy_uat");
        Type(window, "ConnectionDatabase", "SalesDb_UAT");
        Click(window, "SaveCommand");

        Assert.Equal(["Sales UAT|SalesDb_UAT"], Rows(window));
        window.Close();

        var reopened = Open();
        Assert.Equal(["Sales UAT|SalesDb_UAT"], Rows(reopened));
        Assert.Equal("Sales UAT", Find<TextBox>(reopened, "ConnectionName").Text);
        Assert.Equal("sql-uat-02.corp.example", Find<TextBox>(reopened, "ConnectionServer").Text);
        Assert.Equal("deploy_uat", Find<TextBox>(reopened, "ConnectionLogin").Text);
        Assert.Equal("SalesDb_UAT", Find<ComboBox>(reopened, "ConnectionDatabase").Text);
        var band = Find<Border>(reopened, "ConnectionBand");
        Assert.DoesNotContain("warn", band.Classes);
        Assert.Equal(
            ["Connection", "Sales UAT", "Database", "SalesDb_UAT", "Server", "sql-uat-02.corp.example", "SQL Server login", "deploy_uat"],
            VisibleTexts(band));
    }

    [AvaloniaFact]
    public void The_left_list_shows_the_name_the_warning_triangle_and_the_database_with_New_Connection_at_the_foot()
    {
        var window = Open(SalesUat, Production);

        Assert.Equal(["Production|!|SalesDb", "Sales UAT|SalesDb_UAT"], Rows(window));
        var list = window.FindControl<ListBox>("ConnectionList")!;
        var foot = Find<Button>(window, "NewConnectionCommand");
        Assert.Equal("New Connection", foot.Content);
        Assert.True(foot.TranslatePoint(default, window)!.Value.Y >= list.TranslatePoint(new Point(0, list.Bounds.Height), window)!.Value.Y);
    }

    [AvaloniaFact]
    public void The_band_follows_the_selected_Connection_and_is_dark_red_with_WARNING_for_Display_warning()
    {
        var window = Open(SalesUat, Production);
        var band = Find<Border>(window, "ConnectionBand");

        // Production is first in the list. Entra ID with no account hint.
        Assert.Contains("warn", band.Classes);
        Assert.Equal(
            ["WARNING", "Connection", "Production", "Database", "SalesDb", "Server", "sql-prod-01.corp.example",
                "Microsoft Entra ID", "account selected at sign-in"],
            VisibleTexts(band));

        ViewModelOf(window).Selected = ViewModelOf(window).Items[1];
        Dispatcher.UIThread.RunJobs();

        Assert.DoesNotContain("warn", band.Classes);
        Assert.DoesNotContain("WARNING", VisibleTexts(band));
        Assert.Contains("Sales UAT", VisibleTexts(band));
    }

    [AvaloniaFact]
    public void The_band_is_at_the_same_place_in_the_Jobs_view_and_in_the_Connections_view()
    {
        var window = Open(SalesUat);
        var band = Find<Border>(window, "ConnectionBand");
        var inConnections = new Rect(band.TranslatePoint(default, window)!.Value, band.Bounds.Size);

        window.FindControl<RadioButton>("JobsTab")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();

        var jobsBand = window.FindControl<Border>("Band")!;
        Assert.True(jobsBand.IsEffectivelyVisible);
        Assert.False(band.IsEffectivelyVisible);
        Assert.Equal(new Rect(jobsBand.TranslatePoint(default, window)!.Value, jobsBand.Bounds.Size), inConnections);
    }

    [AvaloniaFact]
    public void The_form_has_the_fields_in_the_order_of_the_spec_with_the_labels_on_the_left()
    {
        var window = Open(SalesUat);

        Assert.Equal(
            ["Name", "Server", "Authentication", "Login", "Password status", "Database", "Display warning",
                "Default parallelism", "Certificate"],
            Labels(window));
        string[] fields =
        [
            "ConnectionName", "ConnectionServer", "Authentication", "ConnectionLogin", "PasswordStatus", "ConnectionDatabase",
            "DisplayWarning", "DefaultParallelism", "TrustServerCertificate",
        ];
        var labels = Find<Control>(window, "ConnectionForm").GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.Classes.Contains("label")).ToArray();
        var lastTop = double.MinValue;
        for (var i = 0; i < fields.Length; i++)
        {
            var label = new Rect(labels[i].TranslatePoint(default, window)!.Value, labels[i].Bounds.Size);
            var field = Find<Control>(window, fields[i]);
            var at = new Rect(field.TranslatePoint(default, window)!.Value, field.Bounds.Size);
            Assert.True(label.Right <= at.Left, $"The label of {fields[i]} is not on the left");
            Assert.True(label.Top < at.Bottom && at.Top < label.Bottom, $"The label of {fields[i]} is not in the row of its field");
            Assert.True(at.Top > lastTop, $"{fields[i]} is not below the field before it");
            lastTop = at.Top;
        }

        Assert.Equal("Not saved", Find<TextBlock>(window, "PasswordStatus").Text);
        Assert.Equal(
            "Fill the band with dark red and ask for the database name before each Run",
            VisibleTexts(Find<CheckBox>(window, "DisplayWarning")).Single());
        Assert.Equal("Trust the server certificate", VisibleTexts(Find<CheckBox>(window, "TrustServerCertificate")).Single());
        // One line of help text for each of the two.
        Assert.False(string.IsNullOrWhiteSpace(Find<TextBlock>(window, "DisplayWarningHelp").Text));
        Assert.False(string.IsNullOrWhiteSpace(Find<TextBlock>(window, "TrustServerCertificateHelp").Text));
    }

    [AvaloniaFact]
    public void Microsoft_Entra_ID_has_an_Account_hint_and_no_Password_status()
    {
        var window = Open(Production);

        Assert.Equal(
            ["Name", "Server", "Authentication", "Account hint", "Database", "Display warning", "Default parallelism", "Certificate"],
            Labels(window));
        Assert.False(Find<Control>(window, "PasswordStatus").IsEffectivelyVisible);
        Assert.True(Find<CheckBox>(window, "DisplayWarning").IsChecked);
        Assert.Equal("8", Find<TextBox>(window, "DefaultParallelism").Text);
        Assert.True(Find<CheckBox>(window, "TrustServerCertificate").IsChecked);
    }

    [AvaloniaFact]
    public void Authentication_is_a_drop_down_with_three_modes()
    {
        var window = Open(SalesUat);
        var dropDown = Find<ComboBox>(window, "Authentication");
        var main = (MainViewModel)window.DataContext!;

        Assert.Equal(
            [AuthMode.Sql, AuthMode.Entra, AuthMode.Windows],
            dropDown.Items.Cast<AuthOption>().Select(o => o.Mode));
        Assert.Equal(
            [("SQL Server login", true), ("Microsoft Entra ID", true), ("Windows integrated (Works on Windows only)", false)],
            new ConnectionsViewModel(main.Workspace!, main, onWindows: false).AuthOptions.Select(o => (o.Text, o.IsEnabled)));
        Assert.Equal(
            [("SQL Server login", true), ("Microsoft Entra ID", true), ("Windows integrated", true)],
            new ConnectionsViewModel(main.Workspace!, main, onWindows: true).AuthOptions.Select(o => (o.Text, o.IsEnabled)));

        // The items of the drop-down follow the options of this platform.
        dropDown.IsDropDownOpen = true;
        Dispatcher.UIThread.RunJobs();
        var windowsItem = Assert.IsType<ComboBoxItem>(dropDown.ContainerFromIndex(2));
        Assert.Equal(OperatingSystem.IsWindows(), windowsItem.IsEnabled);
        Assert.True(dropDown.ContainerFromIndex(1)!.IsEnabled);
    }

    [AvaloniaFact]
    public void The_keyboard_does_not_select_Windows_integrated_where_it_is_not_enabled()
    {
        var window = Open(SalesUat);
        var dropDown = Find<ComboBox>(window, "Authentication");

        Assert.True(dropDown.Focus(NavigationMethod.Tab));
        for (var i = 0; i < 3; i++)
        {
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }

        var expected = OperatingSystem.IsWindows() ? AuthMode.Windows : AuthMode.Entra;
        Assert.Equal(expected, ViewModelOf(window).Authentication.Mode);
        Assert.Equal(expected, Assert.IsType<AuthOption>(dropDown.SelectedItem).Mode);
        Assert.Equal(OperatingSystem.IsWindows(), !VisibleTexts(dropDown).Contains("Microsoft Entra ID"));
    }

    [AvaloniaFact]
    public void A_Connection_that_has_Windows_integrated_keeps_it_on_each_platform()
    {
        var window = Open(SalesUat with { AuthMode = AuthMode.Windows, Login = null });

        Assert.Equal(AuthMode.Windows, Assert.IsType<AuthOption>(Find<ComboBox>(window, "Authentication").SelectedItem).Mode);
        Assert.DoesNotContain("Login", Labels(window));
        Assert.DoesNotContain("Password status", Labels(window));
        Assert.Contains("Windows integrated", VisibleTexts(Find<Border>(window, "ConnectionBand")));

        Type(window, "ConnectionName", "Sales test");
        Click(window, "SaveCommand");

        var saved = Assert.Single(((MainViewModel)window.DataContext!).Workspace!.Connections());
        Assert.Equal(("Sales test", AuthMode.Windows), (saved.Name, saved.AuthMode));
    }

    [AvaloniaFact]
    public void A_change_goes_to_the_Workspace_only_with_Save_and_Discard_puts_the_saved_values_back()
    {
        var window = Open(SalesUat, Production);
        var workspace = ((MainViewModel)window.DataContext!).Workspace!;
        ViewModelOf(window).Selected = ViewModelOf(window).Items[1];
        Dispatcher.UIThread.RunJobs();
        Assert.False(Find<Button>(window, "SaveCommand").IsEffectivelyEnabled);
        Assert.False(Find<Button>(window, "DiscardCommand").IsEffectivelyEnabled);

        Type(window, "ConnectionDatabase", "SalesDb_Test");
        Find<CheckBox>(window, "DisplayWarning").IsChecked = true;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(["SalesDb", "SalesDb_UAT"], workspace.Connections().Select(c => c.Database));
        Assert.Equal(["Production|!|SalesDb", "Sales UAT|SalesDb_UAT"], Rows(window));
        Assert.DoesNotContain("warn", Find<Border>(window, "ConnectionBand").Classes);
        // The changes are not lost by a selection: the user saves or discards them first.
        Assert.False(window.FindControl<ListBox>("ConnectionList")!.IsEffectivelyEnabled);
        Assert.False(Find<Button>(window, "NewConnectionCommand").IsEffectivelyEnabled);

        Click(window, "DiscardCommand");

        Assert.Equal("SalesDb_UAT", Find<ComboBox>(window, "ConnectionDatabase").Text);
        Assert.False(Find<CheckBox>(window, "DisplayWarning").IsChecked);
        Assert.True(window.FindControl<ListBox>("ConnectionList")!.IsEffectivelyEnabled);

        Type(window, "ConnectionDatabase", "SalesDb_Test");
        Find<CheckBox>(window, "DisplayWarning").IsChecked = true;
        Type(window, "DefaultParallelism", "6");
        Click(window, "SaveCommand");

        Assert.Equal(
            SalesUat with { Id = ViewModelOf(window).Selected!.Id, Database = "SalesDb_Test", DisplayWarning = true, DefaultParallelism = 6 },
            workspace.Connections()[1]);
        Assert.Equal(["Production|!|SalesDb", "Sales UAT|!|SalesDb_Test"], Rows(window));
        Assert.Contains("warn", Find<Border>(window, "ConnectionBand").Classes);
    }

    [AvaloniaFact]
    public void Discard_of_a_new_Connection_goes_back_to_the_selected_Connection()
    {
        var window = Open(SalesUat);

        Click(window, "NewConnectionCommand");
        Assert.Equal("", Find<TextBox>(window, "ConnectionName").Text ?? "");
        Assert.False(Find<Button>(window, "DeleteCommand").IsEffectivelyEnabled);
        Type(window, "ConnectionName", "Not wanted");
        Click(window, "DiscardCommand");

        Assert.Equal("Sales UAT", Find<TextBox>(window, "ConnectionName").Text);
        Assert.Equal(["Sales UAT|SalesDb_UAT"], Rows(window));
    }

    [AvaloniaTheory]
    [InlineData("ConnectionName", "")]
    [InlineData("ConnectionServer", " ")]
    [InlineData("ConnectionDatabase", "")]
    [InlineData("DefaultParallelism", "0")]
    [InlineData("DefaultParallelism", "many")]
    public void Save_is_not_available_for_a_Connection_with_a_value_that_is_not_valid(string field, string value)
    {
        var window = Open(SalesUat);

        Type(window, field, value);

        Assert.False(Find<Button>(window, "SaveCommand").IsEffectivelyEnabled);
        Assert.True(Find<Button>(window, "DiscardCommand").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public void Delete_asks_for_a_confirmation_and_then_the_Connection_goes_from_the_list()
    {
        var window = Open(SalesUat, Production);
        var backdrop = window.FindControl<Control>("DialogBackdrop")!;

        Click(window, "DeleteCommand");
        Assert.True(backdrop.IsEffectivelyVisible);
        Assert.Contains(VisibleTexts(window.FindControl<Control>("Dialog")!), t => t.Contains("Production", StringComparison.Ordinal));
        ClickDialogButton(window, "Cancel");
        Assert.False(backdrop.IsEffectivelyVisible);
        Assert.Equal(["Production|!|SalesDb", "Sales UAT|SalesDb_UAT"], Rows(window));

        Click(window, "DeleteCommand");
        ClickDialogButton(window, "Delete");

        Assert.False(backdrop.IsEffectivelyVisible);
        Assert.Equal(["Sales UAT|SalesDb_UAT"], Rows(window));
        Assert.Equal("Sales UAT", Find<TextBox>(window, "ConnectionName").Text);
        window.Close();
        Assert.Equal(["Sales UAT|SalesDb_UAT"], Rows(Open()));
    }

    [AvaloniaFact]
    public void Delete_is_not_available_for_a_Connection_that_a_Job_uses()
    {
        using (var workspace = Workspace.Create(WorkspacePath))
        {
            var id = workspace.SaveConnection(SalesUat);
            using var command = workspace.Connection.CreateCommand();
            command.CommandText = $"INSERT INTO job (name, script_folder, connection_id) VALUES ('Release', 'scripts', {id})";
            command.ExecuteNonQuery();
        }

        var window = Open();

        var delete = Find<Button>(window, "DeleteCommand");
        Assert.False(delete.IsEffectivelyEnabled);
        Assert.Equal("Used by 1 Job", ToolTip.GetTip(delete));
    }
}

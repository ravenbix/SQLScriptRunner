using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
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

/// <summary>"Test the Connection", "Refresh the list" and the sign-in prompt, with a fake sign-in.</summary>
public sealed class SignInTests : IDisposable
{
    private static readonly Connection SalesUat = new(
        0, "Sales UAT", "sql-uat-02.corp.example", "SalesDb_UAT", AuthMode.Sql, "deploy_uat", false, null, true);

    private const string LoginFailed = "Login failed for user 'deploy_uat'.";

    private readonly TestFolder _folder = new();
    private readonly FakeSignIn _signIn = new();

    public void Dispose() => _folder.Dispose();

    /// <summary>App start in the Connections view, with one Connection and the fake sign-in.</summary>
    private MainWindow Open(Connection connection)
    {
        var path = _folder.PathOf("releases.ssrw");
        using (var workspace = Workspace.Create(path))
            workspace.SaveConnection(connection);

        var window = _folder.Start(path);
        ((MainViewModel)window.DataContext!).SignIn = _signIn;
        window.FindControl<RadioButton>("ConnectionsTab")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static T Find<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static bool Shows(Window window, string name) =>
        window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name && c.IsEffectivelyVisible);

    private static void Click(Window window, string name)
    {
        var control = Find<Control>(window, name);
        Assert.True(control.IsEffectivelyVisible && control.IsEffectivelyEnabled, $"{name} is not available");
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void TypePassword(Window window, string text)
    {
        Assert.True(Find<TextBox>(window, "PromptPassword").IsFocused, "The focus is not in the password field");
        window.KeyTextInput(text);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The connect is not on the UI thread: let the UI thread work until the condition is true.</summary>
    private static async Task Until(Func<bool> condition, string what)
    {
        var time = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(time.Elapsed < TimeSpan.FromSeconds(10), $"Not in 10 s: {what}");
            await Task.Delay(10, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static Task UntilClosed(Window window) =>
        Until(() => !window.FindControl<Control>("DialogBackdrop")!.IsVisible, "the dialog closes");

    [AvaloniaFact]
    public async Task Test_the_Connection_asks_for_the_password_of_a_SQL_Server_login_and_shows_the_result_as_one_line()
    {
        var window = Open(SalesUat);
        var result = Find<TextBlock>(window, "TestResult");
        Assert.Equal("", result.Text ?? "");

        Click(window, "TestCommand");

        Assert.True(window.FindControl<Control>("DialogBackdrop")!.IsVisible);
        Assert.Equal("Password for deploy_uat", Find<TextBlock>(window, "PromptTitle").Text);
        Assert.Equal('•', Find<TextBox>(window, "PromptPassword").PasswordChar);
        Assert.Equal("Connect", Find<Button>(window, "PromptConnect").Content);
        Assert.Empty(_signIn.Calls); // no connect before the user gives the password

        TypePassword(window, "s3cret");
        var prompt = (PasswordPromptViewModel)((MainViewModel)window.DataContext!).Dialog!;
        Click(window, "PromptConnect");
        await UntilClosed(window);

        Assert.Equal([("Test", SalesUat with { Id = 1 }, "s3cret")], _signIn.Calls);
        Assert.Equal("Connected to SalesDb_UAT on sql-uat-02.corp.example", result.Text);
        Assert.Equal("", prompt.Password); // the app keeps no password after the connect
        Assert.True(Find<Button>(window, "TestCommand").IsFocused); // focus returns to the command
    }

    [AvaloniaFact]
    public async Task A_failed_login_shows_the_server_message_with_Retry_and_Cancel()
    {
        _signIn.Failures.Enqueue(LoginFailed);
        var window = Open(SalesUat);

        Click(window, "TestCommand");
        TypePassword(window, "wrong");
        Click(window, "PromptConnect");
        await Until(() => Shows(window, "PromptError"), "the prompt shows the failure");

        Assert.Equal(LoginFailed, Find<TextBlock>(window, "PromptError").Text);
        Assert.Equal("Retry", Find<Button>(window, "PromptRetry").Content);
        Assert.Equal("Cancel", Find<Button>(window, "PromptCancel").Content);
        Assert.False(Shows(window, "PromptPassword"));
        Assert.False(Shows(window, "PromptConnect"));
        Assert.True(Find<Button>(window, "PromptRetry").IsFocused);

        Click(window, "PromptRetry");
        Dispatcher.UIThread.RunJobs();

        Assert.False(Shows(window, "PromptError"));
        Assert.Equal("", Find<TextBox>(window, "PromptPassword").Text ?? ""); // the user types the password again
        TypePassword(window, "s3cret");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None); // Connect is the default button
        await UntilClosed(window);

        Assert.Equal(["wrong", "s3cret"], _signIn.Calls.Select(c => c.Password));
        Assert.Equal("Connected to SalesDb_UAT on sql-uat-02.corp.example", Find<TextBlock>(window, "TestResult").Text);
    }

    [AvaloniaFact]
    public async Task Cancel_after_a_failed_login_keeps_the_server_message_in_the_result_line()
    {
        _signIn.Failures.Enqueue("Login failed for user 'deploy_uat'.\r\nSecond line.");
        var window = Open(SalesUat);

        Click(window, "TestCommand");
        TypePassword(window, "wrong");
        Click(window, "PromptConnect");
        await Until(() => Shows(window, "PromptError"), "the prompt shows the failure");
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None); // Escape is Cancel
        await UntilClosed(window);

        var result = Find<TextBlock>(window, "TestResult");
        Assert.Equal("Not connected: Login failed for user 'deploy_uat'. Second line.", result.Text);
        Assert.Single(_signIn.Calls);
    }

    [AvaloniaFact]
    public async Task Cancel_of_the_prompt_makes_no_connect()
    {
        var window = Open(SalesUat);

        Click(window, "TestCommand");
        TypePassword(window, "s3cret");
        Click(window, "PromptCancel");
        await UntilClosed(window);

        Assert.Empty(_signIn.Calls);
        Assert.False(Shows(window, "TestResult"));
    }

    [AvaloniaFact]
    public void Test_the_Connection_is_inline_at_the_bottom_of_the_form()
    {
        var window = Open(SalesUat);
        var form = Find<Border>(window, "ConnectionForm");
        var test = Find<Button>(window, "TestCommand");
        Assert.Equal("Test the Connection", test.Content);

        double Top(Control control) => control.TranslatePoint(default, window)!.Value.Y;
        Assert.All(
            form.GetVisualDescendants().OfType<Control>().Where(c => c.Name is not (null or "TestCommand" or "TestResult") && c.IsEffectivelyVisible && !test.IsVisualAncestorOf(c)),
            control => Assert.True(Top(control) + control.Bounds.Height <= Top(test), $"{control.Name} is not above Test the Connection"));
    }

    [AvaloniaFact]
    public async Task The_result_of_the_test_is_one_line_also_for_a_long_message()
    {
        var window = Open(SalesUat with { AuthMode = AuthMode.Windows, Login = null });
        _signIn.Failures.Enqueue(string.Join("\n", Enumerable.Repeat("A long message of the server that does not fit in the form.", 6)));
        var test = Find<Button>(window, "TestCommand");
        var form = Find<Border>(window, "ConnectionForm");

        Click(window, "TestCommand");
        await Until(() => Find<TextBlock>(window, "TestResult").Text!.StartsWith("Not connected", StringComparison.Ordinal), "the result shows");
        Dispatcher.UIThread.RunJobs();

        var result = Find<TextBlock>(window, "TestResult");
        Assert.DoesNotContain('\n', result.Text!);
        Assert.True(result.Bounds.Height <= test.Bounds.Height, "The result is more than one line");
        var right = result.TranslatePoint(new Point(result.Bounds.Width, 0), window)!.Value.X;
        Assert.True(right <= form.TranslatePoint(new Point(form.Bounds.Width, 0), window)!.Value.X, "The result goes out of the form");
        Assert.Equal(result.Text, ToolTip.GetTip(result)); // the full text
    }

    [AvaloniaFact]
    public async Task Windows_integrated_connects_with_no_prompt_and_a_failure_shows_in_the_result_line()
    {
        const string message = "Windows integrated works on Windows only. Change the Authentication of this Connection.";
        var connection = SalesUat with { AuthMode = AuthMode.Windows, Login = null };
        var window = Open(connection);
        _signIn.Gate = new TaskCompletionSource();
        _signIn.Failures.Enqueue(message);

        Click(window, "TestCommand");

        // The connect is in work and the UI thread is free.
        await Until(() => _signIn.Calls.Count == 1, "the connect starts");
        Assert.False(window.FindControl<Control>("DialogBackdrop")!.IsVisible);
        Assert.Equal("Connecting", Find<TextBlock>(window, "TestResult").Text);
        Assert.False(Find<Button>(window, "TestCommand").IsEffectivelyEnabled);
        Assert.False(Find<Button>(window, "RefreshDatabasesCommand").IsEffectivelyEnabled);

        _signIn.Gate.SetResult();
        await Until(() => Find<Button>(window, "TestCommand").IsEffectivelyEnabled, "the connect ends");

        Assert.Equal([("Test", connection with { Id = 1 }, null)], _signIn.Calls);
        Assert.Equal($"Not connected: {message}", Find<TextBlock>(window, "TestResult").Text);
        Assert.False(window.FindControl<Control>("DialogBackdrop")!.IsVisible);

        _signIn.Gate = null;
        Click(window, "TestCommand");
        await Until(() => _signIn.Calls.Count == 2 && Find<Button>(window, "TestCommand").IsEffectivelyEnabled, "the second connect ends");
        Assert.Equal("Connected to SalesDb_UAT on sql-uat-02.corp.example", Find<TextBlock>(window, "TestResult").Text);
    }

    [AvaloniaFact]
    public async Task The_test_uses_the_values_of_the_form_before_Save()
    {
        var window = Open(SalesUat);
        var server = Find<TextBox>(window, "ConnectionServer");
        Assert.True(server.Focus());
        server.SelectAll();
        window.KeyTextInput("sql-new.corp.example");
        Find<CheckBox>(window, "TrustServerCertificate").IsChecked = false;
        Dispatcher.UIThread.RunJobs();

        Click(window, "TestCommand");
        TypePassword(window, "s3cret");
        Click(window, "PromptConnect");
        await UntilClosed(window);

        Assert.Equal(
            [("Test", SalesUat with { Id = 1, Server = "sql-new.corp.example", TrustServerCertificate = false }, "s3cret")],
            _signIn.Calls);
        Assert.Equal("Connected to SalesDb_UAT on sql-new.corp.example", Find<TextBlock>(window, "TestResult").Text);
        Assert.True(Find<Button>(window, "SaveCommand").IsEffectivelyEnabled); // the test saves nothing
    }

    [AvaloniaFact]
    public async Task Database_is_a_combo_box_and_the_app_reads_the_list_only_on_Refresh_the_list()
    {
        var window = Open(SalesUat);
        var database = Find<ComboBox>(window, "ConnectionDatabase");
        var status = Find<TextBlock>(window, "DatabaseListStatus");

        Assert.True(database.IsEditable);
        Assert.Equal(["SalesDb_UAT"], database.Items);
        Assert.Equal("List not read", status.Text);
        Assert.Equal("Refresh the list", Find<Button>(window, "RefreshDatabasesCommand").Content);

        // To open the list does not sign in.
        database.IsDropDownOpen = true;
        Dispatcher.UIThread.RunJobs();
        database.IsDropDownOpen = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(_signIn.Calls);
        Assert.False(window.FindControl<Control>("DialogBackdrop")!.IsVisible);

        // The user typed a name. It stays when the list comes.
        var field = database.GetVisualDescendants().OfType<TextBox>().Single();
        Assert.True(field.Focus());
        field.SelectAll();
        window.KeyTextInput("SalesDb_New");
        Dispatcher.UIThread.RunJobs();

        Click(window, "RefreshDatabasesCommand");
        Assert.Equal("Password for deploy_uat", Find<TextBlock>(window, "PromptTitle").Text);
        TypePassword(window, "s3cret");
        Click(window, "PromptConnect");
        await UntilClosed(window);

        Assert.Equal([("Databases", SalesUat with { Id = 1, Database = "SalesDb_New" }, "s3cret")], _signIn.Calls);
        Assert.Equal(["master", "SalesDb", "SalesDb_UAT"], database.Items);
        Assert.Equal("3 databases read", status.Text);
        Assert.Equal("SalesDb_New", database.Text);
        Assert.Equal("SalesDb_New", ((MainViewModel)window.DataContext!).Connections!.Database);

        // The user selects a name from the list.
        database.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("SalesDb", ((MainViewModel)window.DataContext!).Connections!.Database);
        Assert.Equal("SalesDb", database.Text);
    }

    [AvaloniaFact]
    public async Task After_a_failed_read_the_list_holds_only_the_saved_name()
    {
        var window = Open(SalesUat);
        var database = Find<ComboBox>(window, "ConnectionDatabase");
        var status = Find<TextBlock>(window, "DatabaseListStatus");

        // A good read first.
        Click(window, "RefreshDatabasesCommand");
        TypePassword(window, "s3cret");
        Click(window, "PromptConnect");
        await UntilClosed(window);
        Assert.Equal(3, database.Items.Count);
        database.SelectedIndex = 0; // "master": a name that is not in the list after the failed read
        Dispatcher.UIThread.RunJobs();

        _signIn.Failures.Enqueue(LoginFailed);
        Click(window, "RefreshDatabasesCommand");
        TypePassword(window, "wrong");
        Click(window, "PromptConnect");
        await Until(() => Shows(window, "PromptError"), "the prompt shows the failure");
        Assert.Equal(LoginFailed, Find<TextBlock>(window, "PromptError").Text);
        Click(window, "PromptCancel");
        await UntilClosed(window);

        Assert.Equal(["SalesDb_UAT"], database.Items);
        Assert.Equal($"List not read: {LoginFailed}", status.Text);
        Assert.Equal("master", database.Text); // the form keeps the name of the user
        Assert.Equal("master", ((MainViewModel)window.DataContext!).Connections!.Database);
    }

    [AvaloniaFact]
    public async Task The_list_and_the_result_go_when_the_form_shows_a_different_Connection()
    {
        var window = Open(SalesUat);
        Click(window, "RefreshDatabasesCommand");
        TypePassword(window, "s3cret");
        Click(window, "PromptConnect");
        await UntilClosed(window);
        Click(window, "TestCommand");
        TypePassword(window, "s3cret");
        Click(window, "PromptConnect");
        await UntilClosed(window);
        Assert.True(Shows(window, "TestResult"));

        Click(window, "NewConnectionCommand");

        Assert.Empty(Find<ComboBox>(window, "ConnectionDatabase").Items);
        Assert.Equal("List not read", Find<TextBlock>(window, "DatabaseListStatus").Text);
        Assert.False(Shows(window, "TestResult"));
    }

    private sealed class FakeSignIn : ISignIn
    {
        public List<(string Call, Connection Connection, string? Password)> Calls { get; } = [];

        /// <summary>One entry for each call, in order. Null: the call succeeds. No entry: the call succeeds.</summary>
        public Queue<string?> Failures { get; } = new();

        public string[] Databases { get; set; } = ["master", "SalesDb", "SalesDb_UAT"];

        /// <summary>When set, each call waits for it.</summary>
        public TaskCompletionSource? Gate { get; set; }

        public async Task TestAsync(Connection connection, string? password) => await CallAsync("Test", connection, password);

        public async Task<IReadOnlyList<string>> DatabasesAsync(Connection connection, string? password)
        {
            await CallAsync("Databases", connection, password);
            return Databases;
        }

        private async Task CallAsync(string call, Connection connection, string? password)
        {
            lock (Calls)
                Calls.Add((call, connection, password));
            if (Gate is { } gate)
                await gate.Task;
            if (Failures.TryDequeue(out var failure) && failure is not null)
                throw new InvalidOperationException(failure);
        }
    }
}

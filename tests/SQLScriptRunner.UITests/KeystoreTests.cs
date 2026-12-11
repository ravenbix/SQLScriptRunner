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

/// <summary>The saved password of a SQL Server login: the check box of the prompt, the status of the form and Forget. Fake keystore.</summary>
public sealed class KeystoreTests : IDisposable
{
    private static readonly Connection SalesUat = new(
        0, "Sales UAT", "sql-uat-02.corp.example", "SalesDb_UAT", AuthMode.Sql, "deploy_uat", false, null, true);

    private const string Connected = "Connected to SalesDb_UAT on sql-uat-02.corp.example";

    private readonly TestFolder _folder = new();
    private readonly FakeSignIn _signIn = new();
    private FakeKeystore _keystore = null!;
    private string _key = "";

    public void Dispose() => _folder.Dispose();

    /// <summary>App start in the Connections view, with one Connection, the fake sign-in and the fake keystore.</summary>
    private MainWindow Open(string? savedPassword = null)
    {
        var path = _folder.PathOf("releases.ssrw");
        using (var workspace = Workspace.Create(path))
        {
            var id = workspace.SaveConnection(SalesUat);
            _key = $"{workspace.Id:N}-{id}";
            workspace.SetUseKeystore(id, savedPassword is not null);
        }

        var window = _folder.Start(path);
        var main = (MainViewModel)window.DataContext!;
        main.SignIn = _signIn;
        _keystore = (FakeKeystore)main.Keystore;
        if (savedPassword is not null)
            _keystore.Entries[_key] = savedPassword;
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
        Assert.True(Find<TextBox>(window, "PromptPassword").Focus());
        window.KeyTextInput(text);
        Dispatcher.UIThread.RunJobs();
    }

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

    private static bool DialogIsOpen(Window window) => window.FindControl<Control>("DialogBackdrop")!.IsVisible;

    private static Task UntilClosed(Window window) => Until(() => !DialogIsOpen(window), "the dialog closes");

    private static string? Text(Window window, string name) => Find<TextBlock>(window, name).Text;

    [AvaloniaFact]
    public async Task The_prompt_saves_the_password_only_when_the_user_sets_the_check_box()
    {
        var window = Open();
        Assert.Equal("Not saved", Text(window, "PasswordStatus"));
        Assert.False(Find<Button>(window, "ForgetCommand").IsEffectivelyEnabled);

        Click(window, "TestCommand");
        var save = Find<CheckBox>(window, "PromptSave");
        Assert.Equal("Save the password in the Test keystore", save.Content);
        Assert.False(save.IsChecked);
        Assert.True(save.IsEffectivelyEnabled);
        TypePassword(window, "made-up-1");
        Click(window, "PromptConnect");
        await UntilClosed(window);

        Assert.Empty(_keystore.Entries);
        Assert.Equal(0, _keystore.Checks); // no check before it is necessary
        Assert.Equal("Not saved", Text(window, "PasswordStatus"));

        Click(window, "TestCommand");
        Click(window, "PromptSave");
        TypePassword(window, "made-up-2");
        Click(window, "PromptConnect");
        await UntilClosed(window);

        Assert.Equal(new Dictionary<string, string> { [_key] = "made-up-2" }, _keystore.Entries);
        Assert.Equal("Saved in the Test keystore", Text(window, "PasswordStatus"));
        Assert.Equal(Connected, Text(window, "TestResult"));
    }

    [AvaloniaFact]
    public async Task A_failed_login_saves_no_password()
    {
        _signIn.Failures.Enqueue("Login failed for user 'deploy_uat'.");
        var window = Open();

        Click(window, "TestCommand");
        Click(window, "PromptSave");
        TypePassword(window, "wrong");
        Click(window, "PromptConnect");
        await Until(() => Shows(window, "PromptError"), "the prompt shows the failure");
        Click(window, "PromptCancel");
        await UntilClosed(window);

        Assert.Empty(_keystore.Entries);
        Assert.Equal("Not saved", Text(window, "PasswordStatus"));
    }

    [AvaloniaFact]
    public async Task With_a_saved_password_there_is_no_prompt_and_Forget_removes_the_entry()
    {
        var window = Open(savedPassword: "made-up-1");
        Assert.Equal("Saved in the Test keystore", Text(window, "PasswordStatus"));

        Click(window, "TestCommand");
        await Until(() => Text(window, "TestResult") == Connected, "the connect ends");

        Assert.False(DialogIsOpen(window));
        Assert.Equal(["made-up-1"], _signIn.Passwords);

        Click(window, "ForgetCommand");
        await Until(() => Text(window, "PasswordStatus") == "Not saved", "the status changes");

        Assert.Empty(_keystore.Entries);
        Assert.False(Find<Button>(window, "ForgetCommand").IsEffectivelyEnabled);
        Click(window, "TestCommand");
        Assert.True(Shows(window, "PromptPassword")); // the app asks for the password again
    }

    [AvaloniaFact]
    public async Task With_no_keystore_the_check_box_is_disabled_with_the_reason_and_the_check_runs_one_time()
    {
        var window = Open();
        _keystore.Available = false;

        Click(window, "TestCommand");
        Assert.False(Shows(window, "PromptSaveReason"));
        Click(window, "PromptSave");
        await Until(() => Shows(window, "PromptSaveReason"), "the reason shows");

        var save = Find<CheckBox>(window, "PromptSave");
        Assert.False(save.IsChecked);
        Assert.False(save.IsEffectivelyEnabled);
        Assert.Equal("No keystore on this machine", Text(window, "PromptSaveReason"));

        TypePassword(window, "made-up-1");
        Click(window, "PromptConnect");
        await UntilClosed(window);

        Assert.Equal(Connected, Text(window, "TestResult")); // the connect works with no keystore
        Assert.Empty(_keystore.Entries);
        Assert.Equal("No keystore on this machine", Text(window, "PasswordStatus"));

        // The result stays for the app session: the next prompt does no check.
        Click(window, "TestCommand");
        Assert.False(Find<CheckBox>(window, "PromptSave").IsEffectivelyEnabled);
        Assert.Equal("No keystore on this machine", Text(window, "PromptSaveReason"));
        Assert.Equal(1, _keystore.Checks);
    }

    [AvaloniaFact]
    public async Task On_a_read_failure_the_prompt_says_so_and_asks_for_the_password_and_the_entry_stays()
    {
        var window = Open(savedPassword: "made-up-1");
        _keystore.ReadFailure = "The Test keystore gave no answer in 5 s.";

        Click(window, "TestCommand");

        await Until(() => DialogIsOpen(window), "the prompt opens");
        Assert.Equal(
            "The saved password was not read. The Test keystore gave no answer in 5 s. Type the password.",
            Text(window, "PromptNotice"));
        Assert.Empty(_signIn.Passwords);
        TypePassword(window, "made-up-2");
        Click(window, "PromptConnect");
        await UntilClosed(window);

        Assert.Equal(["made-up-2"], _signIn.Passwords);
        Assert.Equal(new Dictionary<string, string> { [_key] = "made-up-1" }, _keystore.Entries);
        Assert.Equal("Saved in the Test keystore", Text(window, "PasswordStatus"));
    }

    [AvaloniaFact]
    public async Task A_failed_login_with_the_saved_password_shows_the_server_message_with_Retry()
    {
        _signIn.Failures.Enqueue("Login failed for user 'deploy_uat'.");
        var window = Open(savedPassword: "old");

        Click(window, "TestCommand");
        await Until(() => Shows(window, "PromptError"), "the prompt shows the failure");

        Assert.Equal("Login failed for user 'deploy_uat'.", Text(window, "PromptError"));
        Click(window, "PromptRetry");
        Assert.True(Find<CheckBox>(window, "PromptSave").IsChecked); // the new password replaces the saved one
        TypePassword(window, "made-up-2");
        Click(window, "PromptConnect");
        await UntilClosed(window);

        Assert.Equal(["old", "made-up-2"], _signIn.Passwords);
        Assert.Equal(new Dictionary<string, string> { [_key] = "made-up-2" }, _keystore.Entries);
    }

    [AvaloniaFact]
    public async Task A_failed_save_does_not_fail_the_connect_and_the_user_gets_the_message()
    {
        var window = Open();
        _keystore.SaveFailure = "The Test keystore gave no answer in 5 s.";

        Click(window, "TestCommand");
        Click(window, "PromptSave");
        TypePassword(window, "made-up-1");
        Click(window, "PromptConnect");
        await Until(() => (window.DataContext as MainViewModel)!.Dialog is MessageDialog, "the message shows");

        var message = (MessageDialog)((MainViewModel)window.DataContext!).Dialog!;
        Assert.Equal("The password was not saved", message.Title);
        Assert.Equal("The Test keystore gave no answer in 5 s.", message.Message);
        Assert.Equal(Connected, Text(window, "TestResult"));
        Assert.Equal("Not saved", Text(window, "PasswordStatus"));
    }

    [AvaloniaFact]
    public void A_Connection_that_is_not_saved_cannot_save_its_password()
    {
        var window = Open();
        Click(window, "NewConnectionCommand");
        var server = Find<TextBox>(window, "ConnectionServer");
        Assert.True(server.Focus());
        window.KeyTextInput("sql-new.corp.example");
        Dispatcher.UIThread.RunJobs();
        Assert.False(Find<Button>(window, "ForgetCommand").IsEffectivelyEnabled);

        Click(window, "TestCommand");

        Assert.False(Find<CheckBox>(window, "PromptSave").IsEffectivelyEnabled);
        Assert.Equal("Save the Connection first", Text(window, "PromptSaveReason"));
    }

    private sealed class FakeSignIn : ISignIn
    {
        public List<string?> Passwords { get; } = [];

        /// <summary>One entry for each call, in order. No entry: the call succeeds.</summary>
        public Queue<string> Failures { get; } = new();

        public Task TestAsync(Connection connection, string? password)
        {
            lock (Passwords)
                Passwords.Add(password);
            return Failures.TryDequeue(out var failure) ? throw new InvalidOperationException(failure) : Task.CompletedTask;
        }

        public Task<IReadOnlyList<string>> DatabasesAsync(Connection connection, string? password) =>
            throw new NotSupportedException();
    }
}

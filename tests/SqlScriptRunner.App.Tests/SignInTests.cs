using Avalonia.Headless.XUnit;
using SqlScriptRunner.Core;
using SqlScriptRunner.Tests;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.App.Tests;

/// <summary>US-12: the sign-in method and Remember password on the Connections tab and in the Sign in dialog. Plain C#, without Avalonia.</summary>
public sealed class SignInTests : IDisposable
{
    private const string OnlyOnWindows = "Windows sign-in is available only on Windows";
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();
    private readonly FakeSecretStore secrets = new();
    private readonly ScriptRunner runner;
    private readonly Connection dev;
    private readonly List<string> asked = [];

    public SignInTests()
    {
        workspace.Script("a.sql", "select 1");
        runner = workspace.Runner(target, secrets: secrets);
        dev = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        runner.AddJob("Hotfix", dev.Id, "AppDb", workspace.ScriptFolder);
    }

    public void Dispose() => workspace.Dispose();

    private MainViewModel ViewModel(ScriptRunner? with = null)
    {
        var viewModel = new MainViewModel(with ?? runner)
        {
            AskPassword = connection =>
            {
                asked.Add(connection.Name);
                return Task.FromResult<string?>("typed");
            },
        };
        viewModel.GoCommand.Execute(Section.Connections);
        return viewModel;
    }

    [Fact]
    public void Remember_password_is_off_by_default_and_saving_it_with_a_password_remembers_it()
    {
        var connection = ViewModel().SelectedConnection!;
        Assert.False(connection.EditRememberPassword);
        Assert.True(connection.CanRememberPasswords);

        (connection.EditRememberPassword, connection.Password) = (true, "s3cret");
        Assert.True(connection.IsDirty);
        var changed = new List<string?>();
        connection.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        connection.SaveCommand.Execute(null);

        Assert.True(runner.Connections().Single().PasswordRemembered);
        Assert.False(connection.IsDirty);
        Assert.Contains(nameof(connection.SaveStateText), changed); // so the save bar shows All changes saved
    }

    [Fact]
    public void Remember_password_without_a_password_says_why_and_saves_nothing()
    {
        var connection = ViewModel().SelectedConnection!;

        connection.EditRememberPassword = true;
        connection.SaveCommand.Execute(null);

        Assert.Equal("Enter the password to remember it.", connection.SaveError);
        Assert.False(runner.Connections().Single().PasswordRemembered);
    }

    [Fact]
    public void Clearing_remember_password_and_saving_deletes_the_saved_password()
    {
        runner.RememberPassword(dev.Id, "s3cret");
        var connection = ViewModel().SelectedConnection!;
        Assert.True(connection.EditRememberPassword);

        connection.EditRememberPassword = false;
        connection.SaveCommand.Execute(null);

        Assert.False(runner.Connections().Single().PasswordRemembered);
    }

    [Fact]
    public void Without_a_secret_store_remember_password_is_unavailable_and_says_why()
    {
        var connection = ViewModel(workspace.Runner(target)).SelectedConnection!;

        Assert.False(connection.CanRememberPasswords);
        Assert.Equal("Unavailable: this computer has no secret store, so you are asked for the password each time a Pass starts.",
            connection.RememberTip);
    }

    // On the UI thread: Start asks for the password through the dispatcher.
    [AvaloniaFact]
    public async Task Ticking_remember_in_the_sign_in_dialog_remembers_the_password_at_once()
    {
        var viewModel = ViewModel();
        viewModel.AskPassword = connection => Task.FromResult<string?>(viewModel.SignedIn(connection, new SignInAnswer("s3cret", Remember: true)));
        var job = viewModel.Jobs.Single();

        await job.StartCommand.ExecuteAsync(null);
        viewModel.AskPassword = _ => throw new InvalidOperationException("The password was asked for again.");
        await job.StartCommand.ExecuteAsync(null);

        Assert.Null(job.LastError);
        Assert.Equal(["s3cret", "s3cret"], target.Executed.Select(e => e.Target.Password));
    }

    [Fact]
    public async Task When_the_connection_changed_remember_in_the_sign_in_dialog_keeps_the_connections_remembered_password()
    {
        var viewModel = ViewModel();
        runner.UpdateConnection(dev with { Server = "sql02", Login = "sa", PasswordRemembered = true }, "b-pw");

        Assert.Equal("a-pw", viewModel.SignedIn(dev, new SignInAnswer("a-pw", Remember: true))); // dev is the Connection an Execution recorded

        await runner.Start(runner.Jobs().Single().Id, new FakePassPrompts { OnAskPassword = _ => throw new InvalidOperationException("The password was asked for.") }).Completion;
        Assert.Equal("b-pw", Assert.Single(target.Executed).Target.Password);
    }

    [Fact]
    public void A_sign_in_without_remember_saves_nothing()
    {
        var viewModel = ViewModel();

        Assert.Equal("typed", viewModel.SignedIn(dev, new SignInAnswer("typed", Remember: false)));

        Assert.False(runner.Connections().Single().PasswordRemembered);
    }

    [Fact]
    public void On_Windows_windows_sign_in_is_offered_and_needs_no_login()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows sign-in is offered only on Windows.");
        var viewModel = ViewModel();
        var connection = viewModel.SelectedConnection!;
        Assert.True(connection.CanChooseSignIn);

        connection.EditSignInIndex = 1;
        Assert.False(connection.IsSqlLogin);
        connection.SaveCommand.Execute(null);

        Assert.Equal((SignIn.Windows, ""), (runner.Connections().Single().SignIn, runner.Connections().Single().Login));
        Assert.Equal("Windows sign-in", connection.SignInText);
        Assert.Equal("sql01, Windows sign-in", viewModel.Jobs.Single().SetupServerText);
        Assert.True(viewModel.Jobs.Single().StartCommand.CanExecute(null));
    }

    [Fact]
    public void On_macOS_and_Linux_windows_sign_in_is_not_offered()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows sign-in is offered on Windows.");
        var connection = ViewModel().SelectedConnection!;

        Assert.False(connection.CanChooseSignIn);
        Assert.Equal($"Unavailable: {OnlyOnWindows}. This Connection uses a SQL login.", connection.SignInTip);
    }

    [Fact]
    public void On_macOS_and_Linux_a_connection_with_windows_sign_in_shows_the_warning_and_its_jobs_cannot_validate_or_start()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows sign-in works on Windows.");
        runner.UpdateConnection(dev with { SignIn = SignIn.Windows, Login = "" });
        var viewModel = ViewModel();
        var connection = viewModel.SelectedConnection!;
        var job = viewModel.Jobs.Single();

        Assert.Equal(OnlyOnWindows, connection.Warning);
        Assert.True(connection.CanChooseSignIn); // so the user can change it to a SQL login
        Assert.False(job.StartCommand.CanExecute(null));
        Assert.False(job.ValidateCommand.CanExecute(null));

        (connection.EditSignInIndex, connection.EditLogin) = (0, "deployer");
        connection.SaveCommand.Execute(null);

        Assert.Null(connection.Warning);
        Assert.True(job.StartCommand.CanExecute(null));
        Assert.True(job.ValidateCommand.CanExecute(null));
    }
}

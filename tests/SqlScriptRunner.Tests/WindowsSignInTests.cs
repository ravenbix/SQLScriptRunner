using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests;

/// <summary>US-12: Windows sign-in uses the user who is signed in to Windows, and works only on Windows.</summary>
public sealed class WindowsSignInTests : IDisposable
{
    private const string OnlyOnWindows = "Windows sign-in is available only on Windows";
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();
    private readonly FakeSecretStore secrets = new();

    public WindowsSignInTests() => workspace.Script("a.sql", "select 1");

    public void Dispose() => workspace.Dispose();

    [Fact]
    public void The_sign_in_method_is_kept_with_the_connection()
    {
        workspace.Runner(target).AddConnection("Dev", "sql01", "", "AppDb", signIn: SignIn.Windows);

        Assert.Equal(SignIn.Windows, workspace.Runner(target).Connections().Single().SignIn);
    }

    [Fact]
    public void Editing_a_connection_can_change_its_sign_in_to_a_SQL_login()
    {
        var connection = workspace.Runner(target).AddConnection("Dev", "sql01", "", "AppDb", signIn: SignIn.Windows);

        workspace.Runner(target).UpdateConnection(connection with { Login = "deployer", SignIn = SignIn.SqlLogin });

        var saved = workspace.Runner(target).Connections().Single();
        Assert.Equal((SignIn.SqlLogin, "deployer"), (saved.SignIn, saved.Login));
        Assert.Null(saved.Warning);
    }

    [Fact]
    public void Changing_to_windows_sign_in_deletes_the_remembered_password()
    {
        var runner = workspace.Runner(target, secrets: secrets);
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        runner.RememberPassword(connection.Id, "s3cret");

        var saved = runner.UpdateConnection(runner.Connections().Single() with { SignIn = SignIn.Windows, Login = "" }, "typed");

        Assert.False(saved.PasswordRemembered);
    }

    [Fact]
    public async Task On_Windows_windows_sign_in_starts_as_the_signed_in_user_without_a_password()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows sign-in is available only on Windows.");
        var (runner, job) = WindowsSignInJob();

        var execution = await runner.Start(job.Id, new FakePassPrompts { OnAskPassword = _ => throw new InvalidOperationException("The password was asked for.") }).Completion;

        Assert.Equal(ExecutionResult.Succeeded, execution!.Result);
        Assert.Equal(new Target("sql01", "AppDb", "", "", SignIn: SignIn.Windows), Assert.Single(target.Executed).Target);
        Assert.Null(runner.Connections().Single().Warning);
    }

    [Fact]
    public async Task On_macOS_and_Linux_windows_sign_in_shows_a_warning_and_cannot_start_or_test()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows sign-in works on Windows.");
        var (runner, job) = WindowsSignInJob();

        var error = await Assert.ThrowsAsync<TargetConnectionException>(() => runner.Start(job.Id, new FakePassPrompts()).Completion);

        Assert.Equal(OnlyOnWindows, error.Message);
        Assert.Equal(OnlyOnWindows, runner.Connections().Single().Warning);
        Assert.Equal(OnlyOnWindows, await runner.TestConnectionAsync(new Target("sql01", "AppDb", "", "", SignIn: SignIn.Windows)));
        Assert.Empty(target.Executed);
    }

    private (ScriptRunner Runner, Job Job) WindowsSignInJob()
    {
        var runner = workspace.Runner(target);
        var connection = runner.AddConnection("Dev", "sql01", "", "AppDb", signIn: SignIn.Windows);
        return (runner, runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder));
    }
}

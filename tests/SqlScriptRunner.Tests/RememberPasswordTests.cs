using System.Text;
using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests;

/// <summary>US-12: Remember password for a Connection with a SQL login (ADR-0002).</summary>
public sealed class RememberPasswordTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new();
    private readonly FakeSecretStore secrets = new();

    public RememberPasswordTests() => workspace.Script("a.sql", "select 1");

    public void Dispose() => workspace.Dispose();

    [Fact]
    public async Task A_remembered_password_is_used_without_asking()
    {
        var (runner, connection, job) = DevJob();

        runner.RememberPassword(connection.Id, "s3cret");
        var execution = await workspace.Runner(target, secrets: secrets).Start(job.Id, NotAsked).Completion;

        Assert.Equal(ExecutionResult.Succeeded, execution!.Result);
        Assert.Equal("s3cret", Assert.Single(target.Executed).Target.Password);
    }

    [Fact]
    public void A_remembered_password_is_not_stored_in_plain_text()
    {
        var (runner, connection, _) = DevJob();

        runner.RememberPassword(connection.Id, "Ssr_Pa55!");

        Assert.DoesNotContain("Ssr_Pa55!", Encoding.UTF8.GetString(File.ReadAllBytes(workspace.DatabasePath)));
    }

    [Fact]
    public async Task A_password_that_cannot_be_decrypted_is_asked_for_again()
    {
        var (runner, connection, job) = DevJob();
        runner.RememberPassword(connection.Id, "s3cret");
        var otherMachine = workspace.Runner(target, secrets: new FakeSecretStore("other-machine:"));

        await otherMachine.Start(job.Id, new FakePassPrompts("typed")).Completion;

        Assert.Equal("typed", Assert.Single(target.Executed).Target.Password);
    }

    [Fact]
    public async Task Without_a_secret_store_a_remembered_password_is_asked_for_again()
    {
        var (runner, connection, job) = DevJob();
        runner.RememberPassword(connection.Id, "s3cret");

        await workspace.Runner(target).Start(job.Id, new FakePassPrompts("typed")).Completion;

        Assert.Equal("typed", Assert.Single(target.Executed).Target.Password);
        Assert.False(workspace.Runner(target).CanRememberPasswords);
        Assert.Throws<InvalidOperationException>(() => workspace.Runner(target).RememberPassword(connection.Id, "s3cret"));
    }

    [Fact]
    public async Task A_forgotten_password_is_asked_for_again()
    {
        var (runner, connection, job) = DevJob();
        runner.RememberPassword(connection.Id, "s3cret");

        runner.ForgetPassword(connection.Id);
        await runner.Start(job.Id, new FakePassPrompts("typed")).Completion;

        Assert.Equal("typed", Assert.Single(target.Executed).Target.Password);
    }

    [Fact]
    public void Remember_password_is_off_for_a_new_connection_and_follows_remember_and_forget()
    {
        var (runner, connection, _) = DevJob();
        bool Remembered() => workspace.Runner(target, secrets: secrets).Connections().Single().PasswordRemembered;

        Assert.False(connection.PasswordRemembered);
        Assert.False(Remembered());
        runner.RememberPassword(connection.Id, "s3cret");
        Assert.True(Remembered());
        runner.ForgetPassword(connection.Id);
        Assert.False(Remembered());
    }

    [Fact]
    public async Task Saving_a_connection_with_remember_and_a_password_remembers_it()
    {
        var (runner, connection, job) = DevJob();

        var saved = runner.UpdateConnection(connection with { PasswordRemembered = true }, "s3cret");
        await runner.Start(job.Id, NotAsked).Completion;

        Assert.True(saved.PasswordRemembered);
        Assert.Equal("s3cret", Assert.Single(target.Executed).Target.Password);
    }

    [Fact]
    public void Saving_a_connection_with_remember_and_no_password_keeps_the_remembered_one()
    {
        var (runner, connection, _) = DevJob();
        runner.RememberPassword(connection.Id, "s3cret");

        var saved = runner.UpdateConnection(runner.Connections().Single() with { Server = "sql02" }, "");

        Assert.True(saved.PasswordRemembered);
    }

    [Fact]
    public void Saving_a_connection_with_remember_cleared_deletes_the_saved_password()
    {
        var (runner, connection, _) = DevJob();
        runner.RememberPassword(connection.Id, "s3cret");

        var saved = runner.UpdateConnection(runner.Connections().Single() with { PasswordRemembered = false });

        Assert.False(saved.PasswordRemembered);
        Assert.False(workspace.Runner(target, secrets: secrets).Connections().Single().PasswordRemembered);
    }

    private static FakePassPrompts NotAsked => new() { OnAskPassword = _ => throw new InvalidOperationException("The password was asked for.") };

    private (ScriptRunner Runner, Connection Connection, Job Job) DevJob()
    {
        var runner = workspace.Runner(target, secrets: secrets);
        var connection = runner.AddConnection("Dev", "sql01", "deployer", "AppDb");
        return (runner, connection, runner.AddJob("Release 43", connection.Id, "AppDb", workspace.ScriptFolder));
    }
}

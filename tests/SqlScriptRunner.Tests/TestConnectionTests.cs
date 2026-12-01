using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests;

public sealed class TestConnectionTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly FakeTargetDatabase target = new() { ConnectError = t => t.Password == "s3cret" ? null : "Login failed for user 'deployer'." };

    public void Dispose() => workspace.Dispose();

    [Fact]
    public async Task Test_connection_uses_the_typed_password()
    {
        var runner = workspace.Runner(target);

        Assert.Null(await runner.TestConnectionAsync(new Target("sql01", "AppDb", "deployer", "s3cret")));
    }

    [Fact]
    public async Task A_failed_test_connection_gives_the_reason()
    {
        var runner = workspace.Runner(target);

        Assert.Equal("Login failed for user 'deployer'.", await runner.TestConnectionAsync(new Target("sql01", "AppDb", "deployer", "wrong")));
    }
}

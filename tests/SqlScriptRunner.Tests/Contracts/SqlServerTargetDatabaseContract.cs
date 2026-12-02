using Microsoft.Data.SqlClient;
using SqlScriptRunner.Core;
using SqlScriptRunner.SqlServer;

namespace SqlScriptRunner.Tests.Contracts;

/// <summary>Runs the contract against a real SQL Server. Skips when SSR_TEST_SQLSERVER is not set.</summary>
public sealed class SqlServerTargetDatabaseContract : TargetDatabaseContract, IClassFixture<SqlServerFixture>
{
    private readonly SqlServerFixture fixture;

    public SqlServerTargetDatabaseContract(SqlServerFixture fixture)
    {
        Assert.SkipWhen(SqlServerFixture.Server is null, $"Set {SqlServerFixture.Variable} to run the SQL Server contract suite.");
        this.fixture = fixture;
    }

    protected override ITargetDatabase Database => new SqlServerTargetDatabase(fixture.Template);

    protected override Target ValidTarget =>
        new(fixture.Template.DataSource, fixture.DatabaseName, fixture.Template.UserID, fixture.Template.Password);
}

/// <summary>The Trust server certificate option against a real SQL Server with a self-signed certificate. Skips when SSR_TEST_SQLSERVER is not set.</summary>
public sealed class SqlServerCertificateTests : IClassFixture<SqlServerFixture>
{
    private readonly SqlServerFixture fixture;

    public SqlServerCertificateTests(SqlServerFixture fixture)
    {
        Assert.SkipWhen(SqlServerFixture.Server is null, $"Set {SqlServerFixture.Variable} to run the SQL Server contract suite.");
        this.fixture = fixture;
    }

    [Fact]
    public async Task A_self_signed_certificate_connects_only_when_the_target_trusts_it()
    {
        var database = new SqlServerTargetDatabase(new SqlConnectionStringBuilder(fixture.Template.ConnectionString)
            { TrustServerCertificate = false, Encrypt = SqlConnectionEncryptOption.Mandatory });
        var target = new Target(fixture.Template.DataSource, fixture.DatabaseName, fixture.Template.UserID, fixture.Template.Password);

        await Assert.ThrowsAsync<TargetConnectionException>(() => database.ConnectAsync(target));
        await using var session = await database.ConnectAsync(target with { TrustServerCertificate = true });
    }
}

/// <summary>Creates a throwaway database for one test class and drops it afterwards.</summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    public const string Variable = "SSR_TEST_SQLSERVER";

    public static string? Server => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } s ? s : null;

    public SqlConnectionStringBuilder Template { get; } = new(Server ?? "");

    public string DatabaseName { get; } = "ssr_contract_" + Guid.NewGuid().ToString("N");

    public async ValueTask InitializeAsync()
    {
        if (Server is not null) await ExecuteOnMasterAsync($"create database [{DatabaseName}]");
    }

    public async ValueTask DisposeAsync()
    {
        if (Server is null) return;
        SqlConnection.ClearAllPools();
        await ExecuteOnMasterAsync($"alter database [{DatabaseName}] set single_user with rollback immediate; drop database [{DatabaseName}]");
    }

    private async Task ExecuteOnMasterAsync(string sql)
    {
        await using var connection = new SqlConnection(new SqlConnectionStringBuilder(Template.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>
/// Windows sign-in against a real SQL Server, such as LocalDB. Skips unless SSR_TEST_WINDOWS_SQLSERVER is set on Windows.
/// The check that SUSER_SNAME() is the Windows user makes sure that a SQL login cannot pass it.
/// </summary>
public sealed class SqlServerWindowsSignInContract
{
    public const string Variable = "SSR_TEST_WINDOWS_SQLSERVER";

    [Fact]
    public async Task Windows_sign_in_connects_as_the_user_who_is_signed_in_to_Windows()
    {
        var server = Environment.GetEnvironmentVariable(Variable);
        Assert.SkipWhen(string.IsNullOrEmpty(server) || !OperatingSystem.IsWindows(),
            $@"Set {Variable} on Windows, for example to (localdb)\MSSQLLocalDB, to run this test.");
        // LocalDB can take 30 s to start on the first connection.
        var database = new SqlServerTargetDatabase(new SqlConnectionStringBuilder { TrustServerCertificate = true, ConnectTimeout = 90 });

        await using var session = await database.ConnectAsync(new Target(server!, "master", "", "", SignIn: SignIn.Windows));

        Assert.Equal($@"{Environment.UserDomainName}\{Environment.UserName}", (await session.IdentityAsync()).Login, ignoreCase: true);
    }
}

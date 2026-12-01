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

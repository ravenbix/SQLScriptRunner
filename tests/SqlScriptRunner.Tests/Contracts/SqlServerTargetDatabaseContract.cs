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

/// <summary>Sessions and time limits against a real SQL Server. Skips when SSR_TEST_SQLSERVER is not set.</summary>
public sealed class SqlServerSessionTests : IClassFixture<SqlServerFixture>
{
    private readonly SqlServerFixture fixture;

    public SqlServerSessionTests(SqlServerFixture fixture)
    {
        Assert.SkipWhen(SqlServerFixture.Server is null, $"Set {SqlServerFixture.Variable} to run the SQL Server contract suite.");
        this.fixture = fixture;
    }

    private Target Target => new(fixture.Template.DataSource, fixture.DatabaseName, fixture.Template.UserID, fixture.Template.Password);

    [Fact]
    public async Task Each_session_is_its_own_database_session()
    {
        var database = new SqlServerTargetDatabase(fixture.Template);
        await using var first = await database.ConnectAsync(Target);
        await using var second = await database.ConnectAsync(Target);

        Assert.Null(await first.ExecuteBatchAsync("create table #mine (x int);"));

        // A temporary table belongs to the session that created it.
        Assert.Contains("#mine", (await second.ExecuteBatchAsync("select x from #mine;"))?.Message);
        Assert.Null(await first.ExecuteBatchAsync("select x from #mine;"));
    }

    [Fact]
    public async Task A_batch_has_no_time_limit_even_when_the_connection_sets_one()
    {
        // The connection's own command timeout is 1 second; the batch takes 3.
        var database = new SqlServerTargetDatabase(new SqlConnectionStringBuilder(fixture.Template.ConnectionString) { CommandTimeout = 1 });
        await using var session = await database.ConnectAsync(Target);

        Assert.Null(await session.ExecuteBatchAsync("waitfor delay '00:00:03';"));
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

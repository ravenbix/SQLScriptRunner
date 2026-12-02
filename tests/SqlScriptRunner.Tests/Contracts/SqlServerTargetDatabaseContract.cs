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

/// <summary>Where a Script's error happened, as SQL Server reports it. Skips when SSR_TEST_SQLSERVER is not set.</summary>
public sealed class SqlServerErrorLineTests : IClassFixture<SqlServerFixture>, IDisposable
{
    private readonly SqlServerFixture fixture;
    private readonly TempWorkspace workspace;

    public SqlServerErrorLineTests(SqlServerFixture fixture)
    {
        Assert.SkipWhen(SqlServerFixture.Server is null, $"Set {SqlServerFixture.Variable} to run the SQL Server contract suite.");
        this.fixture = fixture;
        workspace = new();
    }

    public void Dispose() => workspace.Dispose();

    [Fact]
    public async Task An_error_in_the_procedure_that_the_batch_creates_gives_the_line_in_the_file()
    {
        var error = await RunAsync(
            "create table dbo.Orders (id int)\nGO\n\ncreate procedure dbo.LoadOrders as\nbegin\n  select missing_column from dbo.Orders\nend\nGO\n");

        Assert.StartsWith("Line 6 (batch 2): Invalid column name 'missing_column'.", error);
    }

    [Fact]
    public async Task An_error_in_a_called_procedure_gives_the_batch_the_procedure_and_its_line()
    {
        var error = await RunAsync(
            "create procedure dbo.CheckOrders as\nbegin\n  raiserror('Check failed', 16, 1);\nend\nGO\nselect 1\nexec dbo.CheckOrders\n");

        Assert.Equal("Batch 2, in `dbo.CheckOrders`, line 3: Check failed", error);
    }

    [Fact]
    public async Task An_error_past_the_end_of_the_batch_is_inside_dynamic_SQL()
    {
        var error = await RunAsync(
            "select 1\nGO\ndeclare @sql nvarchar(max) = replicate(nchar(10), 40) + N'raiserror(''Dynamic failed'', 16, 1)';\nexec (@sql);\n");

        Assert.Equal("Batch 2, line 41 (inside dynamic SQL): Dynamic failed", error);
    }

    private async Task<string?> RunAsync(string script)
    {
        workspace.Script("a.sql", script);
        var runner = workspace.Runner(new SqlServerTargetDatabase(fixture.Template));
        var connection = runner.AddConnection("Contract", fixture.Template.DataSource, fixture.Template.UserID, fixture.DatabaseName);
        var job = runner.AddJob("Error lines", connection.Id, fixture.DatabaseName, workspace.ScriptFolder);
        var execution = await runner.StartAsync(job.Id, TempWorkspace.Password(fixture.Template.Password));
        return execution!.Scripts[0].Error;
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

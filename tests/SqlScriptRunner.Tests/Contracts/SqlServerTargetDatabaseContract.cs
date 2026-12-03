using Microsoft.Data.SqlClient;
using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;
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
        var execution = await runner.Start(job.Id, new FakePassPrompts(fixture.Template.Password)).Completion;
        return execution!.Scripts[0].Error;
    }
}

/// <summary>When a Script fails and what stays committed, against a real SQL Server. Skips when SSR_TEST_SQLSERVER is not set.</summary>
public sealed class SqlServerScriptFailureTests : IClassFixture<SqlServerFixture>, IDisposable
{
    private readonly SqlServerFixture fixture;
    private readonly TempWorkspace workspace;

    public SqlServerScriptFailureTests(SqlServerFixture fixture)
    {
        Assert.SkipWhen(SqlServerFixture.Server is null, $"Set {SqlServerFixture.Variable} to run the SQL Server contract suite.");
        this.fixture = fixture;
        workspace = new();
    }

    public void Dispose() => workspace.Dispose();

    [Fact]
    public async Task A_batch_error_with_severity_11_fails_the_script_and_its_later_batches_do_not_run()
    {
        var table = Table();
        var script = await RunAsync(
            $"raiserror('Only information', 10, 1)\nGO\ncreate table dbo.{table} (x int)\nGO\nraiserror('Deploy check failed', 11, 1)\nGO\ndrop table dbo.{table}\n");

        Assert.Equal((ScriptStatus.Failed, "Line 5 (batch 3): Deploy check failed"), (script.Status, script.Error));
        // The batch before the error stays committed, and the one after it did not run.
        Assert.Equal(0, await CountAsync(table));
    }

    [Fact]
    public async Task A_failed_script_that_leaves_a_transaction_open_is_rolled_back_and_earlier_batches_stay_committed()
    {
        var table = Table();
        var script = await RunAsync(
            $"create table dbo.{table} (x int)\nGO\nbegin transaction\ninsert dbo.{table} values (1)\nGO\nraiserror('Deploy check failed', 16, 1)\n");

        Assert.Equal((ScriptStatus.Failed, "Line 6 (batch 3): Deploy check failed"), (script.Status, script.Error));
        Assert.Equal(0, await CountAsync(table));
    }

    [Fact]
    public async Task A_script_that_leaves_a_transaction_open_is_rolled_back_and_fails()
    {
        var table = Table();
        var script = await RunAsync($"create table dbo.{table} (x int)\nGO\nbegin transaction\ninsert dbo.{table} values (1)\n");

        Assert.Equal((ScriptStatus.Failed, "Script left a transaction open; rolled back"), (script.Status, script.Error));
        Assert.Equal(0, await CountAsync(table));
    }

    [Fact]
    public async Task Force_stop_cancels_the_running_batch_on_the_server_and_rolls_back_its_transaction()
    {
        var table = Table();
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var script = await RunAsync($"create table dbo.{table} (x int)\nGO\nbegin transaction\ninsert dbo.{table} values (1)\nwaitfor delay '00:01:00'\n",
            (pass, execution) =>
            {
                if (execution.Scripts[0].Status != ScriptStatus.Running) return;
                // Long enough for the waitfor batch to start on the server.
                _ = Task.Delay(TimeSpan.FromSeconds(2)).ContinueWith(_ => pass.ForceStop(), TaskScheduler.Default);
            });

        Assert.Equal((ScriptStatus.Failed, Script.ForceStopped), (script.Status, script.Error));
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(30), $"The batch was not cancelled: it took {elapsed.Elapsed}.");
        Assert.Equal(0, await CountAsync(table));
    }

    private static string Table() => "failure_" + Guid.NewGuid().ToString("N");

    private async Task<Script> RunAsync(string sql, Action<ActivePass, Execution>? onReport = null)
    {
        workspace.Script("a.sql", sql);
        var runner = workspace.Runner(new SqlServerTargetDatabase(fixture.Template));
        var connection = runner.AddConnection("Contract", fixture.Template.DataSource, fixture.Template.UserID, fixture.DatabaseName);
        var job = runner.AddJob("Failure", connection.Id, fixture.DatabaseName, workspace.ScriptFolder);
        FakePassPrompts prompts = null!;
        prompts = new FakePassPrompts(fixture.Template.Password) { OnReport = execution => onReport?.Invoke(prompts.Pass, execution) };
        return (await prompts.Started(runner.Start(job.Id, prompts)).Completion)!.Scripts[0];
    }

    /// <summary>The rows in the table, read in a new session. A transaction left open would hold a lock, so the read times out.</summary>
    private async Task<int> CountAsync(string table)
    {
        await using var connection = new SqlConnection(
            new SqlConnectionStringBuilder(fixture.Template.ConnectionString) { InitialCatalog = fixture.DatabaseName }.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand($"set lock_timeout 5000; select count(*) from dbo.{table};", connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }
}

/// <summary>A Validation against a real SQL Server executes nothing (ADR-0003). Skips when SSR_TEST_SQLSERVER is not set.</summary>
public sealed class SqlServerValidationTests : IClassFixture<SqlServerFixture>, IDisposable
{
    private readonly SqlServerFixture fixture;
    private readonly TempWorkspace workspace;

    public SqlServerValidationTests(SqlServerFixture fixture)
    {
        Assert.SkipWhen(SqlServerFixture.Server is null, $"Set {SqlServerFixture.Variable} to run the SQL Server contract suite.");
        this.fixture = fixture;
        workspace = new();
    }

    public void Dispose() => workspace.Dispose();

    [Fact]
    public async Task A_validation_executes_nothing_also_for_a_script_that_turns_parseonly_off()
    {
        var table = "validate_" + Guid.NewGuid().ToString("N");
        workspace.Script("1_create.sql", $"create table dbo.{table}_1 (x int)\nGO\ninsert dbo.{table}_1 values (1)\n");
        workspace.Script("2_off.sql", $"set parseonly off\ncreate table dbo.{table}_2 (x int)\n");
        workspace.Script("3_off_alone.sql", $"SET PARSEONLY OFF\nGO\ncreate table dbo.{table}_3 (x int)\n");
        workspace.Script("4_syntax.sql", $"create table dbo.{table}_4 (x int)\nGO\n\nselec * from dbo.{table}_4\n");
        workspace.Script("5_last.sql", $"create table dbo.{table}_5 (x int)\n");
        var runner = workspace.Runner(new SqlServerTargetDatabase(fixture.Template));
        var connection = runner.AddConnection("Contract", fixture.Template.DataSource, fixture.Template.UserID, fixture.DatabaseName);
        var job = runner.AddJob("Validate", connection.Id, fixture.DatabaseName, workspace.ScriptFolder);

        var validation = await runner.ValidateAsync(job.Id, new FakePassPrompts(fixture.Template.Password));

        await using var check = new SqlConnection(
            new SqlConnectionStringBuilder(fixture.Template.ConnectionString) { InitialCatalog = fixture.DatabaseName }.ConnectionString);
        await check.OpenAsync();
        await using var command = new SqlCommand($"select count(*) from sys.tables where name like '{table}%';", check);
        Assert.Equal(0, (int)(await command.ExecuteScalarAsync())!);
        Assert.Equal([true, false, false, false, true], validation!.Scripts.Select(s => s.IsValid));
        Assert.StartsWith("Line 1 (batch 1): PARSEONLY", validation.Scripts[1].Error);
        Assert.StartsWith("Line 1 (batch 1): PARSEONLY", validation.Scripts[2].Error);
        Assert.StartsWith("Line 4 (batch 2): Incorrect syntax", validation.Scripts[3].Error);
    }
}

/// <summary>Several Jobs on the same database at once, against a real SQL Server. Skips when SSR_TEST_SQLSERVER is not set.</summary>
public sealed class SqlServerSeveralJobsTests : IClassFixture<SqlServerFixture>, IDisposable
{
    private readonly SqlServerFixture fixture;
    private readonly TempWorkspace workspace;

    public SqlServerSeveralJobsTests(SqlServerFixture fixture)
    {
        Assert.SkipWhen(SqlServerFixture.Server is null, $"Set {SqlServerFixture.Variable} to run the SQL Server contract suite.");
        this.fixture = fixture;
        workspace = new();
    }

    public void Dispose() => workspace.Dispose();

    [Fact]
    public async Task A_second_job_on_the_same_database_warns_with_the_reported_target_and_runs_while_the_first_one_runs()
    {
        workspace.Script("slow/a.sql", "waitfor delay '00:00:05'");
        workspace.Script("quick/a.sql", "select 1");
        var runner = workspace.Runner(new SqlServerTargetDatabase(fixture.Template));
        var connection = runner.AddConnection("Contract", fixture.Template.DataSource, fixture.Template.UserID, fixture.DatabaseName);
        var slow = runner.AddJob("Slow", connection.Id, fixture.DatabaseName, Path.Combine(workspace.ScriptFolder, "slow"));
        var quick = runner.AddJob("Quick", connection.Id, fixture.DatabaseName, Path.Combine(workspace.ScriptFolder, "quick"));
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowPrompts = new FakePassPrompts(fixture.Template.Password)
        {
            OnReport = e => { if (e.Scripts[0].Status == ScriptStatus.Running) running.TrySetResult(); },
        };
        var first = slowPrompts.Started(runner.Start(slow.Id, slowPrompts)).Completion;
        await running.Task.WaitAsync(TimeSpan.FromSeconds(30));
        string? warning = null;

        var second = await runner.Start(quick.Id, new FakePassPrompts(fixture.Template.Password)
        {
            OnConfirmSameTarget = w => Task.FromResult((warning = w) is not null),
        }).Completion;

        Assert.Equal(ExecutionResult.Succeeded, second!.Result);
        Assert.False(first.IsCompleted);
        var pass = second.Passes[0];
        Assert.Equal($"The Job Slow has a Pass in progress on the same Target, {pass.ServerName}, {fixture.DatabaseName}.", warning);
        Assert.Equal(ExecutionResult.Succeeded, (await first)!.Result);
    }
}

/// <summary>Creates a throwaway database for one test class and drops it afterwards.</summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    public const string Variable = "SSR_TEST_SQLSERVER";

    public static string? Server => Setting(Variable);

    /// <summary>The environment variable, else the value in the gitignored .env next to SqlScriptRunner.slnx; null when neither is set.</summary>
    public static string? Setting(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } s ? s : DotEnv.GetValueOrDefault(name) is { Length: > 0 } d ? d : null;

    private static readonly Dictionary<string, string> DotEnv = ReadDotEnv();

    // NAME=value lines; '#' starts a comment line. No quotes or escapes: a connection string is written as it is.
    private static Dictionary<string, string> ReadDotEnv()
    {
        var values = new Dictionary<string, string>();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "SqlScriptRunner.slnx"))) root = root.Parent;
        var path = root is null ? null : Path.Combine(root.FullName, ".env");
        if (path is null || !File.Exists(path)) return values;
        foreach (var line in File.ReadAllLines(path).Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#' && l.Contains('=')))
        {
            var parts = line.Split('=', 2);
            values[parts[0].Trim()] = parts[1].Trim();
        }
        return values;
    }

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
        var server = SqlServerFixture.Setting(Variable);
        Assert.SkipWhen(string.IsNullOrEmpty(server) || !OperatingSystem.IsWindows(),
            $@"Set {Variable} on Windows, for example to (localdb)\MSSQLLocalDB, to run this test.");
        // LocalDB can take 30 s to start on the first connection.
        var database = new SqlServerTargetDatabase(new SqlConnectionStringBuilder { TrustServerCertificate = true, ConnectTimeout = 90 });

        await using var session = await database.ConnectAsync(new Target(server!, "master", "", "", SignIn: SignIn.Windows));

        Assert.Equal($@"{Environment.UserDomainName}\{Environment.UserName}", (await session.IdentityAsync()).Login, ignoreCase: true);
    }
}

using Microsoft.Data.SqlClient;
using SqlScriptRunner.Core;
using SqlScriptRunner.SqlServer;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests.Contracts;

/// <summary>
/// Imports samples/sample-jobs.json and runs its Jobs against a real SQL Server. Skips when SSR_TEST_SQLSERVER is not set. The tests
/// share the ssr_sample database, so they are in one class and run one at a time. They drop ssr_sample at the end.
/// </summary>
public sealed class SampleJobsTests : IAsyncDisposable
{
    public const string StressVariable = "SSR_TEST_STRESS";

    private readonly TempWorkspace workspace = new();
    private readonly SqlConnectionStringBuilder template = new(SqlServerFixture.Server ?? "");
    private readonly ScriptRunner runner;
    private readonly Dictionary<string, Job> jobs;

    public SampleJobsTests()
    {
        Assert.SkipWhen(SqlServerFixture.Server is null, $"Set {SqlServerFixture.Variable} to run the sample Job tests.");
        runner = workspace.Runner(new SqlServerTargetDatabase(template));
        var file = ScriptRunner.ReadExport(Path.Combine(AppContext.BaseDirectory, "samples", "sample-jobs.json"));
        jobs = runner.Import(file, new(file.Jobs.Select(j => j.Id).ToList(), [], [])).ToDictionary(j => j.Name);
        var connection = runner.Connections().Single();
        runner.UpdateConnection(connection with { Server = template.DataSource, Login = template.UserID });
    }

    public async ValueTask DisposeAsync()
    {
        workspace.Dispose();
        if (SqlServerFixture.Server is null) return;
        SqlConnection.ClearAllPools();
        await QueryAsync("master",
            "if db_id(N'ssr_sample') is not null begin alter database ssr_sample set single_user with rollback immediate; drop database ssr_sample end");
    }

    [Fact]
    public void Every_sample_job_folder_exists_and_the_jobs_whose_scripts_depend_on_each_other_run_one_at_a_time()
    {
        Assert.Equal(1, jobs["Setup test database"].Overrides.Threads);
        Assert.Equal(1, jobs["Build sample schema"].Overrides.Threads);
        Assert.Equal(["Build sample schema", "Setup test database", "Stress test: mixed results"], jobs.Keys.Order());
        Assert.All(jobs.Values, j => Assert.True(Directory.Exists(j.Folder), j.Folder));
    }

    [Fact]
    public async Task Setup_then_build_sample_schema_succeeds_in_order_and_stores_the_data()
    {
        await RunAsync("Setup test database");

        var execution = await RunAsync("Build sample schema");

        Assert.All(execution.Scripts, s => Assert.True(s.Status == ScriptStatus.Succeeded, $"{s.Path}: {s.Status}, {s.Error}"));
        Assert.Equal(ExecutionResult.Succeeded, execution.Result);
        Assert.Equal([
            "01_schema/01_customers_and_products.sql", "01_schema/02_orders.sql", "01_schema/03_notes_and_audit_log.sql",
            "02_programmability/01_order_total_view.sql", "02_programmability/02_add_order_procedure.sql",
            "03_data/01_customers.sql", "03_data/02_products.sql", "03_data/03_orders.sql", "03_data/04_audit_log.sql",
        ], execution.Scripts.Select(s => s.Path.Replace('\\', '/')));
        Assert.Contains("Added 3 customers.", execution.Scripts[5].Messages);
        Assert.Equal(3, await QueryAsync("ssr_sample", "select count(*) from dbo.AuditLog"));
        Assert.Equal(3, await QueryAsync("ssr_sample", "select count(*) from dbo.OrderTotal"));
        Assert.Equal(1, await QueryAsync("ssr_sample", "select count(*) from dbo.Note where Body like N'%' + nchar(10) + N'GO' + nchar(10) + N'%'"));
        Assert.Equal(1, await QueryAsync("ssr_sample", "select count(*) from dbo.Customer where Name = N'Zoë Lefèvre' and City = N'Montréal'"));
    }

    [Fact]
    public async Task Every_build_sample_schema_script_is_valid()
    {
        await RunAsync("Setup test database");

        var validation = await runner.ValidateAsync(jobs["Build sample schema"].Id, new FakePassPrompts(template.Password));

        Assert.Equal(9, validation!.Valid);
        Assert.Equal(0, validation.Invalid);
    }

    [Fact]
    public async Task Stress_test_results_match_the_file_names_and_a_resume_fixes_only_the_retry_scripts()
    {
        Assert.SkipUnless(SqlServerFixture.Setting(StressVariable) == "1", $"Set {StressVariable}=1 to run the Stress Job test. It takes more than a minute.");
        await RunAsync("Setup test database");

        var first = await RunAsync("Stress test: mixed results");
        var execution = await runner.Resume(first.Id, new FakePassPrompts(template.Password)).Completion;

        Assert.Equal(120, first.Scripts.Count);
        Assert.All(first.Scripts, s => Assert.Equal(s.Path.Contains("_ok") ? ScriptStatus.Succeeded : ScriptStatus.Failed, s.Status));
        Assert.All(execution!.Scripts, s => Assert.Equal(s.Path.Contains("_fail_") ? ScriptStatus.Failed : ScriptStatus.Succeeded, s.Status));
        Assert.Contains(first.Scripts, s => s.Error == "Script left a transaction open; rolled back");
    }

    private async Task<Execution> RunAsync(string job)
    {
        var execution = await runner.Start(jobs[job].Id, new FakePassPrompts(template.Password)).Completion;
        Assert.NotNull(execution);
        return execution;
    }

    private async Task<int> QueryAsync(string database, string sql)
    {
        await using var connection = new SqlConnection(new SqlConnectionStringBuilder(template.ConnectionString) { InitialCatalog = database }.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        return await command.ExecuteScalarAsync() is int count ? count : 0;
    }
}

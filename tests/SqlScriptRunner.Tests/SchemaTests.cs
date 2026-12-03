using Microsoft.Data.Sqlite;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests;

public sealed class SchemaTests : IDisposable
{
    private readonly TempWorkspace workspace = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public void One_initial_migration_creates_the_full_version_1_schema()
    {
        workspace.Runner(new FakeTargetDatabase());

        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = workspace.DatabasePath, Pooling = false }.ToString());
        db.Open();
        using var version = db.CreateCommand();
        version.CommandText = "pragma user_version";
        Assert.Equal(1L, version.ExecuteScalar());
        using var columns = db.CreateCommand();
        columns.CommandText = """
            select m.name || '.' || c.name from sqlite_master m join pragma_table_info(m.name) c
            where m.type = 'table' order by m.name, c.cid
            """;
        using var reader = columns.ExecuteReader();
        var schema = new List<string>();
        while (reader.Read()) schema.Add(reader.GetString(0));
        Assert.Equal(
        [
            "attempt.execution_id", "attempt.ordinal", "attempt.pass", "attempt.status", "attempt.error", "attempt.reason", "attempt.started_at",
            "attempt.duration_ticks", "attempt.messages",
            "connection.id", "connection.name", "connection.server", "connection.sign_in", "connection.login", "connection.default_database",
            "connection.protected_password", "connection.trust_server_certificate", "connection.threads", "connection.stop_on_failure",
            "connection.validate_before_running",
            "exclusion.job_id", "exclusion.path",
            "execution.id", "execution.job_id", "execution.number", "execution.connection_id", "execution.connection_name", "execution.server",
            "execution.sign_in", "execution.login", "execution.trust_server_certificate", "execution.database", "execution.folder",
            "execution.file_pattern", "execution.include_subfolders", "execution.threads", "execution.stop_on_failure",
            "execution.validate_before_running", "execution.result",
            "job.id", "job.name", "job.connection_id", "job.database", "job.folder", "job.file_pattern", "job.include_subfolders",
            "job.threads", "job.stop_on_failure", "job.validate_before_running", "job.last_error", "job.activity",
            "pass.execution_id", "pass.number", "pass.kind", "pass.started_at", "pass.os_user", "pass.server_login", "pass.server_name",
            "pass.database_name", "pass.result",
            "script.execution_id", "script.ordinal", "script.path",
            "settings.id", "settings.threads", "settings.stop_on_failure", "settings.validate_before_running", "settings.appearance",
        ], schema);
    }
}

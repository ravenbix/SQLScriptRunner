using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using SQLScriptRunner.Engine;
using Xunit;

namespace SQLScriptRunner.IntegrationTests;

/// <summary>The server phase of Validate against a real server.</summary>
public sealed class ValidateServerTests : IDisposable
{
    private static readonly string? ConnectionString =
        Environment.GetEnvironmentVariable("SQLSCRIPTRUNNER_TEST_CONNECTION");

    private readonly string _folder = Directory.CreateTempSubdirectory("ssr-validate-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private Job Job => new(1, "Release", _folder, 1);

    private async Task<ValidateReport> ValidateAsync(Func<IExecutorSession, IExecutorSession>? wrap = null)
    {
        var local = Validate.Local(Job, cancel: TestContext.Current.CancellationToken);
        await using var session = await new SqlClientExecutor(_ => ConnectionString!).OpenAsync(new RunTarget(1, "test", "test", null));
        return await Validate.ServerAsync(
            Job, local, wrap?.Invoke(session) ?? session, cancel: TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_SET_PARSEONLY_OFF_Batch_deletes_nothing_during_Validate()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "SQLSCRIPTRUNNER_TEST_CONNECTION is not set.");
        var table = $"tempdb.dbo.ssr_validate_{Guid.NewGuid():N}";
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        async Task<object?> Sql(string text)
        {
            await using var command = new SqlCommand(text, connection);
            return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        }

        await Sql($"CREATE TABLE {table} (i int); INSERT {table} VALUES (1);");
        try
        {
            File.WriteAllText(Path.Combine(_folder, "1.sql"), $"DELETE FROM {table};\nGO\nDELETE FROM {table};");
            // The local phase keeps a PARSEONLY token away from the server. This session sets PARSEONLY off before each
            // Batch of the Script, as a Script would do if the local phase did not see the token.
            ParseOnlyOff? off = null;

            var report = await ValidateAsync(session => off = new ParseOnlyOff(session));

            Assert.True(report.SyntaxChecked);
            Assert.Empty(report.Results);
            Assert.Equal(2, off!.Sent);
            Assert.Equal(1, await Sql($"SELECT COUNT(*) FROM {table}"));
        }
        finally
        {
            await Sql($"DROP TABLE {table}");
        }
    }

    [Fact]
    public async Task The_server_gives_the_syntax_errors_with_the_file_line_and_a_warning_for_a_database_that_is_not_there()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "SQLSCRIPTRUNNER_TEST_CONNECTION is not set.");
        File.WriteAllText(
            Path.Combine(_folder, "1.sql"),
            "SELECT 1;\nGO 3\n\nSELECT 2;\nSELECT FROM;\nGO\nUSE [ssr_no_such_database];\nGO\nSET QUOTED_IDENTIFIER OFF;\nGO\nSELECT 'ok';");
        // This is correct only with QUOTED_IDENTIFIER on. The Script before it sets the option off.
        File.WriteAllText(Path.Combine(_folder, "2.sql"), "SELECT * FROM \"sys\".\"objects\";\nSELECT * FROM dbo.ssr_no_such_table;");

        var report = await ValidateAsync();

        Assert.True(report.SyntaxChecked);
        Assert.Equal(
            [
                (true, "1.sql, Batch 2, error 156", 5, "Incorrect syntax near the keyword 'FROM'."),
                (false, "1.sql, Batch 3, error 911", 7,
                    "Database 'ssr_no_such_database' does not exist or the login has no access. The rest of this Batch was not checked."),
            ],
            report.Results.Select(r => (r.IsError, r.Location.Replace($":{r.Line}", "", StringComparison.Ordinal), r.Line ?? 0, r.Message)));
    }

    /// <summary>Sends <c>SET PARSEONLY OFF</c> before each Batch that is not a SET Batch of Validate.</summary>
    private sealed class ParseOnlyOff(IExecutorSession session) : IExecutorSession
    {
        public int Sent { get; private set; }

        public async Task<IReadOnlyList<ServerError>?> CheckSyntaxAsync(string batch)
        {
            if (!batch.StartsWith("SET ", StringComparison.Ordinal))
            {
                Sent++;
                await session.CheckSyntaxAsync("SET PARSEONLY OFF");
            }

            return await session.CheckSyntaxAsync(batch);
        }

        public Task<ScriptOutcome> RunAsync(ScriptSource script, IMessageSink messages) => throw new NotSupportedException();

        public void Abort() => session.Abort();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

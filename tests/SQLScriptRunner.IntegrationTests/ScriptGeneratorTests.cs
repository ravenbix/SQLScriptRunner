using System;
using System.IO;
using System.Linq;
using Microsoft.Data.SqlClient;
using ScriptGenerator;
using Xunit;

namespace SQLScriptRunner.IntegrationTests;

public class ScriptGeneratorTests
{
    private static readonly string? ConnectionString =
        Environment.GetEnvironmentVariable("SQLSCRIPTRUNNER_TEST_CONNECTION");

    [Fact]
    public void The_Scripts_run_two_times_and_only_the_failing_Script_fails()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "SQLSCRIPTRUNNER_TEST_CONNECTION is not set.");

        var folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            // Script 2 is the only Script that fails. No Script waits: 3 is larger than the count.
            Assert.Equal(0, Generator.Run([folder, "2", "1", "--fail-every", "2"], TextWriter.Null));
            var scripts = Directory.GetFiles(folder, "*.sql", SearchOption.AllDirectories).Order().ToArray();

            using var connection = new SqlConnection(ConnectionString);
            connection.Open();
            for (var run = 1; run <= 2; run++)
            {
                RunBatches(connection, scripts[0]);
                var failure = Assert.Throws<SqlException>(() => RunBatches(connection, scripts[1]));
                Assert.Equal(50000, failure.Number);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // The generator writes each GO alone on its line, so this test needs no Splitter.
    private static void RunBatches(SqlConnection connection, string script)
    {
        foreach (var batch in File.ReadAllText(script).Split("\nGO\n", StringSplitOptions.RemoveEmptyEntries))
        {
            using var command = new SqlCommand(batch, connection);
            command.ExecuteNonQuery();
        }
    }
}

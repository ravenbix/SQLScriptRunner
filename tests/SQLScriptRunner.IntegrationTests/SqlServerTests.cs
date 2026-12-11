using System;
using Microsoft.Data.SqlClient;
using Xunit;

namespace SQLScriptRunner.IntegrationTests;

public class SqlServerTests
{
    // Not set: the tests skip. Set and the server is not reachable: they fail. No probe.
    private static readonly string? ConnectionString =
        Environment.GetEnvironmentVariable("SQLSCRIPTRUNNER_TEST_CONNECTION");

    [Fact]
    public void The_server_answers_a_query()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "SQLSCRIPTRUNNER_TEST_CONNECTION is not set.");

        using var connection = new SqlConnection(ConnectionString);
        connection.Open();
        using var command = new SqlCommand("SELECT 1", connection);

        Assert.Equal(1, command.ExecuteScalar());
    }
}

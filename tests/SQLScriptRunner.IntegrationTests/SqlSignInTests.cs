using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using SQLScriptRunner.Engine;
using Xunit;

namespace SQLScriptRunner.IntegrationTests;

public class SqlSignInTests
{
    private static readonly string? ConnectionString =
        Environment.GetEnvironmentVariable("SQLSCRIPTRUNNER_TEST_CONNECTION");

    /// <summary>The Connection and the password of the test server, from its connection string (a SQL Server login).</summary>
    private static (Connection Connection, string Password) Server(string database = "master")
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "SQLSCRIPTRUNNER_TEST_CONNECTION is not set.");
        var builder = new SqlConnectionStringBuilder(ConnectionString);
        return (
            new Connection(0, "Test", builder.DataSource, database, AuthMode.Sql, builder.UserID, false, null, builder.TrustServerCertificate),
            builder.Password);
    }

    [Fact]
    public async Task A_SQL_Server_login_connects_and_reads_the_database_list_in_name_order()
    {
        // The list does not use the database of the Connection: the user reads the list to find the correct name.
        var (connection, password) = Server("no_such_database_48");

        var databases = await new SqlSignIn().DatabasesAsync(connection, password);

        Assert.Equal(["master", "model", "msdb", "tempdb"], databases.Intersect(["tempdb", "msdb", "model", "master"]));
    }

    [Fact]
    public async Task The_test_connects_to_the_database_of_the_Connection()
    {
        var (connection, password) = Server();

        await new SqlSignIn().TestAsync(connection, password);

        var noDatabase = await Assert.ThrowsAsync<SqlException>(
            () => new SqlSignIn().TestAsync(connection with { Database = "no_such_database_48" }, password));
        Assert.Contains("no_such_database_48", noDatabase.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_login_gives_the_message_of_the_server()
    {
        var (connection, _) = Server();

        var failure = await Assert.ThrowsAsync<SqlException>(() => new SqlSignIn().TestAsync(connection, "not the password"));

        Assert.Equal(18456, failure.Number);
        Assert.Contains("Login failed", failure.Message, StringComparison.Ordinal);
    }
}

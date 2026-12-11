using System;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using SQLScriptRunner.Engine;
using Xunit;

namespace SQLScriptRunner.Engine.Tests;

public class SqlSignInTests
{
    private static readonly Connection SalesUat = new(
        0, "Sales UAT", "sql-uat-02.corp.example", "SalesDb_UAT", AuthMode.Sql, "deploy_uat", false, null, false);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Each_connection_has_no_pool_and_the_Trust_the_server_certificate_value_of_the_Connection(bool trust)
    {
        var builder = new SqlConnectionStringBuilder(
            SqlSignIn.ConnectionString(SalesUat with { TrustServerCertificate = trust }, "secret", onWindows: false));

        Assert.False(builder.Pooling);
        Assert.Equal(trust, builder.TrustServerCertificate);
        Assert.Equal(
            ("sql-uat-02.corp.example", "SalesDb_UAT", "deploy_uat", "secret", false),
            (builder.DataSource, builder.InitialCatalog, builder.UserID, builder.Password, builder.IntegratedSecurity));
    }

    [Fact]
    public void Windows_integrated_uses_the_Windows_account_on_Windows()
    {
        var builder = new SqlConnectionStringBuilder(
            SqlSignIn.ConnectionString(SalesUat with { AuthMode = AuthMode.Windows, Login = null }, null, onWindows: true));

        Assert.True(builder.IntegratedSecurity);
        Assert.False(builder.Pooling);
        Assert.Equal(("", ""), (builder.UserID, builder.Password));
    }

    [Fact]
    public async Task Windows_integrated_fails_with_a_clear_message_where_it_does_not_work()
    {
        var signIn = new SqlSignIn(onWindows: false);
        var connection = SalesUat with { AuthMode = AuthMode.Windows, Login = null };

        var test = await Assert.ThrowsAsync<InvalidOperationException>(() => signIn.TestAsync(connection, null));
        var list = await Assert.ThrowsAsync<InvalidOperationException>(() => signIn.DatabasesAsync(connection, null));

        Assert.Equal("Windows integrated works on Windows only. Change the Authentication of this Connection.", test.Message);
        Assert.Equal(test.Message, list.Message);
    }
}

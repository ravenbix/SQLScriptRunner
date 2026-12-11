using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

namespace SQLScriptRunner.Engine;

/// <summary>
/// The sign-in seam: the connect to the server of a Connection. Replaceable by a fake in tests.
/// A failure is an exception, and its message is for the user.
/// </summary>
public interface ISignIn
{
    /// <summary>Connects to the database of the Connection, then closes the connection.</summary>
    Task TestAsync(Connection connection, string? password);

    /// <summary>The names of the databases of the server, in name order. Does not use the database of the Connection.</summary>
    Task<IReadOnlyList<string>> DatabasesAsync(Connection connection, string? password);
}

/// <summary>The real sign-in. It keeps no password: each call makes and closes its own connection.</summary>
public sealed class SqlSignIn(bool? onWindows = null) : ISignIn
{
    private readonly bool _onWindows = onWindows ?? OperatingSystem.IsWindows();

    /// <summary>The connection string of a Connection. <c>Pooling=false</c>: a pooled connection would keep the sign-in open.</summary>
    public static string ConnectionString(Connection connection, string? password, bool onWindows)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = connection.Server,
            InitialCatalog = connection.Database,
            Pooling = false,
            TrustServerCertificate = connection.TrustServerCertificate,
        };
        switch (connection.AuthMode)
        {
            case AuthMode.Sql:
                builder.UserID = connection.Login ?? "";
                builder.Password = password ?? "";
                break;
            case AuthMode.Windows when onWindows:
                builder.IntegratedSecurity = true;
                break;
            case AuthMode.Windows:
                throw new InvalidOperationException(
                    "Windows integrated works on Windows only. Change the Authentication of this Connection.");
            default:
                // shortcut: Microsoft Entra ID has its own ticket.
                throw new NotSupportedException("This version cannot sign in with Microsoft Entra ID.");
        }

        return builder.ConnectionString;
    }

    public async Task TestAsync(Connection connection, string? password)
    {
        await using var open = await OpenAsync(connection, password).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> DatabasesAsync(Connection connection, string? password)
    {
        // The default database of the login: the database of the Connection can be the name that the user wants to correct.
        // shortcut: a login that can open only one database (a contained user) gets a failure here. Use the database of
        // the Connection as a second try when a user needs it.
        await using var open = await OpenAsync(connection with { Database = "" }, password).ConfigureAwait(false);
        await using var command = new SqlCommand("SELECT name FROM sys.databases ORDER BY name", open);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        var names = new List<string>();
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private async Task<SqlConnection> OpenAsync(Connection connection, string? password)
    {
        var open = new SqlConnection(ConnectionString(connection, password, _onWindows));
        try
        {
            await open.OpenAsync().ConfigureAwait(false);
        }
        catch
        {
            await open.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return open;
    }
}

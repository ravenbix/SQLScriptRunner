using Microsoft.Data.SqlClient;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.SqlServer;

/// <summary>The target database adapter for SQL Server, with a SQL login or Windows sign-in.</summary>
/// <param name="template">Extra connection settings, such as Encrypt. Server, database and sign-in come from the Target.</param>
public sealed class SqlServerTargetDatabase(SqlConnectionStringBuilder? template = null) : ITargetDatabase
{
    public async Task<ITargetSession> ConnectAsync(Target target, CancellationToken cancellationToken = default)
    {
        var builder = new SqlConnectionStringBuilder(template?.ConnectionString ?? "")
        {
            DataSource = target.Server,
            InitialCatalog = target.Database,
        };
        // Windows sign-in uses the user who is signed in to Windows.
        if (target.SignIn == SignIn.Windows) builder.IntegratedSecurity = true;
        else (builder.UserID, builder.Password) = (target.Login, target.Password);
        // Only turns trust on, so a template that trusts the certificate keeps doing so.
        if (target.TrustServerCertificate) builder.TrustServerCertificate = true;
        // Messages and errors up to severity 16 arrive in order, as they happen, instead of at the end of the batch.
        var connection = new SqlConnection(builder.ConnectionString) { FireInfoMessageEventOnUserErrors = true };
        try
        {
            await connection.OpenAsync(cancellationToken);
        }
        catch (SqlException ex)
        {
            await connection.DisposeAsync();
            throw new TargetConnectionException(ex.Message, ex);
        }
        return new Session(connection);
    }

    private sealed class Session(SqlConnection connection) : ITargetSession
    {
        public async Task<BatchFailure?> ExecuteBatchAsync(string sql, Action<string>? onMessage = null, CancellationToken cancellationToken = default)
        {
            var errors = new List<SqlError>();
            void OnInfoMessage(object? sender, SqlInfoMessageEventArgs e)
            {
                foreach (SqlError message in e.Errors)
                {
                    if (message.Class > 10) errors.Add(message);
                    else onMessage?.Invoke(message.Message);
                }
            }

            // The first error says where: its line is in the batch, or in the procedure, function or trigger it names.
            BatchFailure? Failure(SqlException? fatal = null) =>
                errors.Count == 0 && fatal is null ? null : new BatchFailure(
                    string.Join(Environment.NewLine, errors.Select(e => e.Message).Append(fatal?.Message).OfType<string>()),
                    errors.Count > 0 ? errors[0].LineNumber : fatal!.LineNumber,
                    (errors.Count > 0 ? errors[0].Procedure : fatal!.Procedure) is { Length: > 0 } procedure ? procedure : null);

            // A Script has no time limit. Result sets are discarded.
            await using var command = new SqlCommand(sql, connection) { CommandTimeout = 0 };
            command.StatementCompleted += (_, e) =>
                onMessage?.Invoke(e.RecordCount == 1 ? "(1 row affected)" : $"({e.RecordCount} rows affected)");
            connection.InfoMessage += OnInfoMessage;
            try
            {
                await command.ExecuteNonQueryAsync(cancellationToken);
                return Failure();
            }
            catch (SqlException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
            catch (SqlException ex)
            {
                // Severity 17 or higher still throws.
                return Failure(ex);
            }
            finally
            {
                connection.InfoMessage -= OnInfoMessage;
            }
        }

        // shortcut: 3 round trips for each batch; keep PARSEONLY on across batches if Validate over a slow link is too slow.
        public async Task<BatchFailure?> ParseBatchAsync(string sql, CancellationToken cancellationToken = default)
        {
            // Without PARSEONLY on, the batch would execute, so it is not sent.
            if (await ExecuteBatchAsync("set parseonly on;", cancellationToken: cancellationToken) is { } failure) return failure;
            try
            {
                return await ExecuteBatchAsync(sql, cancellationToken: cancellationToken);
            }
            finally
            {
                // Also before the connection goes back to the pool, where a later session would get it parse-only.
                if (connection.State == System.Data.ConnectionState.Open) await ExecuteBatchAsync("set parseonly off;");
            }
        }

        public async Task<bool> RollbackAsync(CancellationToken cancellationToken = default)
        {
            // An error of severity 20 or higher closes the connection, and the server rolls back its transaction.
            if (connection.State != System.Data.ConnectionState.Open) return false;
            await using var command = new SqlCommand("select @@trancount; if @@trancount > 0 rollback;", connection);
            return (int)(await command.ExecuteScalarAsync(cancellationToken))! > 0;
        }

        public async Task<SessionIdentity> IdentityAsync(CancellationToken cancellationToken = default)
        {
            // @@SERVERNAME is null when no local server name is defined.
            await using var command = new SqlCommand("select suser_sname(), isnull(@@servername, ''), db_name();", connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            return new SessionIdentity(reader.GetString(0), reader.GetString(1), reader.GetString(2));
        }

        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }
}

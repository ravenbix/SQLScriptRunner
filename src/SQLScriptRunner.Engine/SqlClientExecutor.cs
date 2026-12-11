using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

namespace SQLScriptRunner.Engine;

/// <summary>
/// The real Executor. Each session has its own connection (ADR 0003).
/// The caller gives the connection string of a target; the Executor sets <c>Pooling=false</c>.
/// </summary>
public sealed class SqlClientExecutor(Func<RunTarget, string> connectionString) : IExecutor
{
    public async Task<IExecutorSession> OpenAsync(RunTarget target)
    {
        // Abort closes the connection to end the server session. A pooled connection would stay open.
        var builder = new SqlConnectionStringBuilder(connectionString(target)) { Pooling = false };
        var connection = new SqlConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync().ConfigureAwait(false);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return new Session(connection);
    }

    private sealed class Session(SqlConnection connection) : IExecutorSession
    {
        private volatile bool _aborted;

        public async Task<ScriptOutcome> RunAsync(ScriptSource script, IMessageSink messages)
        {
            ScriptOutcome BeforeFirstBatch(int line, string text, byte[]? hash)
            {
                // The Executor has no server error here: 16 is its own error severity, as in the engine.
                messages.Message(new ScriptMessage(0, line, 0, 16, text));
                return new ScriptOutcome.Failed(0, 16, 0, line, 0) { Hash = hash };
            }

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(script.FullPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return BeforeFirstBatch(0, exception.Message, null);
            }

            var hash = SHA256.HashData(bytes);
            var split = Splitter.Split(ScriptFileReader.Decode(bytes, script.FallbackCodePage).Text);
            var errors = split.Findings.Where(finding => !finding.IsWarning).ToList();
            if (errors.Count > 0)
            {
                foreach (var finding in errors.Skip(1))
                {
                    messages.Message(new ScriptMessage(0, finding.Line, 0, 16, finding.Message));
                }

                return BeforeFirstBatch(errors[0].Line, errors[0].Message, hash);
            }

            // The current Batch, for the message handler.
            var number = 0;
            var firstLine = 0;
            var repetition = 0;
            ScriptOutcome.Failed? failure = null;

            void Report(SqlError error)
            {
                // A client error (for example a transport error) has no server line and no state.
                var fromServer = error.LineNumber > 0 || error.State > 0;
                var line = error.LineNumber > 0 ? firstLine + error.LineNumber - 1 : 0;
                messages.Message(new ScriptMessage(number, line, error.Number, error.Class, error.Message));
                if (fromServer && error.Class >= 11)
                {
                    failure ??= new ScriptOutcome.Failed(error.Number, error.Class, number, line, repetition) { Hash = hash };
                }
            }

            // Errors up to severity 16 come as messages, in order with PRINT, and the Batch continues.
            connection.FireInfoMessageEventOnUserErrors = true;
            connection.InfoMessage += (_, e) =>
            {
                foreach (SqlError error in e.Errors)
                {
                    Report(error);
                }
            };

            foreach (var batch in split.Batches)
            {
                number++;
                firstLine = batch.Line;
                for (repetition = 1; repetition <= batch.Count; repetition++)
                {
                    try
                    {
                        // No command timeout: the time limit of a Script ends it with Abort.
                        using var command = new SqlCommand(batch.Text, connection) { CommandTimeout = 0 };
                        var current = number;
                        command.StatementCompleted += (_, e) => messages.RowsAffected(current, e.RecordCount);
                        await command.ExecuteNonQueryAsync().ConfigureAwait(false); // result sets are discarded
                    }
                    catch (SqlException exception)
                    {
                        foreach (SqlError error in exception.Errors)
                        {
                            Report(error);
                        }

                        if (failure is null && !_aborted && connection.State == ConnectionState.Open)
                        {
                            failure = new ScriptOutcome.Failed(exception.Number, exception.Class, number, 0, repetition) { Hash = hash };
                        }
                    }
                    catch (InvalidOperationException) when (_aborted)
                    {
                        // The connection can still be in the close here: do not look at its state.
                    }

                    if (failure is not null)
                    {
                        return failure;
                    }

                    if (_aborted || connection.State != ConnectionState.Open)
                    {
                        return new ScriptOutcome.ConnectionLost { Hash = hash };
                    }
                }
            }

            return new ScriptOutcome.Succeeded { Hash = hash };
        }

        public async Task<IReadOnlyList<ServerError>?> CheckSyntaxAsync(string batch)
        {
            IReadOnlyList<ServerError> errors = [];
            try
            {
                using var command = new SqlCommand(batch, connection) { CommandTimeout = 0 };
                await command.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
            catch (SqlException exception)
            {
                errors =
                [
                    .. exception.Errors.Cast<SqlError>().Where(error => error.Class >= 11)
                        .Select(error => new ServerError(error.Number, error.Class, error.LineNumber, error.Message)),
                ];
            }
            catch (InvalidOperationException) when (_aborted || connection.State != ConnectionState.Open)
            {
                return null;
            }

            return !_aborted && connection.State == ConnectionState.Open ? errors : null;
        }

        // When the client already has a part of the response of the Batch, Close returns only at the end of the Batch.
        // Measured on #55: the same with SqlClient 6.0.0 and 8.0.0, and with FireInfoMessageEventOnUserErrors off.
        // So the engine calls Abort in the background and does not wait for it (owner decisions on #38).
        public void Abort()
        {
            _aborted = true;
            connection.Close();
        }

        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }
}

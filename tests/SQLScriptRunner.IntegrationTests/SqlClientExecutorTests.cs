using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using SQLScriptRunner.Engine;
using Xunit;

namespace SQLScriptRunner.IntegrationTests;

public sealed class SqlClientExecutorTests : IDisposable
{
    private static readonly string? ConnectionString =
        Environment.GetEnvironmentVariable("SQLSCRIPTRUNNER_TEST_CONNECTION");

    private static readonly RunTarget Target = new(1, "test", "test", null);

    private readonly string _folder = Directory.CreateTempSubdirectory("ssr-executor-").FullName;
    private readonly Sink _sink = new();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task The_Batches_run_in_order_and_the_sink_gets_the_messages_and_the_row_counts()
    {
        var outcome = await RunAsync(
            "CREATE TABLE #t (i int);\nGO\nINSERT #t VALUES (1), (2);\nSELECT * FROM #t;\nPRINT 'done';\nRAISERROR('info', 10, 1);");

        Assert.IsType<ScriptOutcome.Succeeded>(outcome);
        Assert.Equal([(2, 2L), (2, 2L)], _sink.Rows); // the INSERT and the SELECT of Batch 2
        Assert.Equal(
            [new ScriptMessage(2, 5, 0, 0, "done"), new ScriptMessage(2, 6, 50000, 0, "info")], // the server sends severity 10 as 0
            _sink.Messages);
    }

    [Fact]
    public async Task The_outcome_has_the_SHA256_hash_of_the_file()
    {
        var outcome = await RunAsync("PRINT 'hash';");

        // From: printf "PRINT 'hash';" | shasum -a 256
        Assert.Equal(
            "eb6f693df873c71da022cb5299e350565b30de380e8222904b530a203115a5d6",
            Convert.ToHexStringLower(outcome.Hash!));
    }

    [Fact]
    public async Task GO_n_sends_its_Batch_n_times()
    {
        var outcome = await RunAsync("CREATE TABLE #n (i int);\nGO\nINSERT #n VALUES (1);\nGO 3\nSELECT * FROM #n;");

        Assert.IsType<ScriptOutcome.Succeeded>(outcome);
        Assert.Equal([(2, 1L), (2, 1L), (2, 1L), (3, 3L)], _sink.Rows);
    }

    [Fact]
    public async Task A_failure_inside_GO_n_fails_the_Script_immediately_with_the_repetition_number()
    {
        var outcome = await RunAsync(
            "CREATE TABLE #n (i int);\nGO\nINSERT #n VALUES (1);\nIF (SELECT COUNT(*) FROM #n) = 2 RAISERROR('boom', 16, 1);\nGO 5");

        Assert.Equal(new ScriptOutcome.Failed(50000, 16, 2, 4, 2), outcome with { Hash = null });
        Assert.Equal(2, _sink.Rows.Count); // repetition 3 did not run
    }

    [Fact]
    public async Task An_error_of_severity_11_fails_the_Script_also_when_later_statements_ran()
    {
        var outcome = await RunAsync("PRINT 'before';\nGO\n\nRAISERROR('bad', 11, 1);\nPRINT 'after';\nGO\nPRINT 'next Batch';");

        Assert.Equal(new ScriptOutcome.Failed(50000, 11, 2, 4, 1), outcome with { Hash = null });
        Assert.Equal(
            [
                new ScriptMessage(1, 1, 0, 0, "before"),
                new ScriptMessage(2, 4, 50000, 11, "bad"),
                new ScriptMessage(2, 5, 0, 0, "after"),
            ],
            _sink.Messages);
    }

    [Fact]
    public async Task A_syntax_error_fails_the_Script_with_the_file_line()
    {
        var outcome = await RunAsync("PRINT 1;\nGO\nPRINT 2;\nSELEC 1;");

        var failed = Assert.IsType<ScriptOutcome.Failed>(outcome);
        Assert.Equal((2, 4, 1), (failed.Batch, failed.Line, failed.GoRepetition));
        Assert.Equal(["1"], _sink.Messages.Where(message => message.Severity == 0).Select(message => message.Text));
    }

    [Fact]
    public async Task A_file_that_is_gone_fails_before_the_first_Batch()
    {
        var outcome = await RunFileAsync(Path.Combine(_folder, "gone.sql"));

        Assert.Equal(new ScriptOutcome.Failed(0, 16, 0, 0, 0), outcome);
        Assert.Single(_sink.Messages);
    }

    [Fact]
    public async Task A_Splitter_error_fails_before_the_first_Batch()
    {
        var outcome = await RunAsync("PRINT 'not sent';\nGO\n:r other.sql");

        Assert.Equal(new ScriptOutcome.Failed(0, 16, 0, 3, 0), outcome with { Hash = null });
        Assert.NotNull(outcome.Hash);
        Assert.DoesNotContain(_sink.Messages, message => message.Text == "not sent");
    }

    [Fact]
    public async Task A_connect_failure_is_an_error_at_open()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "SQLSCRIPTRUNNER_TEST_CONNECTION is not set.");
        var builder = new SqlConnectionStringBuilder(ConnectionString) { InitialCatalog = "no_such_database_53" };

        await Assert.ThrowsAsync<SqlException>(() => new SqlClientExecutor(_ => builder.ConnectionString).OpenAsync(Target));
    }

    [Fact]
    public async Task A_broken_connection_with_no_server_error_gives_ConnectionLost()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "SQLSCRIPTRUNNER_TEST_CONNECTION is not set.");

        // A relay between the client and the server. To break the connection, close its two sockets.
        var builder = new SqlConnectionStringBuilder(ConnectionString);
        var server = builder.DataSource.Replace("tcp:", "", StringComparison.OrdinalIgnoreCase).Split(',');
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        builder.DataSource = $"127.0.0.1,{((IPEndPoint)listener.LocalEndpoint).Port}";
        using var up = new TcpClient();
        TcpClient? down = null;
        var relay = Task.Run(async () =>
        {
            down = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
            await up.ConnectAsync(server[0], server.Length > 1 ? int.Parse(server[1]) : 1433, TestContext.Current.CancellationToken);
            _ = down.GetStream().CopyToAsync(up.GetStream());
            _ = up.GetStream().CopyToAsync(down.GetStream());
        }, TestContext.Current.CancellationToken);
        _sink.OnMessage = message =>
        {
            if (message.Text == "started")
            {
                down!.Close();
                up.Close();
            }
        };

        var outcome = await RunAsync(Waits, builder.ConnectionString).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.IsType<ScriptOutcome.ConnectionLost>(outcome);
        await relay;
    }

    [Fact]
    public async Task A_server_error_that_breaks_the_connection_fails_the_Script()
    {
        var outcome = await RunAsync("RAISERROR('fatal', 20, 1) WITH LOG;\nGO\nPRINT 'not sent';");

        // The server sends error 2745 (severity 16) first, then the user error, then it closes the connection.
        Assert.Equal(1, Assert.IsType<ScriptOutcome.Failed>(outcome).Batch);
        Assert.Contains(_sink.Messages, message => message is { Number: 50000, Severity: 20, Line: 1 });
        Assert.DoesNotContain(_sink.Messages, message => message.Text == "not sent");
    }

    [Fact]
    public async Task Abort_closes_the_connection_and_ends_the_server_session()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "SQLSCRIPTRUNNER_TEST_CONNECTION is not set.");
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(_folder, "wait.sql");
        File.WriteAllText(path, "WAITFOR DELAY '00:01:00';");

        // The application name identifies the session of this test on the server.
        var builder = new SqlConnectionStringBuilder(ConnectionString) { ApplicationName = $"ssr-{Guid.NewGuid():N}" };
        using var observer = new SqlConnection(ConnectionString);
        observer.Open();
        using var waiting = new SqlCommand(
            "SELECT COUNT(*) FROM sys.dm_exec_sessions s JOIN sys.dm_exec_requests r ON r.session_id = s.session_id "
            + "WHERE s.program_name = @name AND r.wait_type = 'WAITFOR'", observer);
        waiting.Parameters.AddWithValue("@name", builder.ApplicationName);
        using var alive = new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE program_name = @name", observer);
        alive.Parameters.AddWithValue("@name", builder.ApplicationName);
        async Task UntilAsync(SqlCommand command, int count)
        {
            for (var i = 0; i < 100 && (int)command.ExecuteScalar() != count; i++)
            {
                await Task.Delay(100, token);
            }

            Assert.Equal(count, command.ExecuteScalar());
        }

        await using var session = await new SqlClientExecutor(_ => builder.ConnectionString).OpenAsync(Target);
        var run = session.RunAsync(new ScriptSource("wait.sql", path), _sink);
        await UntilAsync(waiting, 1);

        session.Abort();
        var outcome = await run.WaitAsync(TimeSpan.FromSeconds(10), token);

        // A cancel gives an error and keeps the session. A close gives no server error and ends the session.
        Assert.IsType<ScriptOutcome.ConnectionLost>(outcome);
        Assert.Empty(_sink.Messages);
        await UntilAsync(alive, 0);
    }

    [Fact]
    public async Task A_Script_cannot_see_a_temp_table_or_a_SET_option_of_an_earlier_Script()
    {
        Assert.IsType<ScriptOutcome.Succeeded>(await RunAsync("CREATE TABLE #earlier (i int);\nGO\nSET NOEXEC ON;"));

        var outcome = await RunAsync("IF OBJECT_ID('tempdb..#earlier') IS NOT NULL RAISERROR('visible', 16, 1);\nPRINT 'ran';");

        Assert.IsType<ScriptOutcome.Succeeded>(outcome);
        Assert.Equal(["ran"], _sink.Messages.Select(message => message.Text));
    }

    private const string Waits = "RAISERROR('started', 0, 1) WITH NOWAIT;\nWAITFOR DELAY '00:01:00';";

    private async Task<ScriptOutcome> RunAsync(string sql, string? connectionString = null)
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "SQLSCRIPTRUNNER_TEST_CONNECTION is not set.");

        var path = Path.Combine(_folder, Path.GetRandomFileName() + ".sql");
        File.WriteAllText(path, sql);
        return await RunFileAsync(path, connectionString);
    }

    private async Task<ScriptOutcome> RunFileAsync(string path, string? connectionString = null)
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "SQLSCRIPTRUNNER_TEST_CONNECTION is not set.");

        await using var session = await new SqlClientExecutor(_ => connectionString ?? ConnectionString!).OpenAsync(Target);
        return await session.RunAsync(new ScriptSource(Path.GetFileName(path), path), _sink);
    }

    private sealed class Sink : IMessageSink
    {
        public List<ScriptMessage> Messages { get; } = [];

        public List<(int Batch, long Count)> Rows { get; } = [];

        public Action<ScriptMessage>? OnMessage { get; set; }

        public void Message(ScriptMessage message)
        {
            lock (Messages)
            {
                Messages.Add(message);
            }

            OnMessage?.Invoke(message);
        }

        public void RowsAffected(int batch, long count)
        {
            lock (Rows)
            {
                Rows.Add((batch, count));
            }
        }
    }
}

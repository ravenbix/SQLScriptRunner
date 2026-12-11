using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using SQLScriptRunner.Engine;
using Xunit;

namespace SQLScriptRunner.IntegrationTests;

public sealed class ForceStopTests : IDisposable
{
    private static readonly string? ConnectionString =
        Environment.GetEnvironmentVariable("SQLSCRIPTRUNNER_TEST_CONNECTION");

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ssr-force-stop-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task Force_stop_after_the_first_output_frees_the_Run_at_once_and_the_close_ends_the_session_later()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "SQLSCRIPTRUNNER_TEST_CONNECTION is not set.");
        var token = TestContext.Current.CancellationToken;
        var scripts = Directory.CreateDirectory(Path.Combine(_folder.FullName, "scripts")).FullName;
        File.WriteAllText(Path.Combine(scripts, "a.sql"), "RAISERROR('started', 0, 1) WITH NOWAIT;\nWAITFOR DELAY '00:00:10';");
        File.WriteAllText(Path.Combine(scripts, "b.sql"), "PRINT 'b';");

        using var workspace = Workspace.Create(Path.Combine(_folder.FullName, "force.ssrw"));
        var connection = workspace.SaveConnection(new(0, "Test", "test", "test", AuthMode.Sql, "sa", false, null, false));
        workspace.SaveJob(new(0, "Force stop", "scripts", connection, Parallelism: 1));

        // The application name identifies the session of this test on the server.
        var builder = new SqlConnectionStringBuilder(ConnectionString) { ApplicationName = $"ssr-{Guid.NewGuid():N}" };
        var running = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<RunState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new RunEngine(workspace, new SqlClientExecutor(_ => builder.ConnectionString));
        await using (engine)
        {
            engine.ScriptStateChanged += change =>
            {
                if (change.State == ScriptState.Running)
                    running.TrySetResult(change.RunId);
            };
            engine.RunStateChanged += change =>
            {
                if (change.State is RunState.Unfinished or RunState.Completed)
                    ended.TrySetResult(change.State);
            };
            await engine.StartRunAsync(1);
            var runId = await running.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            await Task.Delay(2000, token); // the first output is at the client now: the close waits for the end of the Batch

            var time = Stopwatch.StartNew();
            engine.ForceStop(runId);

            Assert.Equal(RunState.Unfinished, await ended.Task.WaitAsync(TimeSpan.FromSeconds(30), token));
            Assert.True(time.Elapsed < TimeSpan.FromSeconds(3), $"{time.Elapsed}");
        }

        using (var command = workspace.Connection.CreateCommand())
        {
            command.CommandText = "SELECT group_concat(path || '|' || state, ',') FROM (SELECT path, state FROM run_script ORDER BY ordinal)";
            Assert.Equal("a.sql|interrupted,b.sql|pending", command.ExecuteScalar());
        }

        // The close in the background ends the server session.
        using var observer = new SqlConnection(ConnectionString);
        observer.Open();
        using var alive = new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE program_name = @name", observer);
        alive.Parameters.AddWithValue("@name", builder.ApplicationName);
        for (var i = 0; i < 300 && (int)alive.ExecuteScalar() != 0; i++)
        {
            await Task.Delay(100, token);
        }

        Assert.Equal(0, alive.ExecuteScalar());
    }
}

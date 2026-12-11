using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using SQLScriptRunner.Engine;
using Xunit;

namespace SQLScriptRunner.IntegrationTests;

public sealed class DeadlockRetryTests : IDisposable
{
    private static readonly string? ConnectionString =
        Environment.GetEnvironmentVariable("SQLSCRIPTRUNNER_TEST_CONNECTION");

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ssr-deadlock-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task The_victim_of_a_real_deadlock_runs_again_and_succeeds()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "SQLSCRIPTRUNNER_TEST_CONNECTION is not set.");
        var token = TestContext.Current.CancellationToken;

        // Global temporary tables: the two Scripts see them, and they go when this connection closes.
        var (a, b) = ($"##dl_a_{Guid.NewGuid():N}", $"##dl_b_{Guid.NewGuid():N}");
        using var setup = new SqlConnection(ConnectionString);
        setup.Open();
        using (var create = new SqlCommand($"CREATE TABLE {a} (v int); INSERT {a} VALUES (0); CREATE TABLE {b} (v int); INSERT {b} VALUES (0);", setup))
        {
            create.ExecuteNonQuery();
        }

        // Each Script locks one table, waits, then needs the table of the other Script.
        var scripts = Directory.CreateDirectory(Path.Combine(_folder.FullName, "scripts")).FullName;
        string Script(string first, string second) =>
            $"BEGIN TRAN;\nUPDATE {first} SET v = v + 1;\nWAITFOR DELAY '00:00:02';\nUPDATE {second} SET v = v + 1;\nCOMMIT;";
        File.WriteAllText(Path.Combine(scripts, "a.sql"), Script(a, b));
        File.WriteAllText(Path.Combine(scripts, "b.sql"), Script(b, a));

        using var workspace = Workspace.Create(Path.Combine(_folder.FullName, "deadlock.ssrw"));
        var connection = workspace.SaveConnection(new(0, "Test", "test", "test", AuthMode.Sql, "sa", false, null, false));
        workspace.SaveJob(new(0, "Deadlock", "scripts", connection, Parallelism: 2));

        var ended = new TaskCompletionSource<RunStateChange>(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new RunEngine(workspace, new SqlClientExecutor(_ => ConnectionString!));
        await using (engine)
        {
            engine.RunStateChanged += change =>
            {
                if (change.State != RunState.Running)
                    ended.TrySetResult(change);
            };
            await engine.StartRunAsync(1);
            Assert.Equal(RunState.Completed, (await ended.Task.WaitAsync(TimeSpan.FromMinutes(1), token)).State);
        }

        // One Script was the victim: attempt 1 has the 1205 message, attempt 2 succeeded.
        Assert.Equal(["a.sql|succeeded", "b.sql|succeeded"], Rows(workspace, "SELECT path, state FROM run_script ORDER BY ordinal"));
        Assert.Equal(["3"], Rows(workspace, "SELECT SUM(attempt) FROM run_script"));
        Assert.Equal(["1|1205|13"], Rows(workspace, "SELECT attempt, number, severity FROM run_message WHERE severity >= 11"));
        using var total = new SqlCommand($"SELECT (SELECT v FROM {a}) + (SELECT v FROM {b})", setup);
        Assert.Equal(4, total.ExecuteScalar()); // the victim rolled back, then its retry ran each update again
    }

    private static List<string> Rows(Workspace workspace, string sql)
    {
        using var command = workspace.Connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read())
        {
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => Convert.ToString(reader.GetValue(i)))));
        }

        return rows;
    }
}

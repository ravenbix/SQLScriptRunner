using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace SQLScriptRunner.Engine.Tests;

public sealed class ExportFileTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ssrw-tests-");
    private readonly Workspace _workspace;

    public ExportFileTests() => _workspace = Workspace.Create(Path.Combine(_folder.FullName, "releases.ssrw"));

    public void Dispose()
    {
        _workspace.Dispose();
        _folder.Delete(recursive: true);
    }

    private long AddConnection(string name) => _workspace.SaveConnection(
        new(0, name, "sql-uat-02.corp.example", "SalesDb_UAT", AuthMode.Sql, "deploy_uat", true, 8, true));

    private static string[] Names(JsonElement element) => [.. element.EnumerateObject().Select(p => p.Name)];

    [Fact]
    public void A_Job_export_has_the_format_of_the_spec_and_includes_the_Connection_of_the_Job()
    {
        AddConnection("Not selected");
        var connection = AddConnection("Sales UAT");
        var job = _workspace.SaveJob(new(0, "Deploy", Path.Combine(_folder.FullName, "scripts", "v2"), connection,
            Parallelism: 4, FolderByFolder: true, FailureMode: FailureMode.Continue, DeadlockRetryCount: 3,
            TimeLimitMinutes: 90, FileSizeLimitMb: 10, FallbackEncoding: "utf-8"));
        _workspace.SaveJob(new(0, "Not selected", "other", connection));

        var root = JsonDocument.Parse(_workspace.ExportFile([job], [])).RootElement;

        Assert.Equal(["format", "version", "connections", "jobs"], Names(root));
        Assert.Equal("sqlscriptrunner-export", root.GetProperty("format").GetString());
        Assert.Equal(1, root.GetProperty("version").GetInt32());

        var exportedConnection = Assert.Single(root.GetProperty("connections").EnumerateArray());
        Assert.Equal(
            ["key", "name", "server", "database", "authMode", "login", "displayWarning", "defaultParallelism", "trustServerCertificate"],
            Names(exportedConnection));
        Assert.Equal("Sales UAT", exportedConnection.GetProperty("name").GetString());
        Assert.Equal("sql-uat-02.corp.example", exportedConnection.GetProperty("server").GetString());
        Assert.Equal("SalesDb_UAT", exportedConnection.GetProperty("database").GetString());
        Assert.Equal("sql", exportedConnection.GetProperty("authMode").GetString());
        Assert.Equal("deploy_uat", exportedConnection.GetProperty("login").GetString());
        Assert.True(exportedConnection.GetProperty("displayWarning").GetBoolean());
        Assert.Equal(8, exportedConnection.GetProperty("defaultParallelism").GetInt32());
        Assert.True(exportedConnection.GetProperty("trustServerCertificate").GetBoolean());

        var exportedJob = Assert.Single(root.GetProperty("jobs").EnumerateArray());
        Assert.Equal(
            ["name", "connectionKey", "scriptFolder", "parallelism", "folderByFolder", "failureMode", "deadlockRetryCount",
                "timeLimitMinutes", "fileSizeLimitMb", "fallbackEncoding"],
            Names(exportedJob));
        Assert.Equal("Deploy", exportedJob.GetProperty("name").GetString());
        Assert.Equal(exportedConnection.GetProperty("key").GetString(), exportedJob.GetProperty("connectionKey").GetString());
        Assert.Equal("scripts/v2", exportedJob.GetProperty("scriptFolder").GetString()); // as stored: relative, with "/"
        Assert.Equal(4, exportedJob.GetProperty("parallelism").GetInt32());
        Assert.True(exportedJob.GetProperty("folderByFolder").GetBoolean());
        Assert.Equal("continue", exportedJob.GetProperty("failureMode").GetString());
        Assert.Equal(3, exportedJob.GetProperty("deadlockRetryCount").GetInt32());
        Assert.Equal(90, exportedJob.GetProperty("timeLimitMinutes").GetInt32());
        Assert.Equal(10, exportedJob.GetProperty("fileSizeLimitMb").GetInt32());
        Assert.Equal("utf-8", exportedJob.GetProperty("fallbackEncoding").GetString());
    }

    [Fact]
    public void A_Connection_export_has_no_deleted_Connection_no_Job_and_no_password()
    {
        var deleted = AddConnection("Deleted");
        _workspace.DeleteConnection(deleted);
        var windows = _workspace.SaveConnection(new(0, "Windows", "sql-01", "Db", AuthMode.Windows, null, false, null, false));
        var uat = AddConnection("Sales UAT");
        _workspace.SaveJob(new(0, "Deploy", "scripts", uat));

        var text = _workspace.ExportFile([], [deleted, windows, uat]);

        var root = JsonDocument.Parse(text).RootElement;
        var connections = root.GetProperty("connections").EnumerateArray().ToList();
        Assert.Equal(["Sales UAT", "Windows"], connections.Select(c => c.GetProperty("name").GetString()));
        Assert.Equal(2, connections.Select(c => c.GetProperty("key").GetString()).Distinct().Count());
        Assert.Equal("windows", connections[1].GetProperty("authMode").GetString());
        Assert.Equal(JsonValueKind.Null, connections[1].GetProperty("login").ValueKind);
        Assert.Equal(JsonValueKind.Null, connections[1].GetProperty("defaultParallelism").ValueKind);
        Assert.Empty(root.GetProperty("jobs").EnumerateArray());
        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("keystore", text, StringComparison.OrdinalIgnoreCase);
    }
}

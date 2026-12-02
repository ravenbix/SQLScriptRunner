using SqlScriptRunner.Core;

namespace SqlScriptRunner.Tests;

/// <summary>A temp directory with a SQLite file and a script folder, deleted after the test.</summary>
public sealed class TempWorkspace : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("ssr-test-").FullName;

    public TempWorkspace() => Directory.CreateDirectory(ScriptFolder);

    public string DatabasePath => Path.Combine(root, "ssr.db");

    public string ScriptFolder => Path.Combine(root, "scripts");

    public void Script(string relativePath, string sql)
    {
        var path = Path.Combine(ScriptFolder, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, sql);
    }

    public ScriptRunner Runner(ITargetDatabase target, TimeProvider? time = null, ISecretStore? secrets = null) => new(DatabasePath, target, time, secrets);

    public static Func<Connection, Task<string?>> Password(string? password) => _ => Task.FromResult(password);

    // Fails on Windows if a SQLite command is left undisposed, because the file is still open.
    public void Dispose() => Directory.Delete(root, recursive: true);
}

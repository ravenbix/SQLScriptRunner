using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace SQLScriptRunner.Engine.Tests;

/// <summary>
/// The real keystore of this machine, with a test service name and a test entry. The test removes its entry.
/// A machine with no keystore (Ubuntu CI has no Secret Service) must report that.
/// </summary>
public sealed class OsKeystoreTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ssrw-tests-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task The_keystore_saves_reads_and_forgets_an_entry_or_reports_that_the_machine_has_no_keystore()
    {
        var keystore = new OsKeystore("SQLScriptRunner-test", _folder.FullName);
        var entry = $"test-entry-{Guid.NewGuid():N}";
        Assert.Null(keystore.IsAvailable); // no check before it is necessary

        var available = await keystore.CheckAsync();

        Assert.Equal(available, keystore.IsAvailable);
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
            Assert.False(available);
        if (!available)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => keystore.SaveAsync(entry, "made-up-value-1"));
            await Assert.ThrowsAnyAsync<Exception>(() => keystore.ReadAsync(entry));
            return;
        }

        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => keystore.ReadAsync(entry)); // no entry is a read failure
            await keystore.SaveAsync(entry, "made-up-value-1");
            Assert.Equal("made-up-value-1", await keystore.ReadAsync(entry));
            await keystore.SaveAsync(entry, "made-up-välue-2");
            Assert.Equal("made-up-välue-2", await keystore.ReadAsync(entry));
        }
        finally
        {
            await keystore.ForgetAsync(entry);
        }

        await Assert.ThrowsAnyAsync<Exception>(() => keystore.ReadAsync(entry));
    }

    [Fact]
    public void The_key_of_an_entry_is_the_Workspace_ID_plus_the_Connection_ID()
    {
        using var workspace = Workspace.Create(Path.Combine(_folder.FullName, "releases.ssrw"));

        Assert.Equal($"{workspace.Id:N}-7", workspace.KeystoreKey(7));
    }
}

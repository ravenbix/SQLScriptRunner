using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Identity.Client.Extensions.Msal;

namespace SQLScriptRunner.Engine;

/// <summary>
/// The keystore seam: the store of the OS for the password of a SQL Server login. Replaceable by a fake in tests.
/// A failure is an exception, and its message is for the user.
/// </summary>
public interface IKeystore
{
    /// <summary>The name of the store for the user, for example "macOS Keychain".</summary>
    string Name { get; }

    /// <summary>Null: not checked in this app session. False: this machine has no keystore.</summary>
    bool? IsAvailable { get; }

    /// <summary>Checks one time in an app session that the machine has a keystore. Does not throw.</summary>
    Task<bool> CheckAsync();

    /// <summary>The saved password. No entry is a failure.</summary>
    Task<string> ReadAsync(string key);

    Task SaveAsync(string key, string password);

    Task ForgetAsync(string key);
}

/// <summary>
/// The keystore of the OS: a DPAPI-encrypted file on Windows, the login Keychain on macOS, libsecret on Linux.
/// There is no plaintext fallback. Each call runs off the calling thread, with a timeout.
/// </summary>
public sealed class OsKeystore(string service = "SQLScriptRunner", string? directory = null) : IKeystore
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    // Windows: the encrypted files. macOS and Linux: the MSAL extension keeps only an empty marker file here.
    private readonly string _directory = directory
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SQLScriptRunner", "keystore");

    private readonly Lazy<Task<bool>> _check = new(() => CheckOnceAsync(service, directory));

    public string Name { get; } =
        OperatingSystem.IsWindows() ? "Windows keystore" : OperatingSystem.IsMacOS() ? "macOS Keychain" : "Linux keyring";

    public bool? IsAvailable => _check is { IsValueCreated: true, Value: { IsCompletedSuccessfully: true, Result: var result } } ? result : null;

    public Task<bool> CheckAsync() => _check.Value;

    public async Task<string> ReadAsync(string key)
    {
        var data = await RunAsync(() => Open(key).ReadData());
        return data.Length > 0
            ? Encoding.UTF8.GetString(data)
            : throw new InvalidOperationException($"The {Name} has no password for this Connection.");
    }

    public Task SaveAsync(string key, string password) =>
        RunAsync(() =>
        {
            Open(key).WriteData(Encoding.UTF8.GetBytes(password));
            return true;
        });

    public Task ForgetAsync(string key) =>
        RunAsync(() =>
        {
            Open(key).Clear(ignoreExceptions: false);
            return true;
        });

    // One Storage for each entry. The key is the Keychain account, Linux attribute 2 and the Windows file name.
    private Storage Open(string key) => Open(service, _directory, key);

    private static Storage Open(string service, string directory, string key) => Storage.Create(
        new StorageCreationPropertiesBuilder($"{key}.bin", directory)
            .WithMacKeyChain(service, key)
            .WithLinuxKeyring(
                service, "default", "SQL Script Runner: the password of a Connection",
                new KeyValuePair<string, string>("application", service), new KeyValuePair<string, string>("entry", key))
            .Build());

    private async Task<T> RunAsync<T>(Func<T> work)
    {
        if (!await CheckAsync())
            throw new InvalidOperationException("No keystore on this machine.");
        try
        {
            return await Task.Run(work).WaitAsync(Timeout);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"The {Name} gave no answer in {Timeout.TotalSeconds:0} s.");
        }
    }

    // VerifyPersistence writes, reads and clears its entry: it has its own entry, not the entry of a password.
    private static async Task<bool> CheckOnceAsync(string service, string? directory)
    {
        try
        {
            var path = directory
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SQLScriptRunner", "keystore");
            await Task.Run(() => Open(service, path, "keystore-check").VerifyPersistence()).WaitAsync(Timeout);
            return true;
        }
        catch (Exception) // MsalCachePersistenceException, a timeout, or a library that is not there
        {
            return false;
        }
    }
}

/// <summary>The keystore values of a Connection in the Workspace. See <see cref="WorkspaceConnections"/> for the thread rule.</summary>
public static class WorkspaceKeystore
{
    /// <summary>The key of the keystore entry: Workspace ID plus Connection ID. A copy of the Workspace file uses the same entries.</summary>
    public static string KeystoreKey(this Workspace workspace, long connectionId) => $"{workspace.Id:N}-{connectionId}";

    /// <summary>The user saved the password of the Connection in the keystore.</summary>
    public static bool UsesKeystore(this Workspace workspace, long connectionId)
    {
        using var command = workspace.Connection.CreateCommand();
        command.CommandText = "SELECT use_keystore FROM connection WHERE id = $id";
        command.Parameters.AddWithValue("$id", connectionId);
        return Convert.ToInt64(command.ExecuteScalar() ?? 0L) != 0;
    }

    public static void SetUseKeystore(this Workspace workspace, long connectionId, bool use)
    {
        using var command = workspace.Connection.CreateCommand();
        command.CommandText = "UPDATE connection SET use_keystore = $use WHERE id = $id";
        command.Parameters.AddWithValue("$use", use);
        command.Parameters.AddWithValue("$id", connectionId);
        command.ExecuteNonQuery();
    }
}

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SQLScriptRunner.Engine;

namespace SQLScriptRunner.UITests;

/// <summary>A keystore in memory. The UI tests never use the keystore of the machine.</summary>
internal sealed class FakeKeystore : IKeystore
{
    public Dictionary<string, string> Entries { get; } = [];

    /// <summary>False: the machine has no keystore.</summary>
    public bool Available { get; set; } = true;

    public int Checks { get; private set; }

    /// <summary>When set, each read fails with this message.</summary>
    public string? ReadFailure { get; set; }

    /// <summary>When set, each save fails with this message.</summary>
    public string? SaveFailure { get; set; }

    public string Name => "Test keystore";

    public bool? IsAvailable { get; private set; }

    public Task<bool> CheckAsync()
    {
        if (IsAvailable is null)
        {
            Checks++;
            IsAvailable = Available;
        }

        return Task.FromResult(IsAvailable.Value);
    }

    public async Task<string> ReadAsync(string key)
    {
        await RequireAsync();
        return ReadFailure is null ? Entries[key] : throw new InvalidOperationException(ReadFailure);
    }

    public async Task SaveAsync(string key, string password)
    {
        await RequireAsync();
        if (SaveFailure is not null)
            throw new InvalidOperationException(SaveFailure);
        Entries[key] = password;
    }

    public async Task ForgetAsync(string key)
    {
        await RequireAsync();
        Entries.Remove(key);
    }

    private async Task RequireAsync()
    {
        if (!await CheckAsync())
            throw new InvalidOperationException("No keystore on this machine.");
    }
}

using System.Text;
using SqlScriptRunner.Core;

namespace SqlScriptRunner.Tests.Fakes;

/// <summary>A reversible stand-in for the operating system's key store. Not secure.</summary>
/// <param name="machine">Stores with different machines cannot decrypt each other's secrets.</param>
public sealed class FakeSecretStore(string machine = "fake-protected:") : ISecretStore
{
    private readonly byte[] marker = Encoding.UTF8.GetBytes(machine);

    public byte[] Protect(byte[] secret) => [.. marker, .. secret.Select(b => (byte)~b)];

    public byte[]? Unprotect(byte[] protectedSecret) =>
        protectedSecret.AsSpan().StartsWith(marker)
            ? protectedSecret[marker.Length..].Select(b => (byte)~b).ToArray()
            : null;
}

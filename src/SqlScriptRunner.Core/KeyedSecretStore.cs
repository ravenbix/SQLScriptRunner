using System.Security.Cryptography;

namespace SqlScriptRunner.Core;

/// <summary>
/// Encrypts secrets with AES-GCM under a random 256-bit key that the operating system keeps (ADR-0002).
/// The key is made on first use. Stored bytes are nonce, tag, then cipher text.
/// </summary>
public abstract class KeyedSecretStore(string keyName) : ISecretStore
{
    public const string DefaultKeyName = "SQLScriptRunner remembered passwords";
    private const int NonceSize = 12, TagSize = 16;
    private byte[]? key;

    /// <summary>The name of the key in the operating system's store.</summary>
    public string KeyName { get; } = keyName;

    private byte[] Key => key ??= ReadKey() ?? CreateKey();

    public byte[] Protect(byte[] secret)
    {
        var result = new byte[NonceSize + TagSize + secret.Length];
        var nonce = result.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(Key, TagSize);
        aes.Encrypt(nonce, secret, result.AsSpan(NonceSize + TagSize), result.AsSpan(NonceSize, TagSize));
        return result;
    }

    public byte[]? Unprotect(byte[] protectedSecret)
    {
        if (protectedSecret.Length < NonceSize + TagSize) return null;
        var secret = new byte[protectedSecret.Length - NonceSize - TagSize];
        try
        {
            using var aes = new AesGcm(Key, TagSize);
            aes.Decrypt(protectedSecret.AsSpan(0, NonceSize), protectedSecret.AsSpan(NonceSize + TagSize),
                protectedSecret.AsSpan(NonceSize, TagSize), secret);
            return secret;
        }
        catch (AuthenticationTagMismatchException)
        {
            return null; // another key, for example another machine or a deleted key
        }
    }

    /// <summary>Removes the key. Passwords protected with it can no longer be read.</summary>
    public void DeleteKey()
    {
        DeleteStoredKey();
        key = null;
    }

    private byte[] CreateKey()
    {
        var created = RandomNumberGenerator.GetBytes(32);
        WriteKey(created);
        return created;
    }

    /// <summary>Returns null when the store holds no key with <see cref="KeyName"/>.</summary>
    protected abstract byte[]? ReadKey();

    protected abstract void WriteKey(byte[] newKey);

    /// <summary>Does nothing when there is no key.</summary>
    protected abstract void DeleteStoredKey();
}

namespace SqlScriptRunner.Core;

/// <summary>
/// Encrypts remembered passwords with a key that the operating system holds (ADR-0002).
/// The protected bytes are stored in the local database; the key never is.
/// </summary>
public interface ISecretStore
{
    byte[] Protect(byte[] secret);

    /// <summary>Returns null when the secret cannot be decrypted, for example on another machine.</summary>
    byte[]? Unprotect(byte[] protectedSecret);
}

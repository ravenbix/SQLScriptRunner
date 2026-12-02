using System.Text;
using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests.Contracts;

/// <summary>What the core expects of every secret store (ADR-0002). Each real store subclasses it.</summary>
public abstract class SecretStoreContract
{
    protected abstract ISecretStore Store { get; }

    [Fact]
    public void A_protected_secret_unprotects_to_the_original_and_is_not_plain_text()
    {
        var password = Encoding.UTF8.GetBytes("Ssr_Pa55!");

        var protectedPassword = Store.Protect(password);

        Assert.DoesNotContain("Ssr_Pa55!", Encoding.UTF8.GetString(protectedPassword));
        Assert.Equal(password, Store.Unprotect(protectedPassword));
    }

    [Fact]
    public void A_secret_it_cannot_decrypt_unprotects_to_null()
    {
        Assert.Null(Store.Unprotect(Encoding.UTF8.GetBytes("protected on another machine")));
    }
}

public sealed class FakeSecretStoreContract : SecretStoreContract
{
    protected override ISecretStore Store { get; } = new FakeSecretStore();
}

/// <summary>The real store on Windows: DPAPI for the current user.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class WindowsSecretStoreContract : SecretStoreContract
{
    public WindowsSecretStoreContract() => Assert.SkipUnless(OperatingSystem.IsWindows(), "DPAPI is available only on Windows.");

    protected override ISecretStore Store { get; } = new WindowsSecretStore();
}

/// <summary>The real store on macOS: a random key in the Keychain. Each run uses its own key name and deletes it.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
public sealed class KeychainSecretStoreContract : SecretStoreContract, IDisposable
{
    private readonly KeychainSecretStore store = new($"SQLScriptRunner-test-{Guid.NewGuid():N}");

    public KeychainSecretStoreContract() => Assert.SkipUnless(OperatingSystem.IsMacOS(), "The Keychain is available only on macOS.");

    protected override ISecretStore Store => store;

    [Fact]
    public void Another_store_with_the_same_key_name_reads_the_same_key()
    {
        var protectedPassword = store.Protect("Ssr_Pa55!"u8.ToArray());

        Assert.Equal("Ssr_Pa55!"u8.ToArray(), new KeychainSecretStore(store.KeyName).Unprotect(protectedPassword));
    }

    public void Dispose()
    {
        if (OperatingSystem.IsMacOS()) store.DeleteKey();
    }
}

/// <summary>
/// The real store on Linux: a random key in the Secret Service. Each run uses its own key name and deletes it.
/// Skips when no secret service is found, unless SSR_REQUIRE_SECRET_SERVICE=1 (CI) makes that a failure.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class SecretServiceSecretStoreContract : SecretStoreContract, IDisposable
{
    private readonly SecretServiceSecretStore? store;

    public SecretServiceSecretStoreContract()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The Secret Service is used only on Linux.");
        store = SecretServiceSecretStore.IfAvailable($"SQLScriptRunner-test-{Guid.NewGuid():N}");
        if (store is null && Environment.GetEnvironmentVariable("SSR_REQUIRE_SECRET_SERVICE") == "1")
            Assert.Fail("No secret service was found, and SSR_REQUIRE_SECRET_SERVICE=1.");
        Assert.SkipWhen(store is null, "No secret service was found on this computer.");
    }

    protected override ISecretStore Store => store!;

    [Fact]
    public void Another_store_with_the_same_key_name_reads_the_same_key()
    {
        var protectedPassword = store!.Protect("Ssr_Pa55!"u8.ToArray());

        Assert.Equal("Ssr_Pa55!"u8.ToArray(), SecretServiceSecretStore.IfAvailable(store.KeyName)!.Unprotect(protectedPassword));
    }

    public void Dispose() => store?.DeleteKey();
}

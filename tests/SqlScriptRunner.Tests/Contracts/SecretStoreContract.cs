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

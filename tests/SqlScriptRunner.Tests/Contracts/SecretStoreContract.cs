using System.Text;
using SqlScriptRunner.Core;
using SqlScriptRunner.Tests.Fakes;

namespace SqlScriptRunner.Tests.Contracts;

/// <summary>What the core expects of every secret store (ADR-0002). Real stores subclass this when they exist.</summary>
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

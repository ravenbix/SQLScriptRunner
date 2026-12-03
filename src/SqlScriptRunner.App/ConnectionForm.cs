using SqlScriptRunner.Core;

namespace SqlScriptRunner.App;

/// <summary>The rules and texts that the New connection dialog, the Connections tab and the Sign in dialog share.</summary>
public static class ConnectionForm
{
    public const string SignInTip = "SQL login asks for a password. Windows sign-in uses the user who is signed in to Windows.";

    public const string SignInUnavailable = $"Unavailable: {Connection.WindowsOnly}.";

    public const string RememberTip =
        "Off by default. A remembered password is encrypted, and the operating system holds the key. Otherwise you are asked each time a Pass starts.";

    public const string NoSecretStore =
        "Unavailable: this computer has no secret store, so you are asked for the password each time a Pass starts.";

    /// <summary>The Remember password tip; it says why the option is unavailable when this computer has no secret store.</summary>
    public static string RememberTipFor(bool canRemember) => canRemember ? RememberTip : NoSecretStore;

    /// <summary>Why the Connection cannot be saved; else null. Login is empty for Windows sign-in.</summary>
    /// <param name="needsPassword">True when Remember password is ticked and no password is remembered yet.</param>
    public static string? Problem(string name, string server, SignIn signIn, string login, bool needsPassword, string? password) =>
        name == "" || server == "" || (signIn == SignIn.SqlLogin && login == "") ? "Enter a name, a server and a login."
        : needsPassword && string.IsNullOrEmpty(password) ? "Enter the password to remember it."
        : null;
}

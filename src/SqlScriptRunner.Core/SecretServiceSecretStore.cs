using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SqlScriptRunner.Core;

/// <summary>
/// Keeps the key in the freedesktop Secret Service through libsecret (ADR-0002: native calls, not a package).
/// The key is stored Base64-encoded as the item's secret, found by its attributes.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class SecretServiceSecretStore : KeyedSecretStore
{
    private const string LibSecret = "libsecret-1.so.0";
    private const string GLib = "libglib-2.0.so.0";

    private SecretServiceSecretStore(string keyName) : base(keyName) { }

    /// <summary>Returns null when libsecret or a running secret service is not found: then passwords are asked each time.</summary>
    public static SecretServiceSecretStore? IfAvailable(string keyName = DefaultKeyName)
    {
        var store = new SecretServiceSecretStore(keyName);
        try
        {
            store.ReadKey();
            return store;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    protected override byte[]? ReadKey()
    {
        var secret = WithAttributes(attributes =>
        {
            var found = secret_password_lookupv_sync(IntPtr.Zero, attributes, IntPtr.Zero, out var error);
            ThrowOn(error, "read");
            return found;
        });
        if (secret == IntPtr.Zero) return null;
        try
        {
            return Convert.FromBase64String(Marshal.PtrToStringUTF8(secret)!);
        }
        finally
        {
            secret_password_free(secret);
        }
    }

    protected override void WriteKey(byte[] newKey) => WithAttributes(attributes =>
    {
        secret_password_storev_sync(IntPtr.Zero, attributes, IntPtr.Zero, $"SQL Script Runner: {KeyName}",
            Convert.ToBase64String(newKey), IntPtr.Zero, out var error);
        ThrowOn(error, "store");
        return IntPtr.Zero;
    });

    protected override void DeleteStoredKey() => WithAttributes(attributes =>
    {
        secret_password_clearv_sync(IntPtr.Zero, attributes, IntPtr.Zero, out var error);
        ThrowOn(error, "delete");
        return IntPtr.Zero;
    });

    /// <summary>Builds the attribute table that names this key, runs <paramref name="call"/>, then frees it.</summary>
    private IntPtr WithAttributes(Func<IntPtr, IntPtr> call)
    {
        // No schema: the item is matched on exactly these attributes.
        string[] pairs = ["application", "SQLScriptRunner", "key", KeyName];
        var strings = pairs.Select(Marshal.StringToCoTaskMemUTF8).ToArray();
        var glib = NativeLibrary.Load(GLib);
        var table = g_hash_table_new(NativeLibrary.GetExport(glib, "g_str_hash"), NativeLibrary.GetExport(glib, "g_str_equal"));
        try
        {
            for (var i = 0; i < strings.Length; i += 2) g_hash_table_insert(table, strings[i], strings[i + 1]);
            return call(table);
        }
        finally
        {
            g_hash_table_unref(table);
            foreach (var s in strings) Marshal.FreeCoTaskMem(s);
        }
    }

    private static void ThrowOn(IntPtr error, string action)
    {
        if (error == IntPtr.Zero) return;
        var message = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(error, 8)); // GError: domain, code, message
        g_error_free(error);
        throw new InvalidOperationException($"The Secret Service could not {action} the key for remembered passwords: {message}");
    }

    [DllImport(LibSecret)]
    private static extern IntPtr secret_password_lookupv_sync(IntPtr schema, IntPtr attributes, IntPtr cancellable, out IntPtr error);

    [DllImport(LibSecret)]
    [return: MarshalAs(UnmanagedType.I4)]
    private static extern bool secret_password_storev_sync(IntPtr schema, IntPtr attributes,
        IntPtr collection, [MarshalAs(UnmanagedType.LPUTF8Str)] string label,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string password, IntPtr cancellable, out IntPtr error);

    [DllImport(LibSecret)]
    [return: MarshalAs(UnmanagedType.I4)]
    private static extern bool secret_password_clearv_sync(IntPtr schema, IntPtr attributes, IntPtr cancellable, out IntPtr error);

    [DllImport(LibSecret)] private static extern void secret_password_free(IntPtr password);
    [DllImport(GLib)] private static extern IntPtr g_hash_table_new(IntPtr hash, IntPtr equal);
    [DllImport(GLib)] private static extern int g_hash_table_insert(IntPtr table, IntPtr key, IntPtr value);
    [DllImport(GLib)] private static extern void g_hash_table_unref(IntPtr table);
    [DllImport(GLib)] private static extern void g_error_free(IntPtr error);
}

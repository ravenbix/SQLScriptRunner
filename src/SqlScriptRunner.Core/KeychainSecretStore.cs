using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SqlScriptRunner.Core;

/// <summary>
/// Keeps the key as a generic password in the user's Keychain with SecItemAdd, SecItemCopyMatching and SecItemDelete
/// (ADR-0002: native calls, not a package; not the deprecated SecKeychain* calls).
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class KeychainSecretStore(string keyName = KeyedSecretStore.DefaultKeyName) : KeyedSecretStore(keyName)
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string Account = "key";
    private const int Success = 0, ItemNotFound = -25300;

    private static readonly IntPtr SecurityLibrary = NativeLibrary.Load(Security);
    private static readonly IntPtr CoreFoundationLibrary = NativeLibrary.Load(CoreFoundation);

    protected override byte[]? ReadKey()
    {
        var status = WithQuery([("kSecReturnData", Constant(CoreFoundationLibrary, "kCFBooleanTrue")),
            ("kSecMatchLimit", Constant(SecurityLibrary, "kSecMatchLimitOne"))],
            query => (SecItemCopyMatching(query, out var data), data), out var found);
        if (status == ItemNotFound) return null;
        Check(status, "read");
        try
        {
            var result = new byte[CFDataGetLength(found)];
            Marshal.Copy(CFDataGetBytePtr(found), result, 0, result.Length);
            return result;
        }
        finally
        {
            CFRelease(found);
        }
    }

    protected override void WriteKey(byte[] newKey)
    {
        var data = CFDataCreate(IntPtr.Zero, newKey, newKey.Length);
        try
        {
            Check(WithQuery([("kSecValueData", data)], query => (SecItemAdd(query, IntPtr.Zero), IntPtr.Zero), out _), "add");
        }
        finally
        {
            CFRelease(data);
        }
    }

    protected override void DeleteStoredKey()
    {
        var status = WithQuery([], query => (SecItemDelete(query), IntPtr.Zero), out _);
        if (status != ItemNotFound) Check(status, "delete");
    }

    /// <summary>Builds the query for this key plus <paramref name="extra"/> attributes, runs <paramref name="call"/>, then frees it.</summary>
    private int WithQuery((string Name, IntPtr Value)[] extra, Func<IntPtr, (int Status, IntPtr Result)> call, out IntPtr result)
    {
        var service = CFStringCreateWithCString(IntPtr.Zero, KeyName, Utf8);
        var account = CFStringCreateWithCString(IntPtr.Zero, Account, Utf8);
        (string, IntPtr)[] attributes =
        [
            ("kSecClass", Constant(SecurityLibrary, "kSecClassGenericPassword")),
            ("kSecAttrService", service),
            ("kSecAttrAccount", account),
            .. extra,
        ];
        var keys = attributes.Select(a => Constant(SecurityLibrary, a.Item1)).ToArray();
        var values = attributes.Select(a => a.Item2).ToArray();
        var query = CFDictionaryCreate(IntPtr.Zero, keys, values, keys.Length,
            NativeLibrary.GetExport(CoreFoundationLibrary, "kCFTypeDictionaryKeyCallBacks"),
            NativeLibrary.GetExport(CoreFoundationLibrary, "kCFTypeDictionaryValueCallBacks"));
        try
        {
            (var status, result) = call(query);
            return status;
        }
        finally
        {
            CFRelease(query);
            CFRelease(account);
            CFRelease(service);
        }
    }

    private static IntPtr Constant(IntPtr library, string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(library, name));

    private static void Check(int status, string action)
    {
        if (status != Success)
            throw new InvalidOperationException($"The Keychain could not {action} the key for remembered passwords (OSStatus {status}).");
    }

    private const uint Utf8 = 0x08000100;

    [DllImport(Security)] private static extern int SecItemAdd(IntPtr attributes, IntPtr result);
    [DllImport(Security)] private static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);
    [DllImport(Security)] private static extern int SecItemDelete(IntPtr query);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFDictionaryCreate(IntPtr allocator, IntPtr[] keys, IntPtr[] values, nint count,
        IntPtr keyCallBacks, IntPtr valueCallBacks);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFStringCreateWithCString(IntPtr allocator,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);

    [DllImport(CoreFoundation)] private static extern IntPtr CFDataCreate(IntPtr allocator, byte[] bytes, nint length);
    [DllImport(CoreFoundation)] private static extern nint CFDataGetLength(IntPtr data);
    [DllImport(CoreFoundation)] private static extern IntPtr CFDataGetBytePtr(IntPtr data);
    [DllImport(CoreFoundation)] private static extern void CFRelease(IntPtr value);
}

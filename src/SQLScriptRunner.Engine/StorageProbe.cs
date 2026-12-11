using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace SQLScriptRunner.Engine;

public enum StorageKind { Local, Network, Synced, Unknown }

public sealed record StorageProbeResult(StorageKind Kind, string Reason);

/// <summary>
/// One best-effort probe of the storage that holds a Workspace file. It reads OS signals only: no lock or write probe.
/// </summary>
public static class StorageProbe
{
    internal static readonly string[] MacSyncedFolders = ["Library/CloudStorage", "Library/Mobile Documents"];

    // Ubuntu has no OS signal for synced storage. Misses are accepted.
    internal static readonly string[] UbuntuSyncedFolders =
        ["Dropbox", "OneDrive", "Google Drive", "Nextcloud", "ownCloud", "MEGA", "pCloudDrive"];

    private static readonly HashSet<string> NetworkTypes =
    [
        "nfs", "nfs4", "cifs", "smb3", "smbfs", "ceph", "afs", "glusterfs", "lustre",
        "fuse.sshfs", "fuse.rclone", "fuse.gvfsd-fuse", "fuse.s3fs", "fuse.davfs",
    ];

    /// <summary>Resolves symlinks first. A probe error gives <see cref="StorageKind.Unknown"/>.</summary>
    public static StorageProbeResult Probe(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return ProbeWindows(path);

            var real = RealPath(path);
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (home.Length > 0)
                home = RealPath(home);

            if (OperatingSystem.IsMacOS())
            {
                var mount = ProbeMacMount(real);
                return mount.Kind == StorageKind.Network ? mount : Synced(real, home, MacSyncedFolders) ?? mount;
            }

            if (OperatingSystem.IsLinux())
            {
                var mount = FromMountInfo(File.ReadAllText("/proc/self/mountinfo"), real);
                return mount.Kind == StorageKind.Network ? mount : Synced(real, home, UbuntuSyncedFolders) ?? mount;
            }

            return new(StorageKind.Unknown, "The probe has no signals for this operating system.");
        }
        catch (Exception e)
        {
            // Best-effort: each failure, a missing OS library included, gives Unknown.
            return new(StorageKind.Unknown, e.Message);
        }
    }

    /// <summary>
    /// Finds the mount of <paramref name="path"/> in the text of /proc/self/mountinfo: the longest mount-point prefix,
    /// and the later line when two mounts have the same mount point.
    /// </summary>
    internal static StorageProbeResult FromMountInfo(string mountInfo, string path)
    {
        string? mountPoint = null, type = null;
        foreach (var line in mountInfo.Split('\n'))
        {
            var fields = line.Trim().Split(' ');
            // The optional fields end at the "-" separator. The type is the next field.
            var separator = Array.IndexOf(fields, "-", Math.Min(6, fields.Length));
            if (separator < 0 || separator + 1 >= fields.Length)
                continue;

            // The kernel writes space, tab, newline and backslash as octal escapes.
            var candidate = Regex.Replace(
                fields[4], @"\\([0-7]{3})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 8)).ToString());
            if (IsUnder(path, candidate) && candidate.Length >= (mountPoint?.Length ?? 0))
                (mountPoint, type) = (candidate, fields[separator + 1]);
        }

        if (type is null)
            return new(StorageKind.Unknown, "The mount table has no mount for the path.");

        return new(
            NetworkTypes.Contains(type) ? StorageKind.Network : StorageKind.Local,
            $"The file system type is {type}, mounted on {mountPoint}.");
    }

    /// <summary>True for <c>\\server\share</c> and <c>\\?\UNC\server\share</c>. False for the other <c>\\?\</c> and <c>\\.\</c> paths.</summary>
    internal static bool IsUnc(string finalPath) =>
        finalPath.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)
        || (finalPath.StartsWith(@"\\", StringComparison.Ordinal)
            && !finalPath.StartsWith(@"\\?\", StringComparison.Ordinal)
            && !finalPath.StartsWith(@"\\.\", StringComparison.Ordinal));

    /// <summary>The folder of <paramref name="folders"/> under <paramref name="home"/> that holds the path, or null.</summary>
    internal static string? SyncedFolder(string path, string home, IEnumerable<string> folders) =>
        home.Length == 0
            ? null
            : folders.Select(f => home.TrimEnd('/') + "/" + f).FirstOrDefault(f => path.StartsWith(f + "/", StringComparison.Ordinal));

    private static StorageProbeResult? Synced(string path, string home, IEnumerable<string> folders) =>
        SyncedFolder(path, home, folders) is { } folder
            ? new(StorageKind.Synced, $"The file is in the synced folder {folder}.")
            : null;

    private static bool IsUnder(string path, string folder) =>
        folder == "/" || path == folder || path.StartsWith(folder + "/", StringComparison.Ordinal);

    private static string RealPath(string path)
    {
        var resolved = realpath(path, IntPtr.Zero);
        if (resolved == IntPtr.Zero)
            throw new IOException($"The path '{path}' did not resolve (error {Marshal.GetLastPInvokeError()}).");
        try
        {
            return Marshal.PtrToStringUTF8(resolved)!;
        }
        finally
        {
            free(resolved);
        }
    }

    private static StorageProbeResult ProbeMacMount(string path)
    {
        const uint MntLocal = 0x1000;
        // struct statfs of macOS is 2168 bytes: f_flags is at offset 64, f_fstypename (16 bytes) at offset 72.
        var buffer = new byte[4096];
        var error = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
            ? statfs(path, buffer)
            : statfs_inode64(path, buffer); // on x64 the plain symbol is the old struct with 32-bit inodes
        if (error != 0)
            throw new IOException($"statfs failed for '{path}' (error {Marshal.GetLastPInvokeError()}).");

        var type = Encoding.ASCII.GetString(buffer, 72, 16).TrimEnd('\0');
        return new(
            (BitConverter.ToUInt32(buffer, 64) & MntLocal) == 0 ? StorageKind.Network : StorageKind.Local,
            $"The file system type is {type}.");
    }

    private static StorageProbeResult ProbeWindows(string path)
    {
        const uint DriveRemote = 4;
        var buffer = new char[32768];
        uint length;
        using (var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length)
            throw new IOException($"The final path of '{path}' is not available (error {Marshal.GetLastPInvokeError()}).");

        var finalPath = new string(buffer, 0, (int)length);
        if (IsUnc(finalPath))
            return new(StorageKind.Network, $"The final path is a UNC path: {finalPath}");

        var plain = finalPath.StartsWith(@"\\?\", StringComparison.Ordinal) ? finalPath[4..] : finalPath;
        var root = Path.GetPathRoot(plain)!;
        if (GetDriveTypeW(root) == DriveRemote)
            return new(StorageKind.Network, $"The drive {root} is a network drive.");

        // CF_SYNC_ROOT_INFO_BASIC (0) fills one 8-byte value. S_OK (0) means that the path is under a sync root.
        return CfGetSyncRootInfoByPath(plain, 0, out _, sizeof(long), out _) == 0
            ? new(StorageKind.Synced, "The file is under a cloud sync root.")
            : new(StorageKind.Local, $"The drive {root} is not a network drive, and the file is not under a cloud sync root.");
    }

#pragma warning disable SYSLIB1054 // DllImport needs no unsafe code; LibraryImport does.
    [DllImport("libc", SetLastError = true)]
    private static extern IntPtr realpath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr resolved);

    [DllImport("libc")]
    private static extern void free(IntPtr pointer);

    [DllImport("libc", SetLastError = true)]
    private static extern int statfs([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte[] buffer);

    [DllImport("libc", EntryPoint = "statfs$INODE64", SetLastError = true)]
    private static extern int statfs_inode64([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte[] buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint length, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetDriveTypeW(string root);

    [DllImport("cldapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CfGetSyncRootInfoByPath(string path, int infoClass, out long info, uint infoLength, out uint returnedLength);
#pragma warning restore SYSLIB1054
}

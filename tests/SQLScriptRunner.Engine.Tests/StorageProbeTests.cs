using System;
using System.IO;
using Xunit;

namespace SQLScriptRunner.Engine.Tests;

public sealed class StorageProbeTests
{
    // Lines in the format of /proc/self/mountinfo. The mount point is field 5; the type follows the " - " separator.
    private const string MountInfo = """
        25 1 8:2 / / rw,relatime shared:1 - ext4 /dev/sda2 rw,errors=remount-ro
        26 25 0:5 / /proc rw,nosuid,nodev,noexec,relatime shared:13 - proc proc rw
        40 25 8:3 / /home rw,relatime shared:30 - ext4 /dev/sda3 rw
        51 25 0:44 / /mnt/share rw,relatime shared:60 - cifs //files01/releases rw,vers=3.1.1
        52 51 8:17 / /mnt/share/usb rw,relatime shared:61 - ext4 /dev/sdb1 rw
        53 25 0:45 / /mnt/team\040files rw,relatime - nfs4 files02:/export/team rw,vers=4.2
        54 40 0:46 / /home/ana/remote rw,nosuid,nodev,relatime shared:62 master:3 - fuse.sshfs ana@build01:/srv rw
        55 25 0:47 / /run/user/1000/gvfs rw,nosuid,nodev,relatime shared:63 - fuse.gvfsd-fuse gvfsd-fuse rw
        56 25 0:48 / /mnt/first rw,relatime shared:64 - nfs files03:/export rw
        57 56 8:33 / /mnt/first rw,relatime shared:65 - ext4 /dev/sdc1 rw
        58 25 0:49 / /mnt/data rw,relatime shared:66 - fuse.portal portal rw
        """;

    [Theory]
    [InlineData("/mnt/share/releases.ssrw", StorageKind.Network, "cifs")]
    [InlineData("/mnt/team files/2026/releases.ssrw", StorageKind.Network, "nfs4")]
    [InlineData("/home/ana/remote/releases.ssrw", StorageKind.Network, "fuse.sshfs")]
    [InlineData("/run/user/1000/gvfs/smb-share:server=files01,share=releases/releases.ssrw", StorageKind.Network, "fuse.gvfsd-fuse")]
    [InlineData("/home/ana/releases.ssrw", StorageKind.Local, "ext4")]
    [InlineData("/srv/releases.ssrw", StorageKind.Local, "ext4")]
    [InlineData("/mnt/data/releases.ssrw", StorageKind.Local, "fuse.portal")]
    public void The_type_of_the_mount_gives_Network_or_Local(string path, StorageKind kind, string type)
    {
        var result = StorageProbe.FromMountInfo(MountInfo, path);

        Assert.Equal(kind, result.Kind);
        Assert.Contains(type, result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void The_longest_mount_point_prefix_wins()
    {
        Assert.Equal(StorageKind.Local, StorageProbe.FromMountInfo(MountInfo, "/mnt/share/usb/releases.ssrw").Kind);
    }

    [Fact]
    public void A_mount_point_matches_full_path_segments_only()
    {
        Assert.Equal(StorageKind.Local, StorageProbe.FromMountInfo(MountInfo, "/mnt/shared/releases.ssrw").Kind);
    }

    [Fact]
    public void The_later_of_two_mounts_on_one_mount_point_wins()
    {
        Assert.Equal(StorageKind.Local, StorageProbe.FromMountInfo(MountInfo, "/mnt/first/releases.ssrw").Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("this is not mountinfo")]
    [InlineData("25 1 8:2 / / rw,relatime shared:1")]
    public void Mountinfo_with_no_mount_for_the_path_gives_Unknown(string mountInfo)
    {
        Assert.Equal(StorageKind.Unknown, StorageProbe.FromMountInfo(mountInfo, "/home/ana/releases.ssrw").Kind);
    }

    [Theory]
    [InlineData(@"\\?\UNC\files01\releases\releases.ssrw", true)]
    [InlineData(@"\\files01\releases\releases.ssrw", true)]
    [InlineData(@"\\?\C:\Users\ana\releases.ssrw", false)]
    [InlineData(@"C:\Users\ana\releases.ssrw", false)]
    [InlineData(@"\\.\C:\Users\ana\releases.ssrw", false)]
    public void A_UNC_final_path_is_network_storage(string finalPath, bool isUnc)
    {
        Assert.Equal(isUnc, StorageProbe.IsUnc(finalPath));
    }

    [Theory]
    [InlineData("/Users/ana/Library/CloudStorage/OneDrive-Contoso/releases.ssrw", "/Users/ana/Library/CloudStorage")]
    [InlineData("/Users/ana/Library/Mobile Documents/com~apple~CloudDocs/releases.ssrw", "/Users/ana/Library/Mobile Documents")]
    [InlineData("/Users/ana/Documents/releases.ssrw", null)]
    [InlineData("/Users/ana/Library/CloudStorageOld/releases.ssrw", null)]
    [InlineData("/Users/ben/Library/CloudStorage/Dropbox/releases.ssrw", null)]
    public void The_macOS_path_rule(string path, string? syncedFolder)
    {
        Assert.Equal(syncedFolder, StorageProbe.SyncedFolder(path, "/Users/ana", StorageProbe.MacSyncedFolders));
    }

    [Theory]
    [InlineData("/home/ana/Dropbox/work/releases.ssrw", "/home/ana/Dropbox")]
    [InlineData("/home/ana/OneDrive/releases.ssrw", "/home/ana/OneDrive")]
    [InlineData("/home/ana/Nextcloud/releases.ssrw", "/home/ana/Nextcloud")]
    [InlineData("/home/ana/Documents/releases.ssrw", null)]
    [InlineData("/home/ana/Dropbox.old/releases.ssrw", null)]
    [InlineData("/srv/Dropbox/releases.ssrw", null)]
    public void The_Ubuntu_path_rule(string path, string? syncedFolder)
    {
        Assert.Equal(syncedFolder, StorageProbe.SyncedFolder(path, "/home/ana", StorageProbe.UbuntuSyncedFolders));
    }

    [Fact]
    public void A_file_in_the_temporary_folder_is_Local()
    {
        var folder = Directory.CreateTempSubdirectory("ssrw-probe-");
        try
        {
            var path = Path.Combine(folder.FullName, "releases.ssrw");
            File.WriteAllText(path, "");

            var result = StorageProbe.Probe(path);

            Assert.Equal(StorageKind.Local, result.Kind);
            Assert.NotEqual("", result.Reason);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_probe_error_gives_Unknown()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "releases.ssrw");

        Assert.Equal(StorageKind.Unknown, StorageProbe.Probe(missing).Kind);
    }
}

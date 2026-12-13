using System.Runtime.InteropServices;

namespace FileVault.Local;

/// <summary>
/// The volumes of a Mac as Finder shows them: the startup disk and what is mounted under <c>/Volumes</c>, minus the
/// mounts the system marks <c>nobrowse</c> (Recovery, Preboot, VM, simulator runtimes), each named by its volume name
/// (<c>ADATA UC300</c>, <c>Macintosh HD</c>) instead of its mount point.
/// </summary>
internal static partial class MacVolumes
{
    private const string VolumesFolder = "/Volumes/";

    // <sys/mount.h>: the mount is not to be shown in the user interface
    private const uint MntDontBrowse = 0x00100000;

    // struct statfs with 64-bit inodes: f_flags after the counters, fsid, owner and type; 2168 bytes in all
    private const int StatFsSize = 2168;
    private const int StatFsFlagsOffset = 64;

    /// <summary>Whether a mount point is a drive a person sees in Finder; reads the mount's flags.</summary>
    public static bool IsUserVisible(string mountPoint) =>
        IsUserVisible(mountPoint, IsNoBrowse(mountPoint));

    /// <summary>The root, or a volume right under <c>/Volumes</c> that is not marked <c>nobrowse</c>.</summary>
    public static bool IsUserVisible(string mountPoint, bool noBrowse)
    {
        if (noBrowse)
            return false;

        if (mountPoint == "/")
            return true;

        return mountPoint.StartsWith(VolumesFolder, StringComparison.Ordinal) &&
               mountPoint[VolumesFolder.Length..].TrimEnd('/') is { Length: > 0 } name &&
               !name.Contains('/');
    }

    /// <summary>
    /// A volume's name: the last part of <c>/Volumes/Name</c>, and for the root the name of the startup disk
    /// (<paramref name="startupDiskName"/>), or <c>/</c> when it is unknown.
    /// </summary>
    public static string DisplayName(string mountPoint, string? startupDiskName)
    {
        if (mountPoint == "/")
            return string.IsNullOrWhiteSpace(startupDiskName) ? mountPoint : startupDiskName;

        var name = Path.GetFileName(mountPoint.TrimEnd('/'));

        return string.IsNullOrWhiteSpace(name) ? mountPoint : name;
    }

    /// <summary>The startup disk's name: macOS lists it in <c>/Volumes</c> as a link to <c>/</c> ("Macintosh HD").</summary>
    public static string? StartupDiskName()
    {
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(VolumesFolder))
            {
                if (new DirectoryInfo(entry).LinkTarget is "/" or "/.")
                    return Path.GetFileName(entry);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    /// <summary>Whether the system marks the mount <c>nobrowse</c>; false when its flags cannot be read.</summary>
    public static bool IsNoBrowse(string mountPoint)
    {
        var buffer = new byte[StatFsSize];

        var result = RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? statfs_inode64(mountPoint, buffer)
            : statfs(mountPoint, buffer);

        return result == 0 && (BitConverter.ToUInt32(buffer, StatFsFlagsOffset) & MntDontBrowse) != 0;
    }

    // arm64 has only the 64-bit-inode statfs; on x86_64 plain statfs fills the old, shorter struct
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int statfs(string path, byte[] buffer);

    [LibraryImport("libc", EntryPoint = "statfs$INODE64", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int statfs_inode64(string path, byte[] buffer);
}

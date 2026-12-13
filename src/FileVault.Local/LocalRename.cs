using System.Runtime.InteropServices;

namespace FileVault.Local;

/// <summary>
/// Moves an item by renaming it when source and destination are on one volume — instantly, whatever its size.
/// </summary>
/// <remarks>
/// On Unix the path root is "/" for every volume, so it cannot tell a USB stick from the system disk, and
/// <see cref="File.Move(string, string, bool)"/> across volumes quietly copies the whole file before it returns —
/// with no progress and no cancel. So on Unix the move asks <c>rename(2)</c> itself, and <c>EXDEV</c> (another volume)
/// sends the caller to its own copy, which reports progress and can be stopped.
/// </remarks>
internal static partial class LocalRename
{
    // the same number on Linux and macOS
    private const int EXDEV = 18;

    /// <returns><c>false</c> when the destination is on another volume: nothing was moved.</returns>
    public static bool TryMoveFile(string source, string destination)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!OnSameDrive(source, destination))
                return false;

            File.Move(source, destination, overwrite: true);
            return true;
        }

        if (rename(source, destination) == 0)
            return true;

        if (Marshal.GetLastPInvokeError() == EXDEV)
            return false;

        // any other refusal: File.Move hits the same one and throws the exception .NET gives for it
        File.Move(source, destination, overwrite: true);
        return true;
    }

    /// <returns><c>false</c> when the destination is on another volume: nothing was moved.</returns>
    public static bool TryMoveDirectory(string source, string destination)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!OnSameDrive(source, destination))
                return false;

            Directory.Move(source, destination);
            return true;
        }

        // rename(2) would replace an empty folder there; Directory.Move refuses any existing destination
        if (Directory.Exists(destination) || File.Exists(destination))
        {
            Directory.Move(source, destination);
            return true;
        }

        if (rename(source, destination) == 0)
            return true;

        if (Marshal.GetLastPInvokeError() == EXDEV)
            return false;

        Directory.Move(source, destination);
        return true;
    }

    private static bool OnSameDrive(string path1, string path2) =>
        string.Equals(Path.GetPathRoot(path1), Path.GetPathRoot(path2), StringComparison.OrdinalIgnoreCase);

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int rename(string oldPath, string newPath);
}

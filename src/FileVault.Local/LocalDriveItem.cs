using FileVault.Core;

namespace FileVault.Local;

public sealed class LocalDriveItem : IDriveItem
{
    private readonly DirectoryInfo _dirInfo;
    private readonly ILocalRecycleBin? _recycleBin;

    public LocalDriveItem(DriveInfo drive, ILocalRecycleBin? recycleBin = null)
    {
        _recycleBin = recycleBin;
        _dirInfo = drive.RootDirectory;
        TotalSize = drive.IsReady ? drive.TotalSize : 0;
        TotalFreeSpace = drive.IsReady ? drive.TotalFreeSpace : 0;
        IsUserVisible = ComputeIsUserVisible(drive.Name);
        Name = OperatingSystem.IsMacOS()
            ? MacVolumes.DisplayName(drive.Name, drive.Name == "/" ? MacVolumes.StartupDiskName() : null)
            : drive.Name;
    }

    /// <summary>
    /// The drive's name: on a Mac the volume's name as Finder shows it ("ADATA UC300", "Macintosh HD"), elsewhere
    /// the drive's root (<c>C:\</c>, <c>/media/usb</c>). <see cref="FullName"/> is the path either way.
    /// </summary>
    public string Name { get; }
    public string FullName => _dirInfo.FullName;
    public bool IsHidden => false;
    public bool IsSystem => false;
    public DateTimeOffset ChangedDate => _dirInfo.LastWriteTime;
    public long? Size => null;
    public long TotalSize { get; }
    public long TotalFreeSpace { get; }
    public bool IsUserVisible { get; }

    public IFileProvider CreateProvider() => new LocalFileProvider(_dirInfo.FullName, _recycleBin);

    // macOS: the root and /Volumes/<name>, minus the system's nobrowse mounts (Recovery, Preboot, VM) Finder hides
    private static bool ComputeIsUserVisible(string name) =>
        !OperatingSystem.IsMacOS() || MacVolumes.IsUserVisible(name);
}

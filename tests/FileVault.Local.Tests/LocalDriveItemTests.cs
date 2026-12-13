using FileVault.Local;

namespace FileVault.Local.Tests;

[TestFixture]
public class LocalDriveItemTests
{
    [TestCase("/", false, true)]
    [TestCase("/Volumes/ADATA UC300", false, true)]
    [TestCase("/Volumes/ADATA UC300/", false, true)]
    [TestCase("/Volumes/Recovery", true, false)]
    [TestCase("/System/Volumes/Data", false, false)]
    [TestCase("/Library/Developer/CoreSimulator/Volumes/iOS_23F77", false, false)]
    [TestCase("/Volumes/", false, false)]
    [TestCase("/Volumes/USB/inner", false, false)]
    public void On_a_Mac_only_the_root_and_browsable_volumes_are_drives(string mountPoint, bool noBrowse, bool expected) =>
        Assert.That(MacVolumes.IsUserVisible(mountPoint, noBrowse), Is.EqualTo(expected));

    [TestCase("/Volumes/ADATA UC300", "Macintosh HD", "ADATA UC300")]
    [TestCase("/Volumes/USB/", null, "USB")]
    [TestCase("/", "Macintosh HD", "Macintosh HD")]
    [TestCase("/", null, "/")]
    public void A_Mac_volume_is_named_as_in_Finder(string mountPoint, string? startupDisk, string expected) =>
        Assert.That(MacVolumes.DisplayName(mountPoint, startupDisk), Is.EqualTo(expected));

    [Test]
    public void The_system_volumes_finder_hides_are_not_user_visible()
    {
        if (!OperatingSystem.IsMacOS())
            Assert.Ignore("macOS only");

        Assert.That(MacVolumes.IsNoBrowse("/"), Is.False);

        if (Directory.Exists("/System/Volumes/VM"))
            Assert.That(MacVolumes.IsNoBrowse("/System/Volumes/VM"), Is.True);

        var drives = DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => new LocalDriveItem(d)).ToList();
        var root = drives.Single(d => d.FullName == "/");

        Assert.That(root.IsUserVisible, Is.True);
        Assert.That(root.Name, Is.Not.Empty.And.Not.Contains("/").Or.EqualTo("/"));
        Assert.That(drives.Where(d => d.IsUserVisible).Select(d => d.FullName),
            Has.None.StartsWith("/System/Volumes/"));
        Assert.That(drives.Where(d => d.IsUserVisible && d.FullName != "/").Select(d => d.Name),
            Has.None.Contains("/"));
    }

    [Test]
    public void Elsewhere_a_drive_keeps_its_root_as_its_name()
    {
        if (OperatingSystem.IsMacOS())
            Assert.Ignore("not macOS");

        foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady))
            Assert.That(new LocalDriveItem(drive).Name, Is.EqualTo(drive.Name));
    }
}

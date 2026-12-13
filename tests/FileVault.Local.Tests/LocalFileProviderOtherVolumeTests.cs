using System.Diagnostics;
using FileVault.Core;
using FileVault.Local;

namespace FileVault.Local.Tests;

/// <summary>
/// A move to another volume — a USB stick — on macOS and Linux, where every path's root is "/".
/// The other volume is a disk image attached for the fixture on a Mac and <c>/dev/shm</c> (tmpfs) on Linux.
/// </summary>
[TestFixture]
[NonParallelizable]
public class LocalFileProviderOtherVolumeTests
{
    private const int FileSize = 16 * 1024 * 1024;

    private string _sourceDir = null!;
    private string _otherVolumeDir = null!;
    private string? _image;
    private string? _mountPoint;

    [OneTimeSetUp]
    public void AttachOtherVolume()
    {
        if (OperatingSystem.IsMacOS())
        {
            var work = Path.Combine(Path.GetTempPath(), "filevault-volume-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            _image = Path.Combine(work, "stick.dmg");
            _mountPoint = Path.Combine(work, "mnt");
            Directory.CreateDirectory(_mountPoint);

            Run("hdiutil", "create", "-size", "64m", "-fs", "HFS+", "-volname", "FileVaultStick", _image);
            Run("hdiutil", "attach", _image, "-nobrowse", "-mountpoint", _mountPoint);
            _otherVolumeDir = _mountPoint;
        }
        else if (OperatingSystem.IsLinux() && Directory.Exists("/dev/shm"))
        {
            _otherVolumeDir = "/dev/shm";
        }
        else
        {
            Assert.Ignore("Windows tells volumes apart by the path's root");
        }
    }

    [OneTimeTearDown]
    public void DetachOtherVolume()
    {
        if (_mountPoint is not null)
            Run("hdiutil", "detach", _mountPoint, "-force");
        if (_image is not null)
            Directory.Delete(Path.GetDirectoryName(_image)!, recursive: true);
    }

    [SetUp]
    public void SetUp()
    {
        _sourceDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_sourceDir);
        _otherVolumeDir = Path.Combine(_mountPoint ?? "/dev/shm", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_otherVolumeDir);
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_sourceDir, recursive: true);
        Directory.Delete(_otherVolumeDir, recursive: true);
    }

    [Test]
    public async Task MoveFileInAsync_OtherVolume_CopiesWithProgressAndRemovesSource()
    {
        var sourcePath = Path.Combine(_sourceDir, "big.bin");
        var content = new byte[FileSize];
        Random.Shared.NextBytes(content);
        await File.WriteAllBytesAsync(sourcePath, content);

        var provider = new LocalFileProvider(_otherVolumeDir);
        var destination = Path.Combine(_otherVolumeDir, "big.bin");
        var progress = new RecordingProgress();

        var result = await provider.MoveFileInAsync(new SystemFileItem(new FileInfo(sourcePath)), destination, progress);

        Assert.That(result.Exception, Is.Null);
        Assert.That(File.Exists(sourcePath), Is.False, "the source is gone");
        Assert.That(await File.ReadAllBytesAsync(destination), Is.EqualTo(content));
        Assert.That(progress.Values.Any(v => v is > 0 and < 1), Is.True,
            "a copy across volumes reports as it goes, not only at the end");
    }

    [Test]
    public void MoveFileInAsync_OtherVolume_DoesNotHoldTheCallersThread()
    {
        var sourcePath = Path.Combine(_sourceDir, "big.bin");
        File.WriteAllBytes(sourcePath, new byte[FileSize]);

        var provider = new LocalFileProvider(_otherVolumeDir);
        var task = provider.MoveFileInAsync(new SystemFileItem(new FileInfo(sourcePath)),
            Path.Combine(_otherVolumeDir, "big.bin"), new RecordingProgress());

        Assert.That(task.IsCompleted, Is.False, "the call returned at once, the move goes on");
        Assert.That(task.Result.Exception, Is.Null);
    }

    [Test]
    public async Task MoveFileInAsync_OtherVolume_Cancelled_KeepsSourceAndLeavesNothing()
    {
        var sourcePath = Path.Combine(_sourceDir, "big.bin");
        await File.WriteAllBytesAsync(sourcePath, new byte[FileSize]);

        using var cts = new CancellationTokenSource();
        var progress = new RecordingProgress(onReport: _ => cts.Cancel());
        var provider = new LocalFileProvider(_otherVolumeDir);

        var result = await provider.MoveFileInAsync(new SystemFileItem(new FileInfo(sourcePath)),
            Path.Combine(_otherVolumeDir, "big.bin"), progress, cts.Token);

        Assert.That(result.Exception, Is.InstanceOf<OperationCanceledException>());
        Assert.That(File.Exists(sourcePath), Is.True, "the source stays");
        Assert.That(Directory.EnumerateFileSystemEntries(_otherVolumeDir), Is.Empty);
    }

    [Test]
    public async Task TryMoveFolderAsync_OtherVolume_IsLeftToTheOrchestrator()
    {
        var folder = Path.Combine(_sourceDir, "photos");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "a.txt"), "a");

        var provider = new LocalFileProvider(_otherVolumeDir);
        var result = await provider.TryMoveFolderAsync(new SystemFolderItem(new DirectoryInfo(folder)),
            Path.Combine(_otherVolumeDir, "photos"), new RecordingProgress());

        Assert.That(result.Value, Is.InstanceOf<FolderOperationNotHandled>());
        Assert.That(Directory.Exists(folder), Is.True, "nothing moved yet");
    }

    [Test]
    public async Task MoveFileInAsync_SameVolume_IsARename()
    {
        var sourcePath = Path.Combine(_sourceDir, "big.bin");
        await File.WriteAllBytesAsync(sourcePath, new byte[FileSize]);
        var targetDir = Directory.CreateDirectory(Path.Combine(_sourceDir, "target")).FullName;
        var progress = new RecordingProgress();

        var result = await new LocalFileProvider(targetDir).MoveFileInAsync(
            new SystemFileItem(new FileInfo(sourcePath)), Path.Combine(targetDir, "big.bin"), progress);

        Assert.That(result.Exception, Is.Null);
        Assert.That(File.Exists(sourcePath), Is.False);
        Assert.That(new FileInfo(Path.Combine(targetDir, "big.bin")).Length, Is.EqualTo(FileSize));
        Assert.That(progress.Values, Is.EqualTo(new[] { 1.0 }), "no copy: one report, at the end");
    }

    [Test]
    public async Task TryMoveFolderAsync_SameVolume_MovesIt()
    {
        var folder = Path.Combine(_sourceDir, "photos");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "a.txt"), "a");
        var destination = Path.Combine(_sourceDir, "moved");

        var result = await new LocalFileProvider(_sourceDir).TryMoveFolderAsync(
            new SystemFolderItem(new DirectoryInfo(folder)), destination, new RecordingProgress());

        Assert.That(result.Value, Is.InstanceOf<FolderOperationDone>());
        Assert.That(File.Exists(Path.Combine(destination, "a.txt")), Is.True);
        Assert.That(Directory.Exists(folder), Is.False);
    }

    private static void Run(string file, params string[] args)
    {
        using var process = Process.Start(new ProcessStartInfo(file, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;
        var error = process.StandardError.ReadToEnd();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            Assert.Ignore($"{file} {string.Join(' ', args)}: {error}");
    }

    private sealed class RecordingProgress(Action<double>? onReport = null) : IProgress<double>
    {
        private readonly List<double> _values = [];

        public IReadOnlyList<double> Values
        {
            get { lock (_values) return _values.ToList(); }
        }

        public void Report(double value)
        {
            lock (_values) _values.Add(value);
            onReport?.Invoke(value);
        }
    }
}

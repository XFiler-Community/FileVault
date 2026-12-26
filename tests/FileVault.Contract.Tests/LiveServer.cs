using System.Diagnostics;
using System.Security.Cryptography;
using FileVault.Core;

namespace FileVault.Contract.Tests;

/// <summary>
/// The account of a real server for the opt-in live tests, from <c>FILEVAULT_LIVE_*</c>; <c>scripts/live-check.sh</c>
/// asks for them. Every test works in its own new folder and deletes it afterwards.
/// </summary>
public static class LiveServer
{
    public const string UmlautName = "Übergröße #1 100% (Kopie) – ß.bin";

    public static string? Get(string name) =>
        Environment.GetEnvironmentVariable($"FILEVAULT_LIVE_{name}") is { Length: > 0 } value ? value : null;

    public static string GetOrIgnore(string name)
    {
        if (Get(name) is { } value)
            return value;

        Assert.Ignore($"Set FILEVAULT_LIVE_{name} (scripts/live-check.sh) to test against a real server.");
        return null!;
    }

    public static string NewFolderName() => $"filevault-live-{Guid.NewGuid():N}";

    /// <summary>Uploads a file with an awkward name, finds it in the listing, reads it back; prints the speed.</summary>
    public static async Task CheckLargeFileAsync(IFileProvider provider, string destination)
    {
        var data = RandomNumberGenerator.GetBytes(20 * 1024 * 1024);
        var local = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.bin");

        try
        {
            var watch = Stopwatch.StartNew();
            var upload = await provider.CopyFileInAsync(new MemoryFile(UmlautName, data), destination, new Progress<double>());
            var up = watch.Elapsed;
            Assert.That(upload.IsSuccess, Is.True, upload.ErrorMessage);
            Assert.That(upload.Result!.Size, Is.EqualTo(data.Length));

            var items = await provider.GetItemsAsync(FileProviderFilter.ShowAll).ToListAsync();
            var file = (IFileItem)items.Single();
            Assert.That(file.Name, Is.EqualTo(UmlautName));
            Assert.That(file.Size, Is.EqualTo(data.Length));

            watch.Restart();
            var (stream, _) = await file.OpenReadAsync();
            await using (stream)
            await using (var target = File.Create(local))
                await stream.CopyToAsync(target);
            var down = watch.Elapsed;

            Assert.That(await File.ReadAllBytesAsync(local), Is.EqualTo(data));
            await TestContext.Progress.WriteLineAsync(
                $"20 MB: up {20 / up.TotalSeconds:F1} MB/s, down {20 / down.TotalSeconds:F1} MB/s");
        }
        finally
        {
            File.Delete(local);
        }
    }

    private sealed class MemoryFile(string name, byte[] data) : IFileItem
    {
        public string Name => name;
        public string FullName => "/elsewhere/" + name;
        public bool IsHidden => false;
        public bool IsSystem => false;
        public DateTimeOffset ChangedDate => DateTimeOffset.Now;
        long? IFileProviderItem.Size => data.Length;
        public long Size => data.Length;
        public string Extension => Path.GetExtension(name);
        public string NameWithoutExtension => Path.GetFileNameWithoutExtension(name);

        public Task<(Stream stream, long totalBytes)> OpenReadAsync(CancellationToken ct = default) =>
            Task.FromResult<(Stream, long)>((new MemoryStream(data), data.Length));

        public Task DeleteAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}

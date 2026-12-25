using FileVault.Contract.Tests;
using FileVault.Core;

namespace FileVault.WebDav.Tests;

/// <summary>
/// The contract against <c>rclone serve webdav</c>. Each test gets a folder whose name has a space, Cyrillic
/// letters, <c>#</c> and <c>%</c>, so every request exercises the URL encoding.
/// </summary>
[TestFixture]
[Category("Integration")]
public class WebDavFileProviderContractTests : FileProviderContractTests
{
    private RcloneWebDavServer _server = null!;
    private WebDavConnection _connection = null!;
    private string _folder = null!;

    private string LocalFolder => Path.Combine(_server.RootDirectory, _folder);

    [OneTimeSetUp]
    public async Task StartServer()
    {
        _server = await RcloneWebDavServer.StartOrIgnoreAsync();
        _connection = _server.CreateConnection();
    }

    [OneTimeTearDown]
    public async Task StopServer()
    {
        _connection?.Dispose();

        if (_server is not null)
            await _server.DisposeAsync();
    }

    protected override Task<IFileProvider> CreateProviderAsync()
    {
        _folder = $"Тест #{Guid.NewGuid():N} 100%";
        Directory.CreateDirectory(LocalFolder);
        return Task.FromResult<IFileProvider>(new WebDavFileProvider(_connection, _folder));
    }

    protected override Task SeedFileAsync(string name, byte[] content) =>
        File.WriteAllBytesAsync(Path.Combine(LocalFolder, name), content);

    protected override Task SeedFolderAsync(string name)
    {
        Directory.CreateDirectory(Path.Combine(LocalFolder, name));
        return Task.CompletedTask;
    }

    protected override Task<byte[]> ReadFileAsync(string name) => File.ReadAllBytesAsync(Path.Combine(LocalFolder, name));

    protected override Task<bool> FileExistsAsync(string name) => Task.FromResult(File.Exists(Path.Combine(LocalFolder, name)));

    protected override string GetDestPath(string name) => _connection.GetFullName($"{_folder}/{name}");

    [Test]
    public async Task MoveFileInAsync_StatFailsAfterTheMove_StillReportsTheFile()
    {
        // The rename leaves the source name free, so MOVE is the only request before the PROPFIND.
        await SeedFileAsync("a.bin", [1, 2, 3]);
        var source = (IFileItem)(await Provider.GetItemsAsync(FileProviderFilter.ShowAll).ToListAsync()).Single();
        using var cts = new CancellationTokenSource();

        var result = await Provider.MoveFileInAsync(source, GetDestPath("b.bin"), new CancelWhenDone(cts), cts.Token);

        Assert.That(cts.IsCancellationRequested, Is.True);
        await AssertIsTheFileAsync(result, "b.bin", [1, 2, 3]);
        Assert.That(result.Result!.ChangedDate, Is.EqualTo(source.ChangedDate));
    }

    public override Task TearDown()
    {
        if (_folder is not null && Directory.Exists(LocalFolder))
            Directory.Delete(LocalFolder, recursive: true);

        return Task.CompletedTask;
    }
}

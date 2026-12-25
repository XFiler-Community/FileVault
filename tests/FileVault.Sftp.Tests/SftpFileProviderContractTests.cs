using FileVault.Contract.Tests;
using FileVault.Core;
using Renci.SshNet;

namespace FileVault.Sftp.Tests;

/// <summary>The contract against <c>rclone serve sftp</c>.</summary>
[TestFixture]
[Category("Integration")]
public class SftpFileProviderContractTests : FileProviderContractTests
{
    private RcloneServer _server = null!;
    private SftpClient _client = null!;
    private string _folder = null!;

    private string LocalFolder => Path.Combine(_server.RootDirectory, _folder);

    [OneTimeSetUp]
    public async Task StartServer()
    {
        _server = await RcloneServer.StartOrIgnoreAsync("sftp");
        _client = new SftpClient("127.0.0.1", _server.Port, RcloneServer.UserName, RcloneServer.Password);
        await _client.ConnectAsync(CancellationToken.None);
    }

    [OneTimeTearDown]
    public async Task StopServer()
    {
        _client?.Dispose();

        if (_server is not null)
            await _server.DisposeAsync();
    }

    protected override Task<IFileProvider> CreateProviderAsync()
    {
        _folder = $"Тест {Guid.NewGuid():N}";
        Directory.CreateDirectory(LocalFolder);
        return Task.FromResult<IFileProvider>(new SftpFileProvider(_client, "/" + _folder));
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

    protected override string GetDestPath(string name) => $"/{_folder}/{name}";

    public override Task TearDown()
    {
        if (_folder is not null && Directory.Exists(LocalFolder))
            Directory.Delete(LocalFolder, recursive: true);

        return Task.CompletedTask;
    }

    [Test]
    public async Task MoveFileInAsync_StatFailsAfterTheMove_ReturnsTheKnownSizeAndDate()
    {
        await SeedFileAsync("a.bin", [1, 2, 3]);
        var source = (IFileItem)(await Provider.GetItemsAsync(FileProviderFilter.ShowAll).ToListAsync()).Single();
        using var cts = new CancellationTokenSource();

        // Reported once the server has renamed the file, so only the stat after it is cancelled.
        var result = await Provider.MoveFileInAsync(source, GetDestPath("b.bin"), new CancelWhenDone(cts), cts.Token);

        Assert.That(cts.IsCancellationRequested, Is.True);
        await AssertIsTheFileAsync(result, "b.bin", [1, 2, 3]);
        Assert.That(result.Result!.ChangedDate, Is.EqualTo(source.ChangedDate));
    }
}

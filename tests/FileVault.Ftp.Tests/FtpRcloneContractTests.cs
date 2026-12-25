using FileVault.Contract.Tests;
using FileVault.Core;
using FluentFTP;

namespace FileVault.Ftp.Tests;

/// <summary>The contract against <c>rclone serve ftp</c>: no Docker needed.</summary>
[TestFixture]
[Category("Integration")]
public class FtpRcloneContractTests : FileProviderContractTests
{
    private RcloneServer _server = null!;
    private AsyncFtpClient _client = null!;
    private string _folder = null!;

    private string LocalFolder => Path.Combine(_server.RootDirectory, _folder);

    [OneTimeSetUp]
    public async Task StartServer()
    {
        _server = await RcloneServer.StartOrIgnoreAsync("ftp");
        _client = new AsyncFtpClient("127.0.0.1", RcloneServer.UserName, RcloneServer.Password, _server.Port);
        _client.Config.DataConnectionType = FtpDataConnectionType.PASV;
        await _client.Connect();
    }

    [OneTimeTearDown]
    public async Task StopServer()
    {
        if (_client is not null)
        {
            await _client.Disconnect();
            _client.Dispose();
        }

        if (_server is not null)
            await _server.DisposeAsync();
    }

    protected override Task<IFileProvider> CreateProviderAsync()
    {
        _folder = $"test_{Guid.NewGuid():N}";
        Directory.CreateDirectory(LocalFolder);
        return Task.FromResult<IFileProvider>(new FtpFileProvider(_client, "/" + _folder));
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
    public async Task CopyFileInAsync_ReadBackFails_ReturnsTheKnownSize()
    {
        using var cts = new CancellationTokenSource();

        // Reported once the upload is over, so only the MLST after it is cancelled.
        var result = await Provider.CopyFileInAsync(new ContentFileItem("a.bin", [1, 2, 3]), GetDestPath("a.bin"),
            new CancelWhenDone(cts), cts.Token);

        Assert.That(cts.IsCancellationRequested, Is.True);
        await AssertIsTheFileAsync(result, "a.bin", [1, 2, 3]);
        Assert.That(result.Result!.ChangedDate, Is.EqualTo(DateTimeOffset.Now).Within(TimeSpan.FromMinutes(1)));
    }
}

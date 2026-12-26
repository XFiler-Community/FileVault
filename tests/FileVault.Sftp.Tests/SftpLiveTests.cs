using FileVault.Contract.Tests;
using FileVault.Core;
using Renci.SshNet;

namespace FileVault.Sftp.Tests;

/// <summary>The contract against a real SFTP server; opt in with <c>scripts/live-check.sh</c>.</summary>
[TestFixture]
[Category("Live")]
public class SftpLiveTests : FileProviderContractTests
{
    private SftpClient? _client;
    private string? _folder;

    private SftpClient Client => _client!;

    [OneTimeSetUp]
    public async Task Connect()
    {
        var host = LiveServer.GetOrIgnore("SFTP_HOST");
        _client = new SftpClient(host, int.Parse(LiveServer.Get("SFTP_PORT") ?? "22"),
            LiveServer.GetOrIgnore("USER"), LiveServer.GetOrIgnore("PASSWORD"));
        _client.HostKeyReceived += (_, e) =>
            TestContext.Progress.WriteLine($"Host key {e.HostKeyName} SHA256:{e.FingerPrintSHA256}");
        await _client.ConnectAsync(CancellationToken.None);
        await TestContext.Progress.WriteLineAsync($"{_client.ConnectionInfo.ServerVersion}, folder {_client.WorkingDirectory}");
    }

    [OneTimeTearDown]
    public void Disconnect() => _client?.Dispose();

    protected override Task<IFileProvider> CreateProviderAsync()
    {
        _folder = $"{Client.WorkingDirectory.TrimEnd('/')}/{LiveServer.NewFolderName()}";
        Client.CreateDirectory(_folder);
        return Task.FromResult<IFileProvider>(new SftpFileProvider(Client, _folder));
    }

    protected override Task SeedFileAsync(string name, byte[] content)
    {
        Client.WriteAllBytes(GetDestPath(name), content);
        return Task.CompletedTask;
    }

    protected override Task SeedFolderAsync(string name)
    {
        Client.CreateDirectory(GetDestPath(name));
        return Task.CompletedTask;
    }

    protected override Task<byte[]> ReadFileAsync(string name) => Task.FromResult(Client.ReadAllBytes(GetDestPath(name)));

    protected override Task<bool> FileExistsAsync(string name) => Task.FromResult(Client.Exists(GetDestPath(name)));

    protected override string GetDestPath(string name) => $"{_folder}/{name}";

    public override Task TearDown()
    {
        if (_folder is { } folder)
        {
            _folder = null;
            DeleteFolder(folder);
        }

        return Task.CompletedTask;
    }

    [Test]
    public Task LargeFileWithUmlauts_RoundTrips() =>
        LiveServer.CheckLargeFileAsync(Provider, GetDestPath(LiveServer.UmlautName));

    private void DeleteFolder(string folder)
    {
        foreach (var entry in Client.ListDirectory(folder).Where(e => e.Name is not ("." or "..")))
        {
            if (entry.IsDirectory)
                DeleteFolder(entry.FullName);
            else
                Client.DeleteFile(entry.FullName);
        }

        Client.DeleteDirectory(folder);
    }
}

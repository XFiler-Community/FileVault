using System.Net;
using System.Net.Http.Headers;
using System.Text;
using FileVault.Contract.Tests;
using FileVault.Core;

namespace FileVault.WebDav.Tests;

/// <summary>
/// The contract against a real WebDAV server; opt in with <c>scripts/live-check.sh</c>. Files are seeded and checked
/// with plain requests, not through the library.
/// </summary>
[TestFixture]
[Category("Live")]
public class WebDavLiveTests : FileProviderContractTests
{
    private WebDavConnection? _connection;
    private HttpClient? _http;
    private Uri _root = null!;
    private string? _folder;

    [OneTimeSetUp]
    public async Task Connect()
    {
        _root = new Uri(LiveServer.GetOrIgnore("WEBDAV_URL").TrimEnd('/') + "/");
        var user = LiveServer.GetOrIgnore("USER");
        var password = LiveServer.GetOrIgnore("PASSWORD");
        _connection = new WebDavConnection { BaseUri = _root, UserName = user, Password = password };
        _http = new HttpClient();
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}")));

        var drive = await _connection.GetDriveAsync();
        await TestContext.Progress.WriteLineAsync($"WebDAV quota: free {drive.TotalFreeSpace}, total {drive.TotalSize}");
    }

    [OneTimeTearDown]
    public void Disconnect()
    {
        _connection?.Dispose();
        _http?.Dispose();
    }

    protected override async Task<IFileProvider> CreateProviderAsync()
    {
        _folder = LiveServer.NewFolderName();
        await SendAsync("MKCOL", "");
        return new WebDavFileProvider(_connection!, _folder);
    }

    protected override Task SeedFileAsync(string name, byte[] content) => SendAsync("PUT", name, content);

    protected override Task SeedFolderAsync(string name) => SendAsync("MKCOL", name + "/");

    protected override Task<byte[]> ReadFileAsync(string name) => _http!.GetByteArrayAsync(Address(name));

    protected override async Task<bool> FileExistsAsync(string name)
    {
        using var response = await _http!.SendAsync(new HttpRequestMessage(HttpMethod.Head, Address(name)));
        return response.StatusCode != HttpStatusCode.NotFound && response.EnsureSuccessStatusCode().IsSuccessStatusCode;
    }

    protected override string GetDestPath(string name) => _connection!.GetFullName($"{_folder}/{name}");

    public override async Task TearDown()
    {
        if (_folder is null)
            return;

        await SendAsync("DELETE", "");
        _folder = null;
    }

    [Test]
    public Task LargeFileWithUmlauts_RoundTrips() =>
        LiveServer.CheckLargeFileAsync(Provider, GetDestPath(LiveServer.UmlautName));

    private Uri Address(string path) =>
        new(_root, $"{_folder}/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}");

    private async Task SendAsync(string method, string path, byte[]? content = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), Address(path));

        if (content is not null)
            request.Content = new ByteArrayContent(content);

        using var response = await _http!.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }
}

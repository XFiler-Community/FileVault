using System.Net;
using System.Security.Cryptography;
using FileVault.Contract.Tests;
using FileVault.Core;

namespace FileVault.S3.Tests;

/// <summary>
/// The contract against a real bucket (R2, B2, MinIO…); opt in with <c>scripts/live-check.sh</c>. Files are seeded and
/// checked with plain presigned requests, not through the library.
/// </summary>
[TestFixture]
[Category("Live")]
public class S3LiveTests : FileProviderContractTests
{
    private const int MiB = 1024 * 1024;

    private S3Connection? _connection;
    private HttpClient? _http;
    private string? _folder;

    [OneTimeSetUp]
    public async Task Connect()
    {
        _connection = NewConnection(LiveServer.Get("S3_PATH_STYLE") == "1");
        _http = new HttpClient();
        await _connection.Client.ListAsync("", "/", null, 1, CancellationToken.None);
    }

    [OneTimeTearDown]
    public void Disconnect() => _http?.Dispose();

    protected override Task<IFileProvider> CreateProviderAsync()
    {
        _folder = LiveServer.NewFolderName();
        return Task.FromResult<IFileProvider>(new S3FileProvider(_connection!, _folder));
    }

    protected override Task SeedFileAsync(string name, byte[] content) => SendAsync(HttpMethod.Put, name, content);

    protected override Task SeedFolderAsync(string name) => SendAsync(HttpMethod.Put, name + "/", []);

    protected override Task<byte[]> ReadFileAsync(string name) => _http!.GetByteArrayAsync(Address(HttpMethod.Get, name));

    protected override async Task<bool> FileExistsAsync(string name)
    {
        using var response = await _http!.SendAsync(new HttpRequestMessage(HttpMethod.Head, Address(HttpMethod.Head, name)));
        return response.StatusCode != HttpStatusCode.NotFound && response.EnsureSuccessStatusCode().IsSuccessStatusCode;
    }

    protected override string GetDestPath(string name) => _connection!.FullName($"{_folder}/{name}");

    public override async Task TearDown()
    {
        if (_folder is null)
            return;

        var keys = await _connection!.Client.ListAllAsync(_folder + "/").Select(o => o.Key).ToListAsync();

        if (keys.Count > 0)
            await _connection.Client.DeleteManyAsync(keys, CancellationToken.None);

        _folder = null;
    }

    [Test]
    public Task LargeFileWithUmlauts_RoundTrips() =>
        LiveServer.CheckLargeFileAsync(Provider, GetDestPath(LiveServer.UmlautName));

    [TestCase(true)]
    [TestCase(false)]
    public async Task Upload_InParts_ArrivesWhole(bool reportLength)
    {
        var connection = NewConnection(_connection!.ForcePathStyle, 6 * MiB, 5 * MiB);
        var data = RandomNumberGenerator.GetBytes(12 * MiB + 123);

        var result = await new S3FileProvider(connection, _folder!).CopyFileInAsync(
            new MemoryFileItem("parts.bin", data, reportLength), GetDestPath("parts.bin"), new Progress<double>());

        Assert.That(result.IsSuccess, Is.True, result.ErrorMessage);
        Assert.That(result.Result!.Size, Is.EqualTo(data.Length));
        Assert.That((await ReadFileAsync("parts.bin")).AsSpan().SequenceEqual(data), Is.True);
    }

    [Test]
    public async Task Upload_InPartsThatFails_KeepsTheOldFile()
    {
        await SeedFileAsync("keep.bin", [7]);
        var connection = NewConnection(_connection!.ForcePathStyle, 6 * MiB, 5 * MiB);

        var result = await new S3FileProvider(connection, _folder!).CopyFileInAsync(
            new MemoryFileItem("keep.bin", RandomNumberGenerator.GetBytes(12 * MiB), failAfter: 7 * MiB),
            GetDestPath("keep.bin"), new Progress<double>());

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(await ReadFileAsync("keep.bin"), Is.EqualTo(new byte[] { 7 }));
    }

    [Test]
    public async Task ServerCopy_InParts_IsDoneByTheServer()
    {
        var connection = NewConnection(_connection!.ForcePathStyle, 6 * MiB, 5 * MiB);
        var data = RandomNumberGenerator.GetBytes(13 * MiB);
        await SeedFileAsync("big.bin", data);
        var uploadId = await connection.Client.CreateMultipartUploadAsync($"{_folder}/copy.bin", CancellationToken.None);
        var etags = new List<string>();

        for (long first = 0; first < data.Length; first += 6 * MiB)
            etags.Add(await connection.Client.UploadPartCopyAsync($"{_folder}/copy.bin", uploadId, etags.Count + 1,
                connection.Bucket, $"{_folder}/big.bin", first, Math.Min(first + 6 * MiB, data.Length) - 1,
                CancellationToken.None));

        await connection.Client.CompleteMultipartUploadAsync($"{_folder}/copy.bin", uploadId, etags, CancellationToken.None);

        Assert.That((await ReadFileAsync("copy.bin")).AsSpan().SequenceEqual(data), Is.True);
    }

    [Test]
    public async Task Folder_WithAwkwardNames_IsRenamedAndDeletedWhole()
    {
        string[] names = ["a+b & c.txt", "Файл ё.txt", "q=#'()!~$@,;.txt", "tief/unten/ß.txt"];

        foreach (var name in names)
            await SeedFileAsync("Übergröße 1%/" + name, [1]);

        var folder = (await Provider.GetItemsAsync(FileProviderFilter.ShowAll).ToListAsync()).OfType<IFolderItem>().Single();
        var renamed = await Provider.RenameAsync(folder, "neu + alt");
        Assert.That(renamed.IsSuccess, Is.True, renamed.ErrorMessage);

        foreach (var name in names)
        {
            Assert.That(await FileExistsAsync("neu + alt/" + name), Is.True, name);
            Assert.That(await FileExistsAsync("Übergröße 1%/" + name), Is.False, name);
        }

        folder = (await Provider.GetItemsAsync(FileProviderFilter.ShowAll).ToListAsync()).OfType<IFolderItem>().Single();
        var deleted = await Provider.DeleteAsync([folder], toRecycleBin: false);
        Assert.That(deleted.IsSuccess, Is.True, deleted.ErrorMessage);
        Assert.That(await Provider.GetItemsAsync(FileProviderFilter.ShowAll).ToListAsync(), Is.Empty);
    }

    [Test]
    public async Task Listing_ContinuesPageByPage()
    {
        for (var i = 0; i < 5; i++)
            await SeedFileAsync($"{i}.txt", [1]);

        var keys = new List<string>();
        string? token = null;

        do
        {
            var page = await _connection!.Client.ListAsync(_folder + "/", "/", token, 2, CancellationToken.None);
            keys.AddRange(page.Objects.Select(o => o.Key));
            token = page.NextContinuationToken;
        } while (token is not null);

        Assert.That(keys, Is.EqualTo(Enumerable.Range(0, 5).Select(i => $"{_folder}/{i}.txt")));
    }

    [Test]
    public async Task PathStyle_ReachesTheSameBucket()
    {
        await SeedFileAsync("style.txt", [1, 2, 3]);

        var items = await new S3FileProvider(NewConnection(pathStyle: true), _folder!)
            .GetItemsAsync(FileProviderFilter.ShowAll).ToListAsync();

        Assert.That(items.Single().Name, Is.EqualTo("style.txt"));
    }

    [Test]
    public void WrongSecret_IsRefused()
    {
        var bad = new S3Connection
        {
            Endpoint = _connection!.Endpoint, Region = _connection.Region, Bucket = _connection.Bucket,
            AccessKeyId = _connection.AccessKeyId, SecretAccessKey = new string('0', 64),
            ForcePathStyle = _connection.ForcePathStyle
        };

        var error = Assert.ThrowsAsync<S3Exception>(() => bad.Client.ListAsync("", "/", null, 1, CancellationToken.None));
        TestContext.Progress.WriteLine($"Wrong secret: {(int)error!.StatusCode} {error.Code}");
        Assert.That(error.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    private static S3Connection NewConnection(bool pathStyle, long? multipartThreshold = null, long? partSize = null)
    {
        var endpoint = new Uri(LiveServer.GetOrIgnore("S3_ENDPOINT"));
        var bucket = LiveServer.GetOrIgnore("S3_BUCKET");
        var user = LiveServer.GetOrIgnore("USER");
        var secret = LiveServer.GetOrIgnore("PASSWORD");
        var region = LiveServer.Get("S3_REGION") ?? "us-east-1";

        return new S3Connection
        {
            Endpoint = endpoint, Region = region, Bucket = bucket, AccessKeyId = user, SecretAccessKey = secret,
            ForcePathStyle = pathStyle,
            MultipartThreshold = multipartThreshold ?? 64L * MiB, PartSize = partSize ?? 16L * MiB
        };
    }

    /// <summary>A presigned address of a file in the test's folder, always path-style.</summary>
    private Uri Address(HttpMethod method, string name)
    {
        var path = $"/{_connection!.Bucket}/{S3Signer.UriEncode($"{_folder}/{name}", encodeSlash: false)}";
        var query = S3Signer.PresignedQuery(_connection.AccessKeyId, _connection.SecretAccessKey, null,
            _connection.Region, S3Signer.Service, DateTime.UtcNow, TimeSpan.FromMinutes(5), method.Method, path,
            _connection.Endpoint.Authority);
        return new Uri($"{_connection.Endpoint.Scheme}://{_connection.Endpoint.Authority}{path}?{query}",
            new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
    }

    private async Task SendAsync(HttpMethod method, string name, byte[] content)
    {
        using var request = new HttpRequestMessage(method, Address(method, name)) { Content = new ByteArrayContent(content) };
        using var response = await _http!.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }
}

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using FileVault.Core;

namespace FileVault.WebDav.Tests;

/// <summary>
/// A server that, like Apache's mod_dav (Hetzner Storage Box), answers 301 for a folder asked for without the final
/// slash. Over real HTTP, because the header is lost in HttpClient's own redirect handling.
/// </summary>
[TestFixture]
public class WebDavFolderRedirectTests
{
    private readonly ConcurrentQueue<string> _requests = new();
    private HttpListener _listener = null!;
    private Uri _root = null!;

    [SetUp]
    public void Start()
    {
        _requests.Clear();
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            _root = new Uri($"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/");
        }

        _listener = new HttpListener();
        _listener.Prefixes.Add(_root.AbsoluteUri);
        _listener.Start();
        _ = ServeAsync(_listener);
    }

    [TearDown]
    public void Stop() => _listener.Close();

    [TestCase(true)]
    [TestCase(false)]
    public async Task ContainsFolderAsync_ServerRedirectsToTheSlash_FindsTheFolder(bool followsRedirects)
    {
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = followsRedirects };
        using var connection = Connect("secret", handler);
        var provider = new WebDavFileProvider(connection, "");

        Assert.That(await provider.ContainsFolderAsync("Папка #1"), Is.True);
        Assert.That(await provider.ContainsFileAsync("Папка #1"), Is.False);
        Assert.That(await provider.ContainsFolderAsync("missing"), Is.False);
    }

    [Test]
    public void ContainsFolderAsync_WrongPassword_IsStillRefused()
    {
        using var connection = Connect("wrong", null);
        var provider = new WebDavFileProvider(connection, "");

        var error = Assert.ThrowsAsync<WebDavException>(() => provider.ContainsFolderAsync("Папка #1"));
        Assert.That(error!.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(_requests, Has.Count.EqualTo(1));
    }

    private WebDavConnection Connect(string password, HttpMessageHandler? handler) =>
        new() { BaseUri = _root, UserName = "u1", Password = password, Handler = handler };

    private async Task ServeAsync(HttpListener listener)
    {
        const string folder = "/%D0%9F%D0%B0%D0%BF%D0%BA%D0%B0%20%231";
        var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("u1:secret"));

        while (listener.IsListening)
        {
            HttpListenerContext context;

            try
            {
                context = await listener.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            var path = context.Request.RawUrl!;
            _requests.Enqueue(path);
            var response = context.Response;

            if (context.Request.Headers["Authorization"] != expected)
            {
                response.StatusCode = 401;
                response.AddHeader("WWW-Authenticate", "Basic realm=\"test\"");
            }
            else if (path == folder)
            {
                response.StatusCode = 301;
                response.AddHeader("Location", _root.GetLeftPart(UriPartial.Authority) + folder + "/");
            }
            else if (path == folder + "/")
            {
                response.StatusCode = 207;
                await response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(
                    $"""<?xml version="1.0"?><d:multistatus xmlns:d="DAV:"><d:response><d:href>{folder}/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response></d:multistatus>"""));
            }
            else
            {
                response.StatusCode = 404;
            }

            response.Close();
        }
    }
}

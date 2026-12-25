using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FileVault.Contract.Tests;

/// <summary>
/// <c>rclone serve &lt;protocol&gt;</c> on a temp folder and a free port, so a provider meets a real server without
/// Docker. rclone is looked up in <c>RCLONE_PATH</c>, PATH and Homebrew; without it the tests are ignored.
/// </summary>
public sealed class RcloneServer : IAsyncDisposable
{
    public const string UserName = "filevault";
    public const string Password = "secret";

    private readonly Process _process;
    private readonly StringBuilder _log;

    private RcloneServer(Process process, StringBuilder log, string rootDirectory, int port)
    {
        _process = process;
        _log = log;
        RootDirectory = rootDirectory;
        Port = port;
    }

    /// <summary>The local folder the server serves.</summary>
    public string RootDirectory { get; }

    public int Port { get; }

    public static async Task<RcloneServer> StartOrIgnoreAsync(string protocol, params string[] arguments)
    {
        var rclone = FindRclone();

        if (rclone is null)
            Assert.Ignore($"rclone is not installed (set RCLONE_PATH); {protocol} integration tests skipped.");

        var root = Path.Combine(Path.GetTempPath(), $"filevault-{protocol}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var port = GetFreePort();

        var start = new ProcessStartInfo(rclone!)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        foreach (var argument in (string[])
                 [
                     "serve", protocol, root,
                     "--addr", $"127.0.0.1:{port}",
                     "--user", UserName,
                     "--pass", Password,
                     // Tests seed and check files on disk directly: the server must not answer from a cache.
                     "--dir-cache-time", "0s",
                     "--config", OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
                     .. arguments
                 ])
            start.ArgumentList.Add(argument);

        var log = new StringBuilder();
        var process = Process.Start(start)!;
        process.OutputDataReceived += (_, e) => { lock (log) log.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { lock (log) log.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var server = new RcloneServer(process, log, root, port);

        try
        {
            await server.WaitUntilReadyAsync();
            return server;
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
    }

    private async Task WaitUntilReadyAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (DateTime.UtcNow < deadline)
        {
            if (_process.HasExited)
                throw new InvalidOperationException($"rclone exited with {_process.ExitCode}:\n{_log}");

            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, Port);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(100);
            }
        }

        throw new TimeoutException($"rclone did not start listening on port {Port}:\n{_log}");
    }

    private static string? FindRclone()
    {
        if (Environment.GetEnvironmentVariable("RCLONE_PATH") is { Length: > 0 } configured && File.Exists(configured))
            return configured;

        var executable = OperatingSystem.IsWindows() ? "rclone.exe" : "rclone";

        return (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin"])
            .Select(d => Path.Combine(d, executable))
            .FirstOrDefault(File.Exists);
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync();
            }
        }
        finally
        {
            _process.Dispose();
            Directory.Delete(RootDirectory, recursive: true);
        }
    }
}

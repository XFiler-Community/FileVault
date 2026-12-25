using FileVault.Core;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace FileVault.Sftp;

public sealed class SftpFileItem : IFileItem
{
    public SftpFileItem(ISftpFile file, SftpClient client)
        : this(file.FullName, file.Length, file.LastWriteTime, client)
    {
    }

    internal SftpFileItem(string fullName, long size, DateTimeOffset changedDate, SftpClient client)
    {
        Client = client;
        FullName = fullName;
        Size = size;
        ChangedDate = changedDate;
    }

    internal SftpClient Client { get; }

    public string Name => FullName[(FullName.LastIndexOf('/') + 1)..];
    public string FullName { get; }
    public bool IsHidden => Name.StartsWith('.');
    public bool IsSystem => false;
    public DateTimeOffset ChangedDate { get; }
    public long Size { get; }
    long? IFileProviderItem.Size => Size;
    public string Extension => Path.GetExtension(Name);
    public string NameWithoutExtension => Path.GetFileNameWithoutExtension(Name);

    // Streams straight from the server: the consumer's ReadAsync token stops the download mid-file.
    public async Task<(Stream stream, long totalBytes)> OpenReadAsync(CancellationToken ct = default)
    {
        var stream = await Client.OpenAsync(FullName, FileMode.Open, FileAccess.Read, ct).ConfigureAwait(false);
        return (stream, Size);
    }

    public async Task DeleteAsync(CancellationToken ct = default)
        => await Client.DeleteFileAsync(FullName, ct).ConfigureAwait(false);
}

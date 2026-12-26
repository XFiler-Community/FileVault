using FileVault.Core;
using Renci.SshNet;

namespace FileVault.Sftp;

public sealed class SftpFileProvider(SftpClient client, string remotePath) : IFileProvider, IFolderSizeProvider, IParallelTransferProvider
{
    /// <inheritdoc />
    // One SSH session multiplexes the requests; more than two mostly competes for its window.
    public int MaxParallelTransfers => 2;

    public string Name => Path.GetFileName(remotePath.TrimEnd('/')) is { Length: > 0 } n ? n : remotePath;
    public string FullName => $"sftp://{client.ConnectionInfo.Host}{remotePath}";

    public async IAsyncEnumerable<IFileProviderItem> GetItemsAsync(FileProviderFilter filter,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var item in client.ListDirectoryAsync(remotePath, ct).ConfigureAwait(false))
        {
            if (item.Name is "." or "..")
                continue;
            if (!filter.ShowHiddenItems && item.Name.StartsWith('.'))
                continue;

            if (item.IsDirectory)
                yield return new SftpFolderItem(item, client);
            else if (item.IsRegularFile)
                yield return new SftpFileItem(item, client);
        }
    }

    /// <summary>Every folder below is listed, two at a time over the one SSH session.</summary>
    public IAsyncEnumerable<FolderSizes> MeasureFoldersAsync(CancellationToken ct = default) =>
        FolderSizeWalker.MeasureAsync(this, maxParallelism: 2, ct: ct);

    public async Task<FileOperationResult<IFolderItem>> CreateFolderAsync(string name, CancellationToken ct = default)
    {
        try
        {
            var resolvedName = await ResolveFolderNameAsync(name, ct).ConfigureAwait(false);
            var path = CombinePath(remotePath, resolvedName);
            await client.CreateDirectoryAsync(path, ct).ConfigureAwait(false);
            IFolderItem result = new SftpPlaceholderFolderItem(path, client);
            return FileOperationResult<IFolderItem>.Success(result);
        }
        catch (Exception ex)
        {
            return FileOperationResult<IFolderItem>.Failure(ex);
        }
    }

    public async Task<FileOperationResult<IFileItem>> CreateEmptyTextFileAsync(string name, CancellationToken ct = default)
    {
        try
        {
            var path = CombinePath(remotePath, name);
            var stream = await client.OpenAsync(path, FileMode.OpenOrCreate, FileAccess.Write, ct).ConfigureAwait(false);
            await stream.DisposeAsync().ConfigureAwait(false);
            IFileItem result = new SftpPlaceholderFileItem(path);
            return FileOperationResult<IFileItem>.Success(result);
        }
        catch (Exception ex)
        {
            return FileOperationResult<IFileItem>.Failure(ex);
        }
    }

    public async Task<FileOperationResult<IReadOnlyList<IFileProviderItem>>> DeleteAsync(
        IReadOnlyList<IFileProviderItem> items, bool toRecycleBin, CancellationToken ct = default)
    {
        try
        {
            if (toRecycleBin)
                throw new NotSupportedException("Recycle bin is not available for this location.");

            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                if (item is IFileItem)
                    await client.DeleteFileAsync(item.FullName, ct).ConfigureAwait(false);
                else
                    await client.DeleteDirectoryAsync(item.FullName, ct).ConfigureAwait(false);
            }
            return FileOperationResult<IReadOnlyList<IFileProviderItem>>.Success(items);
        }
        catch (Exception ex)
        {
            return FileOperationResult<IReadOnlyList<IFileProviderItem>>.Failure(ex);
        }
    }

    public async Task<FileOperationResult<bool>> RenameAsync(IFileProviderItem item, string newName, CancellationToken ct = default) =>
        (await RenameItemAsync(item, newName, ct).ConfigureAwait(false)).Map(_ => true);

    public async Task<FileOperationResult<IFileProviderItem>> RenameItemAsync(IFileProviderItem item, string newName,
        CancellationToken ct = default)
    {
        try
        {
            var newPath = CombinePath(GetParentPath(item.FullName), newName);
            await client.RenameFileAsync(item.FullName, newPath, ct).ConfigureAwait(false);

            return FileOperationResult<IFileProviderItem>.Success(
                await ReadRenamedAsync(newPath, item is IFolderItem, ct).ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            return FileOperationResult<IFileProviderItem>.Failure(ex);
        }
    }

    // The rename has happened: a failed read-back must not report it as failed, so it falls back to a placeholder.
    private async Task<IFileProviderItem> ReadRenamedAsync(string path, bool isFolder, CancellationToken ct)
    {
        try
        {
            var file = await client.GetAsync(path, ct).ConfigureAwait(false);
            return file.IsDirectory ? new SftpFolderItem(file, client) : new SftpFileItem(file, client);
        }
        catch (Exception) when (!isFolder)
        {
            return new SftpPlaceholderFileItem(path);
        }
        catch (Exception)
        {
            return new SftpPlaceholderFolderItem(path, client);
        }
    }

    // The transfer has happened: a failed (or cancelled) stat must not report it as failed, so what is known of the
    // file stands in.
    private async Task<IFileItem> ReadWrittenAsync(string path, long knownSize, DateTimeOffset knownDate,
        CancellationToken ct)
    {
        try
        {
            return new SftpFileItem(await client.GetAsync(path, ct).ConfigureAwait(false), client);
        }
        catch (Exception)
        {
            return new SftpFileItem(path, knownSize, knownDate, client);
        }
    }

    public async Task<FileOperationResult<IFileItem>> CopyFileInAsync(IFileItem sourceItem, string destinationPath,
        IProgress<double> progress, CancellationToken ct = default)
    {
        try
        {
            (var src, long len) = await sourceItem.OpenReadAsync(ct).ConfigureAwait(false);
            await using (src)
            {
                await UploadAsync(src, len, destinationPath, progress, ct).ConfigureAwait(false);
            }
            return FileOperationResult<IFileItem>.Success(
                await ReadWrittenAsync(destinationPath, len > 0 ? len : sourceItem.Size, DateTimeOffset.Now, ct)
                    .ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            return FileOperationResult<IFileItem>.Failure(ex);
        }
    }

    public async Task<FileOperationResult<IFileItem>> MoveFileInAsync(IFileItem sourceItem, string destinationPath,
        IProgress<double> progress, CancellationToken ct = default)
    {
        try
        {
            // Same type is not enough: an item from another server must go through copy + delete.
            if (sourceItem is SftpFileItem sftpFile && ReferenceEquals(sftpFile.Client, client))
            {
                if (sftpFile.FullName != destinationPath)
                    await client.RenameFileAsync(sftpFile.FullName, destinationPath, ct).ConfigureAwait(false);
                progress.Report(1.0);
            }
            else
            {
                var copyResult = await CopyFileInAsync(sourceItem, destinationPath, progress, ct).ConfigureAwait(false);
                if (!copyResult.IsSuccess)
                    return copyResult;
                await sourceItem.DeleteAsync(ct).ConfigureAwait(false);
                return copyResult;
            }
            return FileOperationResult<IFileItem>.Success(
                await ReadWrittenAsync(destinationPath, sourceItem.Size, sourceItem.ChangedDate, ct)
                    .ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            return FileOperationResult<IFileItem>.Failure(ex);
        }
    }

    public Task<FolderOperationResult> CopyFolderInAsync(IFolderItem sourceItem, string destinationPath,
        IProgress<double> progress, CancellationToken ct = default)
        => Task.FromResult(FolderOperationResult.NotHandled);

    public async Task<FolderOperationResult> TryMoveFolderAsync(IFolderItem sourceItem, string destinationPath,
        IProgress<double> progress, CancellationToken ct = default)
    {
        if (sourceItem is not SftpFolderItem sftpFolder || !ReferenceEquals(sftpFolder.Client, client))
            return FolderOperationResult.NotHandled;

        try
        {
            await client.RenameFileAsync(sftpFolder.FullName, destinationPath, ct).ConfigureAwait(false);
            progress.Report(1.0);
            IFolderItem? result = new SftpPlaceholderFolderItem(destinationPath, client);
            return FolderOperationResult.Done(result);
        }
        catch (Exception ex)
        {
            return FolderOperationResult.Failure(ex);
        }
    }

    public async Task<bool> ContainsFileAsync(string fileName, CancellationToken ct = default)
        => await client.ExistsAsync(CombinePath(remotePath, fileName), ct).ConfigureAwait(false);

    public async Task<bool> ContainsFolderAsync(string folderName, CancellationToken ct = default)
        => await client.ExistsAsync(CombinePath(remotePath, folderName), ct).ConfigureAwait(false);

    public async Task<IFileItem> ResolveDestinationFileAsync(IFileItem sourceItem, bool overwrite, CancellationToken ct = default)
    {
        if (overwrite)
            return new SftpPlaceholderFileItem(CombinePath(remotePath, sourceItem.Name));

        var name = await FindUniqueFileNameAsync(sourceItem.Name, ct).ConfigureAwait(false);
        return new SftpPlaceholderFileItem(CombinePath(remotePath, name));
    }

    public async Task<IFolderItem> ResolveDestinationFolderAsync(IFolderItem sourceItem, bool overwrite, CancellationToken ct = default)
    {
        if (overwrite)
            return new SftpPlaceholderFolderItem(CombinePath(remotePath, sourceItem.Name), client);

        var name = await FindUniqueFolderNameAsync(sourceItem.Name, ct).ConfigureAwait(false);
        return new SftpPlaceholderFolderItem(CombinePath(remotePath, name), client);
    }

    private async Task<string> FindUniqueFileNameAsync(string fileName, CancellationToken ct)
    {
        if (!await ContainsFileAsync(fileName, ct).ConfigureAwait(false))
            return fileName;

        var ext = Path.GetExtension(fileName);
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var index = 2;
        string candidate;
        do
        {
            candidate = $"{baseName} ({index}){ext}";
            index++;
        }
        while (await ContainsFileAsync(candidate, ct).ConfigureAwait(false));
        return candidate;
    }

    private async Task<string> FindUniqueFolderNameAsync(string folderName, CancellationToken ct)
    {
        if (!await ContainsFolderAsync(folderName, ct).ConfigureAwait(false))
            return folderName;

        var index = 2;
        string candidate;
        do
        {
            candidate = $"{folderName} ({index})";
            index++;
        }
        while (await ContainsFolderAsync(candidate, ct).ConfigureAwait(false));
        return candidate;
    }

    private async Task<string> ResolveFolderNameAsync(string name, CancellationToken ct)
    {
        if (!await ContainsFolderAsync(name, ct).ConfigureAwait(false))
            return name;

        var index = 2;
        string candidate;
        do
        {
            candidate = $"{name} ({index})";
            index++;
        }
        while (await ContainsFolderAsync(candidate, ct).ConfigureAwait(false));
        return candidate;
    }

    // Upload to a temp file next to the destination and swap it in only when complete:
    // a cancelled or failed upload leaves neither a truncated file nor a damaged original (Replace).
    private async Task UploadAsync(Stream src, long totalBytes, string destinationPath,
        IProgress<double> progress, CancellationToken ct)
    {
        var tempPath = GetPartialPath(destinationPath);
        try
        {
            // Not a stream from OpenAsync: it waits for the server after every 32 KB, which at 40 ms to the server is
            // 0.7 MB/s on any line. UploadFileAsync sends the next blocks while the answers are on their way.
            await client.UploadFileAsync(src, tempPath, canOverride: false, new UploadProgress(progress, totalBytes), ct)
                .ConfigureAwait(false);
            progress.Report(1.0);
            await ReplaceAsync(tempPath, destinationPath, ct).ConfigureAwait(false);
        }
        catch
        {
            await TryDeleteFileAsync(tempPath).ConfigureAwait(false);
            throw;
        }
    }

    private sealed class UploadProgress(IProgress<double> progress, long totalBytes) : IProgress<UploadFileProgressReport>
    {
        public void Report(UploadFileProgressReport value)
        {
            if (totalBytes > 0)
                progress.Report((double)value.TotalBytesUploaded / totalBytes);
        }
    }

    private async Task ReplaceAsync(string sourcePath, string destinationPath, CancellationToken ct)
    {
        if (!await client.ExistsAsync(destinationPath, ct).ConfigureAwait(false))
        {
            await client.RenameFileAsync(sourcePath, destinationPath, ct).ConfigureAwait(false);
            return;
        }

        // Plain SFTP rename refuses to overwrite; posix-rename (OpenSSH extension) replaces atomically.
        try
        {
            await Task.Run(() => client.RenameFile(sourcePath, destinationPath, isPosix: true), ct).ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
            await client.DeleteFileAsync(destinationPath, ct).ConfigureAwait(false);
            await client.RenameFileAsync(sourcePath, destinationPath, ct).ConfigureAwait(false);
        }
    }

    private async Task TryDeleteFileAsync(string path)
    {
        // The operation token is usually already cancelled here; cleanup gets its own short deadline.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await client.DeleteFileAsync(path, cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // The original error is what the caller needs; a leftover temp file is the lesser problem.
        }
    }

    private static string GetPartialPath(string destinationPath)
    {
        var name = GetFileName(destinationPath);
        // Keep the temp name within the common 255-char file name limit.
        var prefix = name.Length <= 200 ? name : string.Empty;
        return CombinePath(GetParentPath(destinationPath), $"{prefix}.filevault-partial-{Guid.NewGuid():N}");
    }

    private static string GetFileName(string path)
    {
        var trimmed = path.TrimEnd('/');
        return trimmed[(trimmed.LastIndexOf('/') + 1)..];
    }

    private static string CombinePath(string parent, string child)
        => parent.TrimEnd('/') + "/" + child;

    private static string GetParentPath(string path)
    {
        var trimmed = path.TrimEnd('/');
        var lastSlash = trimmed.LastIndexOf('/');
        return lastSlash <= 0 ? "/" : trimmed[..lastSlash];
    }
}

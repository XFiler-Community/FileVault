# Agent Rules for FileVault

Authoritative rules for AI agents working in this repository. Follow these exactly — they reflect decisions already embedded in the codebase.

---

## Project layout

```
src/
  FileVault.Core/          ← contracts + helpers (no external deps except M.E.Logging.Abstractions)
  FileVault.Local/         ← System.IO, no extra packages
  FileVault.Ftp/           ← FluentFTP
  FileVault.Sftp/          ← SSH.NET (Renci.SshNet)
  FileVault.YandexDisk/    ← XFiler.YandexDisk.Client
  FileVault.GoogleDrive/   ← Google.Apis.Drive.v3
  FileVault.GitHub/        ← GitHub REST + Git LFS batch API over HttpClient; no extra packages, AOT-safe JSON
  FileVault.WebDav/        ← WebDAV over HttpClient + System.Xml; no extra packages, AOT-safe
  FileVault.Dropbox/       ← Dropbox HTTP API v2 over HttpClient; no SDK, AOT-safe JSON; OAuth 2 PKCE helper
  FileVault.OneDrive/      ← Microsoft Graph over HttpClient (no Graph SDK / MSAL), AOT-safe JSON; OAuth PKCE helper
  FileVault.S3/            ← S3-compatible REST over HttpClient with its own SigV4; no AWS SDK, AOT-safe (LINQ to XML)
  FileVault.Wsl/           ← Windows-only; depends on FileVault.Local (not Core directly)
  FileVault.Cli/           ← example only; not a NuGet package
tests/
  FileVault.Contract.Tests/ ← abstract base class; no concrete tests
  FileVault.Core.Tests/
  FileVault.Local.Tests/
  FileVault.Ftp.Tests/         ← contract against `rclone serve ftp`, and against an FTP server in Docker
  FileVault.Sftp.Tests/        ← contract against `rclone serve sftp`
  FileVault.GoogleDrive.Tests/
  FileVault.YandexDisk.Tests/  ← unit tests on a fake IDiskApi
  FileVault.GitHub.Tests/      ← contract + unit tests on an in-memory GitHub (FakeGitHub); live read test opt-in
  FileVault.WebDav.Tests/      ← unit tests (PROPFIND parsing, paths, canned handler) + contract/integration against `rclone serve webdav`
  FileVault.Dropbox.Tests/     ← contract + unit tests on an in-memory Dropbox (FakeDropbox); live read test opt-in
  FileVault.OneDrive.Tests/    ← contract + unit tests on an in-memory Graph (FakeGraph); live read test opt-in
  FileVault.S3.Tests/          ← SigV4 vectors, contract + unit tests on an in-memory S3 (FakeS3); Integration: rclone serve s3
scripts/live-check.sh          ← the SFTP, WebDAV and S3 contract against a real server (`Live` tests, ignored without
                                 `FILEVAULT_LIVE_*`); asks for the password, saves it nowhere
```

---

## Build config (Directory.Build.props)

- `TargetFramework`: net11.0
- `Nullable`: enable — **all code must be null-safe**
- `LangVersion`: latest
- `ImplicitUsings`: enable
- `TreatWarningsAsErrors`: false
- Versioning: MinVer from git tags (e.g. `v1.2.0` → package version `1.2.0`)

---

## Adding a new provider — checklist

Do all of these in one session:

1. **Create `src/FileVault.<Name>/`** with these files:
   - `FileVault.<Name>.csproj`
   - `<Name>FileProvider.cs`
   - `<Name>FileItem.cs`
   - `<Name>FolderItem.cs`
   - `<Name>PlaceholderFileItem.cs` (internal sealed)
   - `<Name>PlaceholderFolderItem.cs` (internal sealed)
   - `<Name>DriveItem.cs` (only if the provider has a concept of root volumes/accounts)

2. **Register in `FileVault.slnx`** under the `/src/` folder.

3. **Create `tests/FileVault.<Name>.Tests/`** that inherits `FileProviderContractTests`.  
   Tag with `[Category("Integration")]` if tests require external infrastructure (Docker, credentials, OS feature).

4. **Register test project in `FileVault.slnx`** under the `/tests/` folder.

5. **Update `README.md`** — see [README maintenance](#readme-maintenance) below.

---

## csproj conventions

**Provider package:**
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <IsPackable>true</IsPackable>
    <Description>...</Description>
    <PackageTags>file-manager;file-provider;[provider-tag];cross-platform</PackageTags>
  </PropertyGroup>
  <ItemGroup>
    <None Include="..\..\README.md" Pack="true" PackagePath="\" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\FileVault.Core\FileVault.Core.csproj" />
    <!-- external NuGet deps here -->
  </ItemGroup>
</Project>
```

**Test project:**
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <IsPackable>false</IsPackable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\src\FileVault.<Name>\FileVault.<Name>.csproj" />
    <ProjectReference Include="..\FileVault.Contract.Tests\FileVault.Contract.Tests.csproj" />
  </ItemGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" ... />
    <PackageReference Include="NUnit" ... />
    <PackageReference Include="NUnit3TestAdapter" ... />
    <PackageReference Include="NUnit.Analyzers" ... />
    <PackageReference Include="coverlet.collector" ... />
  </ItemGroup>
</Project>
```

Global properties from Directory.Build.props apply — don't repeat TargetFramework or Nullable.

---

## Coding conventions

- All classes are `sealed` unless inheritance is required by design.
- Private fields: `_camelCase`.
- Connection/config objects use `init`-only properties.
- `ConfigureAwait(false)` on every `await` in library code (not in test code).
- `CancellationToken ct = default` on every async signature.
- Add `[System.Runtime.CompilerServices.EnumeratorCancellation]` to `ct` in `IAsyncEnumerable` methods.
- Never use `async Task` without an `await` — use `Task.FromResult` instead.
- No comments explaining *what* the code does. Comments only for non-obvious *why* (hidden constraint, workaround, invariant).

---

## Provider pattern — rules

### IFileProvider methods

| Method | Rule |
|---|---|
| `GetItemsAsync` | Stream via `yield return`. Folders first, then files. Apply `FileProviderFilter` via `EnumerationOptions.AttributesToSkip` (local) or manual check (cloud). Never block the caller's thread: Local reads `DirectoryInfo.EnumerateFileSystemInfos` on the thread pool in batches of 256 and builds items from the directory entry (no stat per item); an SMB or `\\wsl.localhost` folder can take seconds. |
| `RenameItemAsync` | Rename in place and return the item under its new name: from the backend's answer (Google Drive, Dropbox, OneDrive), a read-back (SFTP stat, Yandex Disk resource, FTP MLST, GitHub head) or the item's own metadata (WebDAV, FTP without MLST; S3 file dated now). A failed read-back after a successful rename returns a placeholder, never a Failure. `RenameAsync` (bool) stays for existing callers and delegates to it; the interface's default `RenameItemAsync` (for outside providers) re-lists the folder. |
| `CreateFolderAsync` | Resolve name conflict before creating (append ` (2)`, ` (3)`, …). |
| `CopyFileInAsync` | Always works cross-provider via `sourceItem.OpenReadAsync()` → upload. Same-provider may optimize server-side. Write through a temp file — see [Partial files](#partial-files). Pass `ct` into every read/write so cancellation stops the transfer mid-file. |
| Item returned by `CopyFileInAsync` / `MoveFileInAsync` | The new file as the backend has it: real size, date and content, never a placeholder (the client shows it as is, and opening a placeholder reads 0 bytes). From the backend's answer (Google Drive, Dropbox, OneDrive) or one stat after the transfer (WebDAV, SFTP, FTP MLST, Yandex Disk, S3, GitHub). A failed or cancelled stat after a finished transfer is not a Failure: the item is built from the known length and the current date (a move: the source's size and date). |
| `MoveFileInAsync` | Same-drive/same-provider → native move. Cross-provider → `CopyFileInAsync` + `sourceItem.DeleteAsync()`. Source path == destination on the same provider → no-op. |
| `CopyFolderInAsync` | Return `Success(null)` if native folder copy not supported. `null` result is **not an error** — it is the signal for the orchestrator to recurse. FTP always returns `Success(null)`. |
| `TryMoveFolderAsync` | Return `Success(null)` for cross-provider. Use native API only for same-provider moves. |
| `IFileItem.DeleteAsync` | How a move to another provider removes its source: to the backend's trash where it has one (Yandex Disk, Google Drive `trashed: true`, Dropbox `delete_v2`, OneDrive recycle bin) — never past it. |
| `DeleteAsync` | `toRecycleBin: true` → backend trash. No trash → `Failure(NotSupportedException)` before touching any item; **never** silently delete permanently. Local gets its trash via optional `ILocalRecycleBin`. |
| `ContainsFileAsync` | Check by name **within the provider's current directory** — do not check a global path. |
| `ResolveDestinationFileAsync` | Return a placeholder with the correct `FullName`; do **not** create the file on disk. Use the `{baseName} ({index}){ext}` pattern starting at index 2. |

### Parallel transfers

- An HTTP provider whose backend serves ranges reads files through `ParallelDownload.OpenAsync` in its item's
  `OpenReadAsync` (size from the listing; `EnsurePartialContent` / `EnsureLength` turn a 200 or a changed length into
  the one-request fallback). Keep the length check: without it a file grown since its listing would be cut silently.
- A provider that can serve several `CopyFileInAsync` / `OpenReadAsync` at once implements `IParallelTransferProvider`;
  one connection serving one request at a time (FTP), or writes that must not overlap (GitHub commits) — leave it out.
- A provider whose callers may delete the source after copying (every `OpenReadAsync`) uses
  `ParallelDownload.OpenCheckedAsync`: ranges are handed out as they arrive (each length-checked, so a copy uploads
  while it downloads and its progress moves), the whole-file fallback is spooled to a `TemporaryFileBuffer` first, so a
  body that breaks off fails there instead of looking short. Such a stream cannot seek: return the listed size as
  `totalBytes`, never `stream.Length`. A download that reports failure instead of throwing (Google's
  `MediaDownloader`, Drive exports) stays buffered.
- An upload that needs a length up front takes it from `totalBytes` when the stream cannot seek (OneDrive's session
  keeps the fragment in hand for a resend) and spools only when the length is unknown.

### Copies between clouds by URL

- `ITemporaryLinkItem.GetTemporaryLinkAsync`: a link that downloads the file without credentials for a while —
  Yandex Disk's download href, Dropbox `get_temporary_link` (4 h), OneDrive `@microsoft.graph.downloadUrl` (minutes),
  S3 presigned GET (1 h). Google Drive has none (its downloads need the token), nor do FTP/SFTP/WebDAV/GitHub/Local.
- A destination that can fetch a URL calls `UrlTransfer.TryAsync` in `CopyFileInAsync` after the same-account branch
  and before streaming: Yandex Disk (`resources/upload?url=`, an operation polled to the end; 409 if the path exists)
  and Dropbox (`save_url` job; only into a free path — it would rename otherwise). OneDrive's upload-from-URL is
  OneDrive personal only and not done; Google Drive has no such API.
- `UrlTransfer` never makes a copy fail: no link, a file under `MinimumSize` (16 MiB), a plain-http link, a refusal or
  failure of the destination → `false`, and the provider streams. The destination may save whatever the link answered
  (an error page), so the size it reports is compared with the source's; a wrong file is discarded (`discard` never
  runs after a refusal, which may mean an existing file). `FellBack` tells a client why, for its log. Never put the
  link in an exception message or a log: it opens the file.
- A destination cannot be told to stop, so `fetch` does not get the caller's token: on a cancel `TryAsync` waits for it
  (`CancelledCopyWait`, 1 h), discards what it downloaded and only then throws. A copy to the same `destination` waits
  for that first (`WhenCancelledCopyGoneAsync`), or the discard would remove the new file. `CancelledCopyLeft` reports
  a copy that could not be taken back.

### Error handling — non-negotiable

Every `IFileProvider` method wraps its body in `try/catch(Exception ex)` and returns `FileOperationResult<T>.Failure(ex)`. Exceptions **never propagate** from provider methods to callers. Programming errors (null args, wrong state) are the only exception — those throw normally.

`FileOperationResult<T>` is a C# 15 union of `OperationSucceeded<T>` and `OperationFailed`. Folder copies and moves return `FolderOperationResult`: `FolderOperationDone`, `FolderOperationNotHandled` (another provider's folder or no native operation: the caller walks the tree; not an error) or `OperationFailed`.

```csharp
public Task<FileOperationResult<IFolderItem>> CreateFolderAsync(string name, CancellationToken ct = default)
{
    try
    {
        // ...
        return Task.FromResult(FileOperationResult<IFolderItem>.Success(item));
    }
    catch (Exception ex)
    {
        return Task.FromResult(FileOperationResult<IFolderItem>.Failure(ex));
    }
}
```

### Stream ownership

`FileOperationsHelper.CopyAsync` does **not** dispose streams. The caller opens and disposes both source and destination streams:

```csharp
(var src, long len) = await sourceItem.OpenReadAsync(ct);
await using (src)
{
    await CopyToFileAsync(src, len, destinationPath, progress, ct); // opens and disposes the temp destination
}
```

### Partial files

A cancelled or failed copy must leave no partial destination file, and a failed Replace must keep the old content:

- Write to a temp file in the destination folder named `<name>.filevault-partial-<guid:N>` (drop `<name>` if it is over 200 chars), opened with `CreateNew`.
- Only after the copy completed, swap it in: Local — `File.Move(temp, destination, overwrite: true)`; SFTP — `posix-rename@openssh.com`, falling back to delete + rename when the server lacks it; WebDAV — `MOVE` with `Overwrite: F`, and on 412 `Overwrite: T` unless the destination is a folder.
- On any exception delete the temp file (best effort, SFTP with its own short timeout since `ct` is already cancelled) and rethrow into the method's `Failure`.
- Same-folder temp keeps the final move a rename on the same volume. Backends that commit an upload atomically (Google Drive, Yandex Disk) don't need this.

### Placeholder items

Used for a destination resolved before a transfer, and for a new folder or empty file whose metadata the provider API doesn't return. Never the result of a file copy or move. Rules:
- `internal sealed` — never expose outside the provider assembly.
- `OpenReadAsync` → empty `MemoryStream`, `totalBytes = 0`.
- `DeleteAsync` → no-op.
- `CreateProvider()` (FolderItem) → provider for parent path as fallback.
- `IsHidden = false`, `IsSystem = false`, `Size = 0`, `ChangedDate = DateTimeOffset.Now`.

---

## Provider identity formats

FileVault providers expose `FullName` values, but user-entered path parsing and backend selection belong to the client application. Do not add a shared resolver layer to this library.

| Provider | FullName convention | Notes |
|---|---|---|
| Local | Absolute rooted path | `C:\Users\alice`, `/home/bob` |
| FTP | `ftp://host/path` | Port optional |
| SFTP | `sftp://host/path` | Port optional |
| Yandex Disk | `disk:/` (root) · `disk:/path` (subfolder) | |
| Google Drive | `gdrive:root` (root) · `gdrive:<fileId>` (subfolder) | |
| Dropbox | `dropbox:/` (root) · `dropbox:/<path>` | `path_display` casing; compare case-insensitively (`DropboxPath.AreSame`); no account in it |
| GitHub | `github:<owner>/<repo>@<branch>:/<path>` | Branch may hold `/`, never `:`; `GitHubPath.TryParse` refuses `..` and `.git` |
| WebDAV | `webdavs://host[:port]/path` (https) · `webdav://host[:port]/path` (http) | `path` decoded, from the host root (includes the base URI's path), no trailing slash; not a URL — `#`, `%`, spaces as is |
| OneDrive | `onedrive:root` (root) · `onedrive:<item-id>` (any item) · `onedrive:<parent-id>/<name>` (destination) | Ids survive rename/move; one `OneDriveClient` = one account's `/me/drive` |
| S3 | `s3://<endpoint host[:port]>/<bucket>/` (root) · `s3://<host>/<bucket>/<key>` | Folder without its trailing slash; keys raw, not escaped |
| WSL | `\\wsl$\<distro>\` | Windows only; use `FileVault.Local` against the UNC path |

Clients decide whether to use these strings, their own saved-location model, or another route format.

---

## GitHub provider — decisions

- One `GitHubRepository` = one branch. Items and providers from the same instance are "same provider" (`ReferenceEquals(item.Repository, repository)`), so copy / move / rename / folder copy stay server-side as tree entries.
- Every write is **one commit**: blobs → tree on `base_tree` → commit → `PATCH` the ref with `force: false`. Changes are resolved against the head they land on; when the ref update is refused (someone pushed meanwhile) the same changes are applied on the new head, up to 3 times, then `GitHubConcurrencyException`. Never force-push.
- `WriteFileAsync(path, content, expectedBlobSha, message)` is the edit API: it writes nothing and returns `ChangedMeanwhile` when the blob at `path` is not `expectedBlobSha` (null — the file must not exist).
- `CommitAsync(edits, message)` commits several files at once — `GitHubFileEdit.Write` (content), `.Restore` (an entry of an earlier snapshot: its blob is reused, so nothing is uploaded and an LFS pointer stays a pointer), `.Delete` — each with the blob it must have at the head (null — no file). Any mismatch writes nothing and returns `ChangedMeanwhile` with those paths; the check runs again on every head tried.
- `RevertAsync(commitSha)` = `DiffAsync(first parent, commit)` turned into `Restore` / `Delete` edits, one commit, message `Revert "<title>"` like git. No merging: a file a later commit changed again makes it `ChangedMeanwhile` (nothing written); files already back are skipped, so a second revert is `NothingToCommit`. `DiffAsync` descends only into trees whose sha differs.
- Git keeps no empty folders: `CreateFolderAsync` commits `<folder>/.gitkeep`. Deleting a folder nulls every blob under it (recursive tree), never the tree entry itself.
- `toRecycleBin: true` deletes with a commit: the history is the trash.
- Git LFS: tree sizes of LFS files are pointer sizes, so `ListAsync` reads the tiny pointer blobs (once per sha) for the real size; `OpenReadAsync` replaces a pointer with the object via the batch API (token as basic-auth password; the signed storage URL gets only LFS's headers). Writing a path matched by the root `.gitattributes` `filter=lfs` is refused.
- Trees and LFS pointers are cached by sha (immutable); the branch head is re-read after `HeadCacheDuration` and always before a write.
- `ListRecursiveAsync(folder)` reads a whole subtree with one `git/trees/{sha}?recursive=1` and caches every tree in the answer, so listings below it cost no request; a recursive walk that is already fully cached costs none either. When GitHub answers `truncated: true` it reads that level alone and each subfolder the same way. `resolveLfsSizes: false` skips the pointer reads (sizes stay pointer sizes) for whole-repository scans.
- `ChangedDate` = date of the listed head commit; per-file dates come from `GetCommitsAsync(path)`.

## WebDAV provider — decisions

- `WebDavConnection` (init-only: `BaseUri`, `UserName`, `Password`, optional `HttpClient` / `Handler`, `DisplayName`) = one account. "Same provider" = `ReferenceEquals(item.Connection, connection)`: only then COPY / MOVE run on the server.
- Basic auth, sent with every request. A 401 whose `WWW-Authenticate` offers no Basic (Digest / NTLM only) is `NotSupportedException`; other HTTP errors are `WebDavException` (an `IOException` with `StatusCode`).
- Paths inside are server paths: decoded, from the host root, no trailing slash. URLs are built by `Uri.EscapeDataString` per segment; hrefs are decoded as text (not through `Uri`), so an unencoded `#` or `?` from a sloppy server still names the right file. Listing children = folder path + last href segment, which survives proxies that rewrite href prefixes.
- PROPFIND parsing matches `DAV:` (or no namespace) by local name — prefixes differ between servers — and reads only 2xx `propstat`s. DTDs are refused.
- Native COPY / MOVE always start with `Overwrite: F`. Folders: 412 → `Success(null)`, the caller merges item by item (`Overwrite: T` would delete the existing folder). Files: 412 → replace through a temp copy / `Overwrite: T`, never over a folder.
- PUT always carries a Content-Length (many servers refuse chunked PUT); a source of unknown length is buffered with `TemporaryFileBuffer` first. Uploads follow [Partial files](#partial-files): PUT to the temp name, then MOVE.
- No trash: `toRecycleBin: true` → `Failure(NotSupportedException)` before any request. `IDriveItem` quota from `quota-used-bytes` / `quota-available-bytes` (RFC 4331); negative or missing → 0.
## Dropbox provider — decisions

- One `DropboxClient` = one account. Items and providers of the same instance are "same provider"
  (`ReferenceEquals(item.Client, client)`): copy / move / rename / folder copy run on Dropbox (`copy_v2`, `move_v2`).
  Over 10 000 entries Dropbox answers `too_many_files`; the same entry then goes as a one-entry
  `copy_batch_v2` / `move_batch_v2` job polled through `…/check_v2`.
- Raw `HttpClient`, JSON through `DropboxJsonContext` (source-generated, snake_case; unions as flat records with
  `.tag`). Content endpoints take their argument in `Dropbox-API-Arg`, every non-ASCII character escaped as
  `\uXXXX` (`DropboxApi.EscapeNonAscii`).
- Tokens come from the app through `IDropboxTokenSource` (or a `Func<CancellationToken, ValueTask<string>>`); after
  401 `expired_access_token` the source is asked once more with the rejected token, and the call is repeated once.
  `DropboxRefreshingTokenSource` refreshes via `DropboxAuth` (PKCE, app key only, `token_access_type=offline`;
  paste-the-code flow without a redirect URI, or a loopback redirect registered exactly in the App Console).
- 429 / 503 with `Retry-After` is waited out up to `MaxRateLimitRetries` times when it is at most `MaxRetryAfter`;
  otherwise `DropboxApiException.RetryAfter` tells the caller.
- Upload: a seekable source up to `SimpleUploadLimit` (150 MB) is one `files/upload` (rewound for a retry); anything
  else an upload session in `UploadChunkSize` (8 MB) buffered chunks. `autorename: false` always. Copy-in uses
  `mode: overwrite` — the Replace path of `ResolveDestinationFileAsync(overwrite: true)`; `CreateEmptyTextFileAsync`
  uses `add`. Server-side copy / move onto an existing file deletes it with `delete_v2` (restorable) and repeats.
  Dropbox commits uploads atomically: no partial files.
- Delete: `toRecycleBin: true` = `delete_v2` (deleted files, restorable for the retention period);
  `toRecycleBin: false` = `permanently_delete`, Business apps only — refused elsewhere, and the result is a Failure,
  never a fallback. The provider checks that every item is its own before deleting any.
- Dropbox does not rename by case alone: a case-only rename moves through `<name>.filevault-rename-<guid>`.
- Folder copy / move onto an existing folder (`to/conflict`) returns `Success(null)`, so the caller merges item by item.
- Listing streams folders per page and yields files after the last page (folders first). Folders have no dates
  (`ChangedDate = default`); files show `client_modified`.
- `ISearchableFileProvider`: `search_v2` with `filename_only`, `options.path` = the provider's folder (omitted at the
  root), paged through `search/continue_v2`. Dropbox's index matches words and prefixes, not every substring.
- `IPublicLinkItem` (files and folders): `create_shared_link_with_settings` with `audience: public`,
  `access: viewer`; on `shared_link_already_exists` the error's metadata or `list_shared_links` (`direct_only`);
  removing revokes every direct link.
## OneDrive provider — decisions

- Raw `HttpClient` against `https://graph.microsoft.com/v1.0/me/drive`; JSON through `OneDriveJsonContext` (source
  generation). The app supplies tokens through `OneDriveAccessTokenProvider(forceRefresh, ct)`; a 401 asks it once more
  with `forceRefresh: true`. `OneDriveAuth` (auth code + PKCE, public client, authority `common`) and
  `OneDriveTokenSource` (refresh before expiry, `TokensRefreshed` with the rotated refresh token) are optional helpers.
- 429/503 (and 5xx for upload fragments / copy monitors) are retried after `Retry-After`, `MaxRetries` times, each
  wait capped by `MaxRetryDelay`.
- "Same provider" = `ReferenceEquals(item.Client, client)`. Copy is `POST /copy` + polling the monitor URL (no token);
  move/rename is one `PATCH`. A taken name cannot be copied or moved onto on the server (personal drives ignore
  `conflictBehavior` on copy), so a file falls back to download + upload with `replace` (+ recycle the source on move)
  and a folder returns `Success(null)`.
- Uploads: `PUT …:/name:/content` up to 4 MB, else an upload session in 320 KiB-multiple fragments (10 MiB), sent
  without the token. Cross-provider uploads use `conflictBehavior=replace` (the name was resolved before; overwrite
  kept it on purpose), `CreateFolderAsync` / `CreateEmptyTextFileAsync` use `fail`. A cancelled session is `DELETE`d.
  OneDrive commits only complete uploads, so no partial files.
- `DeleteAsync(toRecycleBin: true)` = `DELETE` (OneDrive recycle bin); `false` = `permanentDelete`, and a drive that
  refuses it gives `NotSupportedException` — never a silent move to the recycle bin.
- `remoteItem` entries (folders shared from other drives) are skipped: they are not addressable under `/me/drive`.
- Search: `items/{id}/search(q=…)`, results filtered to the folder's subtree (by `parentReference.path`, else by walking
  parent ids) since Graph does not document that a folder search stays inside the folder.
- Public link: the item's own (non-inherited) anonymous `view` link, else `createLink` view/anonymous; removing deletes
  those permissions only.
## S3 provider — decisions

- `S3Connection` = one bucket + credentials (init-only). "Same provider" = `IsSameAccount` (endpoint scheme/host/port,
  region, access key id), so copies and moves between buckets of one account stay server-side; renames and deletes
  need the same bucket (`IsSameBucket`).
- No AWS SDK: `S3Signer` is SigV4 (checked against AWS's published vectors); the canonical URI is encoded once (S3
  rule) and the request goes out with `DangerousDisablePathAndQueryCanonicalization`, so the wire path is the signed
  one. Streamed single PUTs are signed `UNSIGNED-PAYLOAD`; buffered bodies (parts, small PUTs) carry their SHA-256.
- Folders are common prefixes (`delimiter=/`); `CreateFolderAsync` writes a zero-byte `name/` marker; a listing
  never shows the folder's own marker. `ContainsFolderAsync` looks at the parent's listing, so servers over a file
  system (rclone, which shows empty directories only that way) answer too.
- Uploads: known length ≤ `MultipartThreshold` → one streamed PUT; otherwise parts of `PartSize` read into one reused
  buffer (a source ending within the first part → one PUT). Any failure or cancel aborts the multipart upload with
  its own 30 s timeout. S3 commits whole objects, so no partial-file dance is needed.
- Server copy: `CopyObject` up to `MultipartCopyThreshold` (≤ 5 GB), above it `UploadPartCopy` ranges; a 501 /
  `NotImplemented`, or a 200 without `CopyPartResult` (rclone takes it for an empty UploadPart), falls back to
  streaming through the client. Folder copy/move = every key under the prefix, then (move) `DeleteObjects` in
  batches of 1000 — only after every copy landed.
- `toRecycleBin: true` → `Failure(NotSupportedException)` before any request. `SearchAsync` lists all keys under
  the prefix without a delimiter and yields matching files and implied folders (once each). No `IPublicLinkItem`:
  presigned URLs expire.
- `rclone serve s3` stores keys as files, so it cannot keep folder markers: the rclone contract fixture skips
  `CreateFolderAsync_ReturnsItemAndCreatesDirectory`; `FakeS3` covers markers and `UploadPartCopy`.
- `S3LiveTests` (`scripts/live-check.sh s3 …`) run the contract, uploads and server copies in parts, awkward names,
  paging and both addressing styles against a real bucket. Tried on `rclone serve s3`, where the four tests that need
  folder markers or `UploadPartCopy` fail as expected. On a real Cloudflare R2 bucket all 32 pass (2026-12-26); not
  yet run against AWS, B2 or MinIO.
- `RcloneProviderTests.Folder_CopyRenameDelete_HandleEveryKey` sometimes hangs with rclone 1.74.4 at 100% CPU (seen
  2026-12-26 on a busy Mac, cause unknown); run the suite with `--blame-hang-timeout 30s` and repeat it.

## IFileRevisionsItem

Optional, like `IOpenableItem`: a file whose provider keeps past states. Only `GoogleDriveFileItem` implements it
(`revisions.list` oldest first, `revisions.get?alt=media`); Google Workspace files return no revisions, since their
content cannot be downloaded. Yandex Disk has no file history in its public REST API, so it does not implement it.
`GoogleDriveFileProvider.FindAsync(relativePath)` finds an item by names below the provider's folder.

## IThumbnailItem

Optional: a file whose provider keeps a small picture of it. `HasThumbnail` is known from the listing (no request);
`OpenThumbnailAsync(size)` returns a buffered JPEG/PNG of about that size, or null when there is none.
- Google Drive: `thumbnailLink` is in the listing fields; the size is the link's `=s<px>` suffix. The link lives for
  hours: a 403/404/410 asks `files.get` for a fresh one and tries once more. Google Docs files have thumbnails too.
- Yandex Disk: the listing's `preview` link (size S, 150 px); its `size` query parameter is set to the nearest larger of
  S/M/L/XL/XXL/XXXL, and if that is refused the link is used as listed. Downloaded through `IFilesClient`, which adds
  the OAuth header.
- Dropbox: `get_thumbnail_v2` (JPEG, `bestfit`, the nearest larger of w32h32 … w2048h1536). `HasThumbnail` is by
  extension (images, HEIC, common videos); a file Dropbox refuses to draw (`unsupported_extension`,
  `unsupported_image`, `conversion_error`) gives null.
- OneDrive: `HasThumbnail` is guessed from the listing (image/photo/video facets, Office/PDF/picture extensions) — work/school
  drives cannot `$expand=thumbnails` on children. `thumbnails/0/c{size}x{size}/content` (redirect to storage, no
  token), falling back to small/medium/large on 400; 404 → null.
- Local, FTP, SFTP, GitHub, WebDAV, S3 do not implement it: a client reads the file itself if it wants a picture.

## ISearchableFileProvider

Optional: a provider that finds items by name below its folder on the backend. An empty query finds nothing.
- Yandex Disk: the REST API has no name search, so `SearchAsync` pages `resources/files` (the flat list of every file
  on the disk, 1000 per request, whatever the folder) and keeps paths below the folder. That list has no folders: a
  matching folder is derived from the paths of files below it and read once (`GetInfoAsync`) for metadata, so a folder
  with no file at any depth below it is never found.
- Google Drive: `name contains '<q>' and trashed = false` (Drive matches word prefixes, not substrings), 1000 per page,
  then `GoogleDriveAncestry` keeps items whose parents lead up to the folder, reading each ancestor once per search.
  `root` is resolved to its real id first (parents never say "root"); items only shared with the user have no visible
  parent chain to it and drop out. Shared drives are not searched.

## IFolderSizeProvider

Optional: a provider that adds up the sizes of its folder's subfolders (every file at any depth) the cheapest way its
backend allows. `MeasureFoldersAsync` yields `FolderSizes` snapshots (bytes by subfolder name, the backend's name
comparison); the last one is `IsComplete`, and in it a missing subfolder holds no files. It throws on a backend failure
(unlike `IFileProvider` methods, as `SearchAsync` does). `FolderSizeTally` keeps the running totals; `FolderSizeWalker`
is the generic walk through `CreateProvider()` (a subfolder whose listing fails is skipped, as `du` does).
- OneDrive: a folder's `size` in Graph is already the total below it — one listing of the folder.
- Dropbox: `list_folder` with `recursive: true`, a snapshot per 2000 entries; names case-insensitive.
- S3: every key under the prefix (no delimiter), a snapshot per 1000.
- GitHub: one `ListRecursiveAsync` (LFS files at their real size).
- Yandex Disk: no folder sizes and no recursive listing — the flat `resources/files` list of the whole disk, 5000 per
  request (the server may apply a smaller limit and says so), whichever folder asks. The finished count covers every
  folder of the disk and answers any folder of the same `IDiskApi` for `FolderSizesCacheDuration` (2 min); every write
  through a provider or a file item of that `IDiskApi` drops it. Folders with no file below are not in the list.
- Google Drive: no folder sizes — level by level, the children of up to 40 folders per query
  (`('a' in parents or 'b' in parents) and trashed = false`, 1000 per page). Shortcuts are not followed; Google Docs
  files add nothing; two subfolders with one name share a total.
- FTP (one listing at a time), SFTP (two), WebDAV (four): `FolderSizeWalker`.
- Local does not implement it: a client walks the disk itself (X-Filer has its own cached walk).

## IPublicLinkItem

Optional: a file or folder that can be shared by a public view-only link. Implemented by the Yandex Disk and Google
Drive file and folder items (not by placeholders). `RemovePublicLinkAsync` returns `true` when a link was removed,
`false` when there was none.
- Yandex Disk: the resource is read first (a listing's `public_url` may be stale); not published → `PublishAsync`,
  then read again for `public_url`. Remove → `UnpublishAsync` only when it is published.
- Google Drive: `permissions.list`; no `anyone` permission → create `{type: anyone, role: reader,
  allowFileDiscovery: false}`; then `files.get(webViewLink)`. An existing `anyone` permission is left as it is (even a
  writer one). Remove deletes every `anyone` permission (`domain` ones stay).
- Dropbox: see "Dropbox provider — decisions" (search through `search_v2`, links through
  `create_shared_link_with_settings`).
- OneDrive: see "OneDrive provider — decisions" (search through `search(q=…)` kept to the folder's subtree, links
  through `createLink` type `view` scope `anonymous`).
- S3 searches (`ListObjectsV2` without a delimiter, names filtered here) but has no public links: presigned URLs
  expire.

## IOpenableItem

Only `FileVault.Local` implements `IOpenableItem` (via `Process.Start` + `UseShellExecute = true`).  
Cloud and protocol providers do **not** implement it.  
Callers check with `item is IOpenableItem openable` before calling `Open()`.

---

## Windows-only providers

Providers that only function on Windows (currently `FileVault.Wsl`) must:
- Guard Windows-only APIs with `OperatingSystem.IsWindows()`.
- Never throw on other platforms for platform discovery helpers.

---

## Contract tests

Every provider **must** have a test class that inherits `FileProviderContractTests` from `FileVault.Contract.Tests`. All 17 base tests run automatically.

Required overrides:

```csharp
protected override Task<IFileProvider> CreateProviderAsync();   // isolated empty root
protected override Task SeedFileAsync(string name, byte[] content);
protected override Task SeedFolderAsync(string name);
protected override Task<byte[]> ReadFileAsync(string name);
protected override Task<bool> FileExistsAsync(string name);
protected override string GetDestPath(string name);            // provider-specific full path
public    override Task TearDown();                            // delete all test artifacts
```

Tests that require external infrastructure (Docker, live API, WSL) must be tagged `[Category("Integration")]`.

---

## README maintenance

**Required on every change that adds, removes, or renames a provider package:**

1. Update the **Supported backends** tagline at the top.
2. Add/update a row in the **Packages** table (with NuGet badge).
3. Add/update the `dotnet add package` line in **Installation**.
4. Add/update a **Quick Start** subsection with a minimal code example.
5. Add/update the **DI** registration example if applicable.

Do all five in the same session as the code change.

---

## CI/CD

- `ci.yml` — runs on push/PR to `main`: build (Release) + `FileVault.Core.Tests` + `FileVault.Local.Tests` + non-integration `FileVault.GoogleDrive.Tests` (fake HTTP handler) + `FileVault.YandexDisk.Tests` (fake `IDiskApi`) + non-integration `FileVault.GitHub.Tests` (`FakeGitHub`) + non-integration `FileVault.WebDav.Tests` (parsing, canned handler) + non-integration `FileVault.Dropbox.Tests` (`FakeDropbox`) + non-integration `FileVault.OneDrive.Tests` (`FakeGraph`) + `FileVault.S3.Tests` without the rclone fixture (`FakeS3`).
- `publish.yml` — runs on `v*` git tags: pack all `IsPackable=true` projects + push to NuGet.org via NuGet Trusted Publishing (no API key: a nuget.org policy for this repo and `publish.yml`, plus the `NUGET_USER` secret — the nuget.org profile name of the policy's creator).
- FTP, Google Drive and WebDAV integration tests are **not** run in CI (require Docker / service account / rclone).
- `publish.yml` — runs on `v*` git tags: pack all `IsPackable=true` projects + push to NuGet.org via NuGet Trusted Publishing (no API key: a nuget.org policy for this repo and `publish.yml`, plus the `NUGET_USER` secret — the nuget.org profile name of the policy's creator).
- FTP, Google Drive and S3 integration tests are **not** run in CI (require Docker / service account / rclone).

---

## Anti-patterns (from production bugs in X-Filer)

- Don't dispose streams inside `FileOperationsHelper.CopyAsync` — ownership stays with the caller.
- Don't stream straight into `destinationPath` (`File.Create`, `OpenWrite`) — a cancelled copy leaves a truncated file and destroys the original on Replace; use [Partial files](#partial-files).
- Don't wrap synchronous SSH.NET calls in `Task.Run(..., ct)` — the token is only checked before start; use the `*Async` APIs of `SftpClient`/`SftpFileStream`.
- Don't return `null` from `CopyFolderInAsync` as an error — `null` result means "recurse yourself".
- Don't set `IsSystem = true` or `IsHidden = true` on placeholder items.
- Don't check `ContainsFileAsync` against a global path — always scope to the current provider directory.
- Don't use `CopyAsync` in `TryMoveFolder` for same-provider moves — use the native move API.
- Don't decide "same provider" by item type alone — compare the client/account instance the item was created with (`ReferenceEquals(item.Client, client)`); otherwise a native copy/move runs on the wrong server or account.
- Don't swallow errors in `Contains*Async` — only "not found" means `false`; a network error answered as `false` makes the caller reuse an existing name and the upload overwrites it.
- Don't tell volumes apart by the path's root: on Unix it is `/` for every volume, and `File.Move` across volumes copies the whole file before it returns. Local moves go through `LocalRename` (`rename(2)`, `EXDEV` → the provider's own copy with progress and cancel; Windows compares roots), off the caller's thread.
- Don't add `async Task` without an `await` — use `Task.FromResult` for synchronous returns.

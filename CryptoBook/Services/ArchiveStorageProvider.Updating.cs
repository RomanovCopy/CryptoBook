using CryptoBook.DTO;
using CryptoBook.Interfaces;

using System.IO;
using System.Security.Cryptography;

namespace CryptoBook.Services;

public sealed partial class ArchiveStorageProvider
{
    private readonly SemaphoreSlim updateGate = new(1, 1);

    internal async Task CloseSourcesAsync(Guid owner, IReadOnlyList<string> paths, CancellationToken token)
    {
        await updateGate.WaitAsync(token);
        try
        {
            var owned = mounts.Where(pair => pair.Value.Owner == owner).ToArray();
            var closing = owned.Where(pair => pair.Value.Workspace is null && pair.Value.Session.UsesSource(paths))
                .Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
            // Nested snapshots depend on their outer mount even though they lock a temporary file.
            bool added;
            do
            {
                added = false;
                foreach(var pair in owned)
                    if(pair.Value.Parent is StorageLocation parent && IsArchive(parent) &&
                       closing.Contains(parent.OpaqueId.Split('/', 2)[0]))
                        added |= closing.Add(pair.Key);
            } while(added);

            List<Mount> closed = [];
            foreach(string id in closing)
                if(mounts.TryRemove(id, out var mount))
                {
                    mount.Session.Dispose();
                    closed.Add(mount);
                }
            List<Exception> failures = [];
            foreach(var mount in closed.Where(mount => mount.Workspace is not null))
            {
                try
                {
                    ArchivePathPolicy.EnsureNoLinks(mount.Workspace!);
                    await ArchiveService.RemoveWorkspaceAsync(mount.Workspace!);
                }
                catch(Exception exception) when(exception is IOException or UnauthorizedAccessException)
                { failures.Add(new IOException(Infrastructure.LocalizationManager.Format("Archive.CleanupFailed", mount.Workspace), exception)); }
            }
            if(failures.Count > 0) throw new AggregateException(failures);
        }
        finally { updateGate.Release(); }
    }

    internal bool CanEdit(StorageLocation location) => Resolve(location).Mount.CanEdit;
    internal string? PersistentDirectory(StorageLocation location)
    {
        var mount = Resolve(location).Mount;
        if(mount.Parent is StorageLocation parent)
            return IsArchive(parent) ? PersistentDirectory(parent) : parent.IsLocal ? parent.OpaqueId : null;
        return Path.GetDirectoryName(mount.Session.ArchivePath);
    }
    internal void CloseDocument(Guid owner, StorageLocation location)
    {
        var value = Resolve(location);
        if(value.Mount.Owner == owner && mounts.TryRemove(value.Id, out var mount)) mount.Session.Dispose();
    }
    internal async Task<StorageLocation> RetainDocumentAsync(Guid owner, StorageLocation location, CancellationToken token)
    {
        var value = Resolve(location);
        if(!value.Mount.CanEdit) return location;
        var root = await MountAsync(owner, value.Mount.Session.ArchivePath, value.Mount.Session.GetPassword(), token);
        return Location(Resolve(root).Id, value.Relative);
    }

    internal Task ReplaceDocumentAsync(StorageLocation location, string source, string hash,
        IProgressReporter progress, CancellationToken token) => UpdateMountAsync(location,
            [new(ArchiveChangeKind.Put, Resolve(location).Relative, source, Overwrite: true)], hash, progress, token);
    internal async Task<string> GetSourceHashAsync(StorageLocation location, CancellationToken token)
    {
        using var input = File.OpenRead(Resolve(location).Mount.Session.ArchivePath);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, token));
    }

    private async Task<FileOperationResult> ChangeAsync(StorageLocation location,
        Func<string, ArchiveChange> change, IProgressReporter? progress, CancellationToken token)
    {
        try
        {
            await UpdateMountAsync(location, [change(Resolve(location).Relative)], null, progress, token);
            return FileOperationResult.Ok();
        }
        catch(OperationCanceledException) { throw; }
        catch(Exception exception) { return FileOperationResult.Fail(exception.Message); }
    }

    internal async Task UpdateMountAsync(StorageLocation location, IReadOnlyList<ArchiveChange> changes,
        string? expectedHash, IProgressReporter? progress, CancellationToken token)
    {
        await updateGate.WaitAsync(token);
        try
        {
            var value = Resolve(location);
            if(!value.Mount.CanEdit || changes.Any(change => change.Path.Length == 0)) throw ReadOnlyError();
            string archive = value.Mount.Session.ArchivePath;
            var affected = mounts.Where(pair => pair.Value.Session.ArchivePath.Equals(archive,
                StringComparison.OrdinalIgnoreCase)).Select(pair => (pair.Key, Mount: pair.Value,
                    Password: pair.Value.Session.GetPassword())).ToArray();
            string? password = value.Mount.Session.GetPassword();
            foreach(var item in affected) item.Mount.Session.Dispose();
            try { await service.UpdateAsync(archive, changes, password, progress: progress, cancellationToken: token, expectedHash: expectedHash); }
            finally
            {
                // Reopen after failure as well. A failed commit must leave the original usable.
                foreach(var item in affected)
                {
                    if(!mounts.ContainsKey(item.Key)) continue;
                    ArchiveReadSession? session = null;
                    try
                    {
                        session = await service.OpenReadSessionAsync(archive, item.Password, CancellationToken.None).ConfigureAwait(false);
                        if(!mounts.TryGetValue(item.Key, out var current) || !ReferenceEquals(current, item.Mount))
                        {
                            session.Dispose();
                            continue;
                        }
                        item.Mount.Index = BuildNodes(session, CancellationToken.None);
                        if(!mounts.ContainsKey(item.Key)) session.Dispose();
                    }
                    catch
                    {
                        // A refresh failure cannot turn an already committed save into a reported failure.
                        mounts.TryRemove(item.Key, out _);
                        session?.Dispose();
                    }
                }
            }
        }
        finally { updateGate.Release(); }
    }

    private static ArchiveIndex BuildNodes(ArchiveReadSession session, CancellationToken token)
    {
        var nodes = new Dictionary<string, ArchiveService.Entry>(session.Entries.Count, StringComparer.OrdinalIgnoreCase);
        var directories = new Dictionary<string, DirectoryIndex>(StringComparer.OrdinalIgnoreCase) { [""] = new() };
        // Walk ancestor paths without allocating a new string for every level of every file.
        var byPath = directories.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach(var entry in session.Entries)
        {
            token.ThrowIfCancellationRequested();
            nodes[entry.RelativePath] = entry;
            if(entry.IsDirectory) directories.TryAdd(entry.RelativePath, new());
            var parent = Path.GetDirectoryName(entry.RelativePath.AsSpan());
            while(true)
            {
                if(!byPath.TryGetValue(parent, out var directory))
                {
                    string path = parent.ToString();
                    directory = new DirectoryIndex();
                    directories.Add(path, directory);
                    nodes.Add(path, new ArchiveService.Entry(path, path, true, 0, null));
                }
                directory.TotalSize = checked(directory.TotalSize + entry.Size);
                if(parent.IsEmpty) break;
                parent = Path.GetDirectoryName(parent);
            }
        }

        // An explicit directory can occur after its children. Link each final path only once.
        foreach(string path in nodes.Keys)
        {
            token.ThrowIfCancellationRequested();
            byPath[Path.GetDirectoryName(path.AsSpan())].Children.Add(path);
        }
        return new ArchiveIndex(session, nodes, directories);
    }

    private static void DeleteSnapshot(string path)
    {
        ArchivePathPolicy.EnsureNoLinks(path);
        ArchiveService.RemoveWorkspaceAsync(path).GetAwaiter().GetResult();
    }
}

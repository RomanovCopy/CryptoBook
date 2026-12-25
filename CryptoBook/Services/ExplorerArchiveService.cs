using CryptoBook.DTO;
using CryptoBook.Interfaces;
using CryptoBook.Views;

using System.Runtime.InteropServices;
using System.Security;

namespace CryptoBook.Services;

/// <summary>Owns the archive sessions and registered roots of one explorer window.</summary>
public sealed class ExplorerArchiveService(
    IStorageFacade storage,
    IProgressDialogService progressDialog,
    IWindowManager windows,
    IMessageService messages,
    ArchiveStorageProvider? archives = null): IDisposable
{
    private Guid? _owner;
    private bool _opening;
    private bool _disposed;

    internal bool IsAvailable => archives is not null && !_disposed;
    internal bool IsClosed(StorageLocation location) =>
        ArchiveStorageProvider.IsArchive(location) && archives?.IsMounted(location) != true;
    internal IReadOnlyList<IContainerSystemItem> Directories { get; private set; } = [];

    internal async Task<StorageLocation?> OpenAsync(Guid owner, string path, CancellationToken token)
    {
        if(archives is null || _opening || _disposed) return null;
        token.ThrowIfCancellationRequested();
        _owner ??= owner;
        if(_owner != owner) throw new InvalidOperationException("Archive sessions belong to another explorer.");
        if(archives.FindRoot(owner, path, storage) is { } existing) return existing;

        _opening = true;
        string? password = null;
        StorageLocation? pending = null;
        try
        {
            StorageLocation source = storage.Resolve(path);
            bool retry = false;
            while(true)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    CancellationToken dialogCancellation = default;
                    var root = await progressDialog.RunAsync(ArchivePathPolicy.Text("Open"), async (progress, dialogToken) =>
                    {
                        dialogCancellation = dialogToken;
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, dialogToken);
                        progress.Report(null, ArchivePathPolicy.Text("Reading"));
                        var mounted = await archives.MountSourceAsync(owner, source, storage, password, linked.Token);
                        pending = mounted;
                        return mounted;
                    });
                    token.ThrowIfCancellationRequested();
                    dialogCancellation.ThrowIfCancellationRequested();
                    pending = null;
                    return _disposed ? null : root;
                }
                catch(ArchivePasswordRequiredException)
                {
                    password = null;
                    token.ThrowIfCancellationRequested();
                    if(_disposed) return null;
                    password = RequestPassword(source, retry);
                    if(password is null || _disposed) return null;
                    retry = true;
                }
            }
        }
        finally
        {
            password = null;
            _opening = false;
            // Cancellation can arrive after mounting, while the progress dialog closes.
            if(_disposed) CloseSessions();
            else if(pending is { } root) CloseSessions(root);
        }
    }

    private string? RequestPassword(StorageLocation source, bool retry)
    {
        Guid dialog = windows.CreateWindow<ArchivePasswordWindow>(new Dictionary<string, object?>
        {
            ["source"] = storage.FormatDisplayPath(source),
            ["retry"] = retry
        });
        windows.ShowWindowDialog(dialog);
        using SecureString? secure = windows.GetResult<SecureString>(dialog);
        if(secure is null) return null;
        IntPtr pointer = Marshal.SecureStringToGlobalAllocUnicode(secure);
        try { return Marshal.PtrToStringUni(pointer); }
        finally { Marshal.ZeroFreeGlobalAllocUnicode(pointer); }
    }

    internal bool HasRoot(StorageLocation root) =>
        Directories.Any(directory => storage.AreEquivalent(directory.Location, root));

    // A nested archive and its parent share a provider but have separate tree roots.
    internal static bool CrossesSessionBoundary(StorageLocation child, StorageLocation parent) =>
        ArchiveStorageProvider.IsArchive(child) &&
        ArchiveStorageProvider.SessionId(child) != ArchiveStorageProvider.SessionId(parent);

    internal void RegisterRoot(IContainerSystemItem directory) =>
        Directories = [.. Directories, directory];

    internal void ReleaseUnregisteredRoot(StorageLocation root) => CloseSessions(root);

    internal string? PersistentDirectory(StorageLocation location) => archives?.PersistentDirectory(location);

    internal async Task ReleaseForDeletionAsync(
        IReadOnlyList<string> paths, string currentPath, Func<ClosedArchiveSessions, Task> onClosed, CancellationToken token)
    {
        if(archives is null || _owner is not Guid owner || _disposed) return;
        string? fallback = GetFallbackDirectory(currentPath, paths);
        try { await archives.CloseSourcesAsync(owner, paths, token); }
        finally
        {
            // Even a failed snapshot cleanup can leave sessions permanently unmounted.
            var closed = Directories.Where(directory => !archives.IsMounted(directory.Location))
                .Select(directory => ArchiveStorageProvider.SessionId(directory.Location)).ToHashSet(StringComparer.Ordinal);
            if(closed.Count > 0)
            {
                var sessions = new ClosedArchiveSessions(closed, fallback);
                Directories = Directories.Where(directory => !sessions.Contains(directory.FullPath)).ToArray();
                await onClosed(sessions);
            }
        }
    }

    private string? GetFallbackDirectory(string currentPath, IReadOnlyList<string> paths)
    {
        if(!StorageLocation.TryParse(currentPath, out var current) || !ArchiveStorageProvider.IsArchive(current) || IsClosed(current) ||
           PersistentDirectory(current) is not string directory) return null;

        // The entire containing folder may itself be scheduled for deletion.
        StorageLocation parent = storage.Resolve(directory);
        foreach(string path in paths)
        {
            StorageLocation source = storage.Resolve(path);
            if(storage.AreEquivalent(source, parent) || storage.IsDescendant(source, parent))
                return storage.GetParent(source)?.ToString();
        }
        return directory;
    }

    internal Task<FileOperationResult?> CreateDirectoryAsync(StorageLocation location, CancellationToken token) =>
        RunChangeAsync((progress, ct) => archives!.CreateContainerWithProgressAsync(location, progress, ct), token);

    internal Task<FileOperationResult?> RenameAsync(StorageLocation location, string name, CancellationToken token) =>
        RunChangeAsync((progress, ct) => archives!.RenameWithProgressAsync(location, name, progress, ct), token);

    private async Task<FileOperationResult?> RunChangeAsync(
        Func<IProgressReporter, CancellationToken, Task<FileOperationResult>> operation, CancellationToken token)
    {
        try
        {
            return await progressDialog.RunAsync(ArchivePathPolicy.Text("Updating"), async (progress, dialogToken) =>
            {
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(dialogToken, token);
                return await operation(progress, cancellation.Token);
            });
        }
        catch(OperationCanceledException) { return null; }
    }

    public void Dispose()
    {
        if(_disposed) return;
        _disposed = true;
        Directories = [];
        CloseSessions();
    }

    private void CloseSessions(StorageLocation? onlyRoot = null)
    {
        if(_owner is not Guid owner) return;
        try { archives?.CloseSessions(owner, onlyRoot); }
        catch(AggregateException exception)
        {
            _ = messages.ShowMessage(ArchivePathPolicy.Text("CleanupTitle"),
                string.Join(Environment.NewLine, exception.InnerExceptions.Select(item => item.Message)));
        }
    }
}

internal sealed record ClosedArchiveSessions(IReadOnlySet<string> SessionIds, string? FallbackDirectory)
{
    internal bool Contains(string path) => StorageLocation.TryParse(path, out var location) &&
        ArchiveStorageProvider.IsArchive(location) && SessionIds.Contains(ArchiveStorageProvider.SessionId(location));
}

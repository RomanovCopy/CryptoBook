using CryptoBook.DTO;
using CryptoBook.Interfaces;

using System.IO;
using System.Runtime.CompilerServices;

namespace CryptoBook.Services;

/// <summary>Loads explorer nodes and reconciles their children with provider snapshots.</summary>
public sealed class ExplorerRefreshService(IFileManagerService files, IStorageFacade storage,
    IFileOperationCoordinator operations)
{
    // Two window scopes can share a tree node. Serialize the read and its publication
    // for that collection only, without retaining nodes after their windows close.
    private static readonly ConditionalWeakTable<IContainerSystemItem, SemaphoreSlim> Updates = new();

    internal string ItemComparisonKey(ISystemItem item) => storage.GetComparisonKey(item.Location);

    internal async Task<bool> HasPendingRecoveryAsync(string directory, CancellationToken token) =>
        !string.IsNullOrWhiteSpace(directory) && storage.Resolve(directory).IsLocal &&
        await operations.HasRecoveryAsync(directory, token);

    internal Task EnsureLoadedAsync(
        IContainerSystemItem container, bool includeHidden, CancellationToken token) =>
        container.IsLoaded ? Task.CompletedTask : LoadAsync(container, includeHidden, refresh: false, token);

    internal Task RefreshAsync(
        IContainerSystemItem container, bool includeHidden, CancellationToken token) =>
        LoadAsync(container, includeHidden, refresh: true, token);

    private async Task LoadAsync(
        IContainerSystemItem container, bool includeHidden, bool refresh, CancellationToken token)
    {
        var gate = Updates.GetValue(container, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token);
        try
        {
            if(refresh)
            {
                await container.FlushMonitoringAsync(token);
                var children = await BrowseAsync(container, includeHidden, token);
                await container.SyncCollectionsAsync(children, ItemComparisonKey, UpdateSystemItem, token);
                container.IsLoaded = true;
                await container.FlushMonitoringAsync(token);
            }
            else if(!container.IsLoaded)
            {
                var children = await BrowseAsync(container, includeHidden, token);
                await AddChildrenAsync(container, children, token);
                container.IsLoaded = true;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task AddChildrenAsync(
        IContainerSystemItem container, List<ISystemItem> children, CancellationToken token)
    {
        FileOperationResult result = await container.AddChildAsync(children, ItemComparisonKey, token);
        if(result.Success)
            return;

        // Monitoring can add some of the same entries while the provider is enumerating.
        var existing = container.Children.Select(ItemComparisonKey).ToHashSet(StringComparer.Ordinal);
        if(!children.All(item => existing.Contains(ItemComparisonKey(item))))
            throw new IOException(result.ErrorMessage);
    }

    private async Task<List<ISystemItem>> BrowseAsync(
        IContainerSystemItem container, bool includeHidden, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var children = await files.BrowseAsync(container.FullPath, null, token, includeHidden);
        token.ThrowIfCancellationRequested();
        foreach(var child in children)
            child.Parent = container;
        return children;
    }

    internal IReadOnlyList<IContainerSystemItem> FindOperationContainers(
        IEnumerable<IContainerSystemItem> roots,
        IEnumerable<string> sourcePaths,
        string? destinationDirectory)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach(string path in sourcePaths)
            AddAffectedKeys(keys, path);
        if(!string.IsNullOrWhiteSpace(destinationDirectory))
            keys.Add(storage.GetComparisonKey(storage.Resolve(destinationDirectory)));

        return FindLoadedContainers(roots, keys);
    }

    internal IReadOnlyList<IContainerSystemItem> FindFileSecurityContainers(
        IEnumerable<IContainerSystemItem> roots,
        IEnumerable<ISystemItem> items,
        string? targetPath,
        string? destinationDirectory)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach(var item in items)
            AddAffectedKeys(keys, item.FullPath, includeDirectory: item is IDirectoryItem);
        AddAffectedKeys(keys, targetPath);
        AddAffectedKeys(keys, destinationDirectory, includeDirectory: true);

        return FindLoadedContainers(roots, keys);
    }

    private void AddAffectedKeys(HashSet<string> keys, string? path, bool includeDirectory = false)
    {
        if(string.IsNullOrWhiteSpace(path))
            return;

        StorageLocation location = storage.Resolve(path);
        if(includeDirectory)
            keys.Add(storage.GetComparisonKey(location));
        if(storage.GetParent(location) is StorageLocation parent)
            keys.Add(storage.GetComparisonKey(parent));
    }

    private IReadOnlyList<IContainerSystemItem> FindLoadedContainers(
        IEnumerable<IContainerSystemItem> roots, HashSet<string> keys)
    {
        // Take a snapshot before reconciliation can change the tree being traversed.
        var result = new List<IContainerSystemItem>();
        var pending = new Stack<IContainerSystemItem>(roots.Reverse());
        var visited = new HashSet<IContainerSystemItem>(ReferenceEqualityComparer.Instance);
        while(pending.TryPop(out var container))
        {
            if(!visited.Add(container))
                continue;
            if(container.IsLoaded && keys.Contains(ItemComparisonKey(container)))
                result.Add(container);
            for(int index = container.DirectoryChildren.Count - 1; index >= 0; index--)
                pending.Push(container.DirectoryChildren[index]);
        }
        return result;
    }

    private static void UpdateSystemItem(ISystemItem existing, ISystemItem incoming)
    {
        existing.Name = incoming.Name;
        existing.FullPath = incoming.FullPath;
        existing.DisplayPath = incoming.DisplayPath;
        existing.RootDirectory = incoming.RootDirectory;
        existing.Size = incoming.Size;
        existing.LastWriteTimeUtc = incoming.LastWriteTimeUtc;
        existing.Parent = incoming.Parent;
        existing.Capabilities = incoming.Capabilities;
        existing.StatusText = incoming.StatusText;

        if(existing is IFileItem existingFile && incoming is IFileItem incomingFile)
        {
            existingFile.Extension = incomingFile.Extension;
            existingFile.IsHidden = incomingFile.IsHidden;
            existingFile.IsReadOnly = incomingFile.IsReadOnly;
        }
    }
}

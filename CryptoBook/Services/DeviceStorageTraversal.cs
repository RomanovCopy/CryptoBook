using CryptoBook.DTO;
using CryptoBook.Interfaces;

namespace CryptoBook.Services;

internal sealed class DeviceStorageTraversal(
    IStorageProvider provider,
    Func<StorageLocation, bool, CancellationToken, Task<IReadOnlyList<StorageItemMetadata>>> readChildren)
{
    public Task<long> GetTotalSizeAsync(
        StorageLocation location,
        CancellationToken cancellationToken) =>
        TraverseAsync(location, null, cancellationToken);

    public async Task<IReadOnlyList<StorageDeletionEntry>> BuildDeletionPlanAsync(
        StorageLocation location,
        CancellationToken cancellationToken)
    {
        var plan = new List<StorageDeletionEntry>();
        await TraverseAsync(location, plan, cancellationToken);
        return plan;
    }

    private async Task<long> TraverseAsync(
        StorageLocation location,
        List<StorageDeletionEntry>? plan,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        StorageItemMetadata? item = await provider.GetMetadataAsync(location, cancellationToken);
        long total = item?.Size ?? 0;
        if(item?.IsContainer == true)
        {
            // Root metadata already includes the device state. For a selected subfolder
            // use the public listing once to check availability before descending.
            bool onlineRoot = item.Kind == StorageItemKind.Root &&
                item.Capabilities.HasFlag(StorageProviderCapabilities.Browse);
            var children = onlineRoot
                ? await readChildren(location, true, cancellationToken)
                : await provider.GetChildrenAsync(location, includeHidden: true, cancellationToken);
            total = await VisitChildrenAsync(children, plan, cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
        plan?.Add(new StorageDeletionEntry(location, item?.Size ?? 0));
        return total;
    }

    private async Task<long> VisitChildrenAsync(
        IReadOnlyList<StorageItemMetadata> children,
        List<StorageDeletionEntry>? plan,
        CancellationToken cancellationToken)
    {
        long total = 0;
        foreach(StorageItemMetadata child in children)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if(child.IsContainer)
            {
                var nested = await readChildren(child.Location, true, cancellationToken);
                total += await VisitChildrenAsync(nested, plan, cancellationToken);
            }
            else
                total += child.Size;
            plan?.Add(new StorageDeletionEntry(child.Location, child.Size));
        }
        return total;
    }
}

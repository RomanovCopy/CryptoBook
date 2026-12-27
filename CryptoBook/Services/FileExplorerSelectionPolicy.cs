using CryptoBook.DTO;
using CryptoBook.Interfaces;

using System.Collections;
using System.Collections.ObjectModel;
using System.IO;

namespace CryptoBook.Services
{
    public static class FileExplorerSelectionPolicy
    {
        // Only snapshots created here are detached from a live (possibly mutable) list.
        private sealed class Snapshot(ISystemItem[] items): ReadOnlyCollection<ISystemItem>(items);

        internal static bool Supports(ISystemItem item, StorageProviderCapabilities capability) =>
            capability == StorageProviderCapabilities.None ||
            item.Capabilities.HasFlag(capability) ||
            (item.Capabilities == StorageProviderCapabilities.None && item.Location.IsLocal);

        internal static string? GetDeletionWarningKey(IReadOnlyList<ISystemItem> items)
        {
            if(items.All(item => item.Location.IsLocal)) return null;
            if(items.All(item => ArchiveStorageProvider.IsArchive(item.Location))) return "Archive.DeleteWarning";
            if(items.All(item => item.Location.ProviderId is AndroidLocatorCodec.ProviderId or WpdLocatorCodec.ProviderId))
                return "Explorer.PermanentDeleteAndroidWarning";
            return "Explorer.PermanentDeleteWarning";
        }

        public static IReadOnlyList<ISystemItem> CreateSnapshot(object? selection)
        {
            if(selection is Snapshot snapshot)
                return snapshot;

            IEnumerable<ISystemItem> items = selection switch
            {
                ISystemItem item => [item],
                IEnumerable enumerable => enumerable.OfType<ISystemItem>(),
                _ => []
            };

            return new Snapshot(items.ToArray());
        }

        public static IReadOnlyList<ISystemItem> NormalizeForOperation(object? selection, IStorageFacade storage)
        {
            IReadOnlyList<ISystemItem> snapshot = CreateSnapshot(selection);
            try
            {
                if(snapshot.Count == 0) return snapshot;
                if(snapshot.Count == 1)
                {
                    if(string.IsNullOrWhiteSpace(snapshot[0].FullPath)) return [];
                    // Validate even a single tree item (e.g. an archive that has been closed).
                    _ = storage.GetComparisonKey(snapshot[0].Location);
                    return snapshot;
                }
                return Array.AsReadOnly(StorageSelection.TopLevel(storage, snapshot,
                    item => item.Location, item => item is IContainerSystemItem));
            }
            catch(Exception exception) when(
                exception is ArgumentException or FormatException or NotSupportedException or IOException
                    or InvalidDataException or InvalidOperationException)
            {
                // A stale selection (e.g. a closed archive) must not enable a partial operation.
                return [];
            }
        }

        public static bool IsSingle(object? selection) =>
            CreateSnapshot(selection).Count == 1;

        public static bool ContainsDrive(object? selection) =>
            CreateSnapshot(selection).Any(item => item is IDriveItem);
    }
}

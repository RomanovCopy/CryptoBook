using CryptoBook.Interfaces;

using System.Collections;
using System.Collections.ObjectModel;
using System.IO;

namespace CryptoBook.Services
{
    public static class FileExplorerSelectionPolicy
    {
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
            IEnumerable<ISystemItem> items = selection switch
            {
                ISystemItem item => [item],
                IEnumerable enumerable => enumerable.OfType<ISystemItem>(),
                _ => []
            };

            return new ReadOnlyCollection<ISystemItem>(items.ToArray());
        }

        public static IReadOnlyList<ISystemItem> NormalizeForOperation(object? selection, IStorageFacade storage)
        {
            IReadOnlyList<ISystemItem> snapshot = CreateSnapshot(selection);
            try
            {
                return Array.AsReadOnly(StorageSelection.TopLevel(storage,
                    snapshot.Where(item => !string.IsNullOrWhiteSpace(item.FullPath)),
                    item => item.Location, item => item is IContainerSystemItem));
            }
            catch(Exception exception) when(
                exception is ArgumentException or FormatException or NotSupportedException or IOException)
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

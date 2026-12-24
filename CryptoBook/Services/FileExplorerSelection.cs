using CryptoBook.DTO;
using CryptoBook.Interfaces;

namespace CryptoBook.Services;

// Keep the UI selection intact. Only file operations discard aliases and descendants.
internal sealed class FileExplorerSelection
{
    internal static FileExplorerSelection Empty { get; } = new();
    private readonly HashSet<string>? _archiveSessions;
    private readonly bool _allLocal;

    internal IReadOnlyList<ISystemItem> Items { get; } = [];
    internal IReadOnlyList<ISystemItem> TopLevel { get; } = [];
    internal bool ContainsDrive { get; }
    internal IReadOnlyList<ISystemItem> OperationItems => ContainsDrive ? [] : TopLevel;
    internal bool CanCopyPath => TopLevel.Count > 0;
    internal bool CanCopy => Supports(StorageProviderCapabilities.Read);
    internal bool CanDelete => Supports(StorageProviderCapabilities.Delete);
    internal bool CanCut => CanCopy && CanDelete;
    internal bool CanEncrypt => Supports(StorageProviderCapabilities.Encrypt);
    internal bool CanCreateArchive { get; private set; }
    internal bool CanReadArchive => CanCreateArchive && Items is [IFileItem file] &&
        ArchivePathPolicy.IsSupportedArchive(file.FullPath);
    internal bool CanBatchRename { get; private set; }
    internal bool CanMove { get; private set; }
    internal bool CanDecrypt { get; private set; }
    internal bool CanCreateProtectedCopy { get; private set; }
    private StorageProviderCapabilities _commonCapabilities;

    private FileExplorerSelection() { }

    internal FileExplorerSelection(object? selection, IStorageFacade storage)
    {
        Items = FileExplorerSelectionPolicy.CreateSnapshot(selection);
        TopLevel = FileExplorerSelectionPolicy.NormalizeForOperation(Items, storage);
        _allLocal = Items.Count > 0;
        foreach(var item in Items)
        {
            ContainsDrive |= item is IDriveItem;
            if(string.IsNullOrWhiteSpace(item.FullPath) || !StorageLocation.TryParse(item.FullPath, out var location))
            {
                _allLocal = false;
                continue;
            }
            _allLocal &= location.IsLocal;
            // A mount can disappear without changing any selected item, even a covered child.
            if(ArchiveStorageProvider.IsArchive(location))
                (_archiveSessions ??= new(StringComparer.Ordinal)).Add(ArchiveStorageProvider.SessionId(location));
        }
        RefreshPermissions();
    }

    internal bool HasClosedArchive(ArchiveStorageProvider? archives)
    {
        if(_archiveSessions is null || archives is null) return false;
        foreach(string session in _archiveSessions)
            if(!archives.IsMounted(session)) return true;
        return false;
    }

    private bool Supports(StorageProviderCapabilities required) =>
        OperationItems.Count > 0 && _commonCapabilities.HasFlag(required);

    internal void RefreshPermissions()
    {
        CanCreateArchive = _allLocal && TopLevel.Count > 0;
        CanBatchRename = CanCreateArchive && Items.Count >= 2;
        foreach(var item in Items)
        {
            if(!CanCreateArchive && !CanBatchRename) break;
            if(item.IsEditing)
            {
                CanCreateArchive = CanBatchRename = false;
                break;
            }
            var capabilities = item.Capabilities;
            CanCreateArchive &= item is IFileItem or IDirectoryItem &&
                !item.FullPath.StartsWith(@"\\", StringComparison.Ordinal) &&
                (capabilities == StorageProviderCapabilities.None || capabilities.HasFlag(StorageProviderCapabilities.Read));
            CanBatchRename &= item is IFileItem &&
                (capabilities == StorageProviderCapabilities.None || capabilities.HasFlag(StorageProviderCapabilities.Rename));
        }

        _commonCapabilities = StorageProviderCapabilities.Read | StorageProviderCapabilities.Delete |
            StorageProviderCapabilities.Encrypt;
        CanMove = CanDecrypt = CanCreateProtectedCopy = OperationItems.Count > 0;
        foreach(var item in OperationItems)
        {
            bool local = _allLocal || item.Location.IsLocal;
            var capabilities = item.Capabilities;
            // Local items without explicit capabilities retain the legacy defaults.
            if(!local || capabilities != StorageProviderCapabilities.None)
                _commonCapabilities &= capabilities;
            CanMove &= item.Parent is not null;
            CanDecrypt &= local
                ? capabilities == StorageProviderCapabilities.None || capabilities.HasFlag(StorageProviderCapabilities.Encrypt)
                : item is IFileItem && capabilities.HasFlag(StorageProviderCapabilities.Read);
            CanCreateProtectedCopy &= item is IFileItem || item is IDirectoryItem && local;
        }
        CanMove &= CanCut;
        CanCreateProtectedCopy &= CanEncrypt;
    }
}

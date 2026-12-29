using CryptoBook.DTO;
using CryptoBook.Interfaces;

using System.ComponentModel;

namespace CryptoBook.Services;

/// <summary>Owns the prepared list selection and its subscriptions for one explorer.</summary>
public sealed class ExplorerSelectionService: IDisposable
{
    private readonly IStorageFacade _storage;
    private readonly ArchiveStorageProvider? _archives;
    private readonly PropertyChangedEventHandler _itemChanged;
    private FileExplorerSelection _current = FileExplorerSelection.Empty;
    private bool _disposed;

    public ExplorerSelectionService(IStorageFacade storage, ArchiveStorageProvider? archives = null)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _archives = archives;
        _itemChanged = OnItemChanged;
    }

    internal event Action? AvailabilityChanged;
    internal IReadOnlyList<ISystemItem> Items => _current.Items;

    internal bool SetItems(IReadOnlyList<ISystemItem> items)
    {
        if(_disposed || ReferenceEquals(items, Items)) return false;
        var next = new FileExplorerSelection(items, _storage);
        DetachItems();
        _current = next;
        foreach(var item in Items)
            item.PropertyChanged += _itemChanged;
        return true;
    }

    internal FileExplorerSelection Resolve(object? parameter)
    {
        if(_disposed || parameter is null) return FileExplorerSelection.Empty;
        // A tree command supplies its own target. It must never replace the list snapshot.
        var selection = ReferenceEquals(parameter, Items)
            ? _current
            : new FileExplorerSelection(parameter, _storage);
        return selection.TopLevel.Count == 0 || selection.HasClosedArchive(_archives)
            ? FileExplorerSelection.Empty
            : selection;
    }

    internal ISystemItem? GetSingleItem(object? parameter) =>
        Resolve(parameter).Items is [var item] ? item : null;

    internal bool CanOpen(object? parameter) =>
        GetSingleItem(parameter) is { IsEditing: false } item &&
        (item is IContainerSystemItem
            ? FileExplorerSelectionPolicy.Supports(item, StorageProviderCapabilities.Browse)
            : IsSupportedArchive(item) || item is IFileItem file && CanOpenFile(file));

    internal static bool CanOpenFile(IFileItem file) =>
        ArchiveStorageProvider.IsArchive(file.Location) || DeviceMediaService.CanOpen(file) ||
        FileExplorerSelectionPolicy.Supports(file, StorageProviderCapabilities.OpenExternally);

    internal bool CanOpenArchive(object? parameter) => IsSupportedArchive(GetSingleItem(parameter));

    internal IFileItem? GetMarkdownFile(object? parameter) =>
        GetSingleItem(parameter) is IFileItem { IsEditing: false } file &&
        string.Equals(file.Extension, ".md", StringComparison.OrdinalIgnoreCase) &&
        FileExplorerSelectionPolicy.Supports(file, StorageProviderCapabilities.Read | StorageProviderCapabilities.RawStreams)
            ? file : null;

    private static bool IsSupportedArchive(ISystemItem? item) =>
        item is IFileItem file && ArchivePathPolicy.IsSupportedArchive(file.Name + file.Extension);

    internal IFileItem? GetOpenWithFile(object? parameter) =>
        GetSingleItem(parameter) is IFileItem file &&
        FileExplorerSelectionPolicy.Supports(file, StorageProviderCapabilities.OpenExternally) ? file : null;

    internal string? GetFolderOpenWithPath(object? parameter) =>
        GetSingleItem(parameter) is IDirectoryItem { Location.IsLocal: true } folder &&
        FileExplorerSelectionPolicy.Supports(folder, StorageProviderCapabilities.OpenExternally)
            ? folder.Location.ToString()
            : null;

    internal bool CanRename(object? parameter) =>
        GetSingleItem(parameter) is { IsEditing: false } item && item is not IDriveItem &&
        FileExplorerSelectionPolicy.Supports(item, StorageProviderCapabilities.Rename);

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch(e.PropertyName)
        {
            case null or "" or nameof(ISystemItem.FullPath) or nameof(ISystemItem.Location):
                _current = new FileExplorerSelection(Items, _storage);
                break;
            case nameof(ISystemItem.Capabilities) or nameof(ISystemItem.Parent) or nameof(ISystemItem.IsEditing):
                _current.RefreshPermissions();
                break;
            case nameof(ISystemItem.Name) or nameof(IFileItem.Extension):
                // Archive commands inspect the current file name directly.
                break;
            default:
                return;
        }
        AvailabilityChanged?.Invoke();
    }

    private void DetachItems()
    {
        foreach(var item in Items)
            item.PropertyChanged -= _itemChanged;
        _current = FileExplorerSelection.Empty;
    }

    public void Dispose()
    {
        if(_disposed) return;
        _disposed = true;
        DetachItems();
        AvailabilityChanged = null;
    }
}

using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Views;

namespace CryptoBook.Services;

/// <summary>Creation dialogs and inline rename state for one explorer.</summary>
public sealed class ExplorerItemEditService(
    IExplorerOperationHost explorer,
    ExplorerArchiveService archives,
    ExplorerDocumentLinkService links,
    ExplorerRefreshService refresh,
    IFileManagerService files,
    IStorageFacade storage,
    ILocalFileSystemFacade localFiles,
    ISystemItemCreateService items,
    IWindowManager windows,
    IMessageService messages) : IDisposable
{
    private ISystemItem? _editing;
    private string _originalName = string.Empty;

    internal static bool CanCreateFile(ISystemItem? target) =>
        target is IContainerSystemItem && !ArchiveStorageProvider.IsArchive(target.Location) &&
        FileExplorerSelectionPolicy.Supports(target, StorageProviderCapabilities.Write);

    internal static bool CanCreateDirectory(ISystemItem? target) =>
        target is IContainerSystemItem &&
        FileExplorerSelectionPolicy.Supports(target, StorageProviderCapabilities.CreateContainer);

    internal void ShowNewFileDialog() => windows.ShowWindow(windows.CreateWindow<NewFileDialog>());

    internal async Task CreateDirectoryAsync(IContainerSystemItem parent, CancellationToken token)
    {
        Guid dialog = windows.CreateWindow<DirectoryNameDialog>();
        windows.ShowWindowDialog(dialog);
        string? name = windows.GetResult<string?>(dialog)?.Trim();
        if(name is null) return;
        token.ThrowIfCancellationRequested();

        string? error = string.IsNullOrWhiteSpace(name) ? LocalizationManager.GetString("Explorer.DirectoryNameEmpty")
            : FileNameValidation.IsReserved(name) ? LocalizationManager.Format("Explorer.DirectoryNameReserved", name)
            : FileNameValidation.Validate(name) is not null ? LocalizationManager.GetString("Explorer.DirectoryNameInvalid")
            : null;
        if(error is not null)
        {
            await ShowAsync("Explorer.CreateDirectoryError", error);
            return;
        }

        string path = parent.FullPath;
        StorageLocation location = storage.GetChild(parent.Location, name);
        if(await storage.GetMetadataAsync(location, token) is not null)
        {
            await ShowAsync("Explorer.CreateDirectoryError", LocalizationManager.Format("Explorer.ItemAlreadyExists", name));
            return;
        }

        token.ThrowIfCancellationRequested();
        var result = ArchiveStorageProvider.IsArchive(location) && archives.IsAvailable
            ? await archives.CreateDirectoryAsync(location, token)
            : await files.CreateDirectoryAsync(path, name, token);
        if(result is null || explorer.IsClosed) return;
        if(!result.Success)
        {
            await ShowAsync("Explorer.CreateDirectoryError", result.ErrorMessage);
            return;
        }

        try
        {
            // Monitoring may already have added the new node. AddChildAsync deduplicates by provider key.
            var metadata = await storage.GetMetadataAsync(location) ??
                new StorageItemMetadata(location, name, StorageItemKind.Container, Capabilities: storage.GetCapabilities(location));
            if(explorer.IsClosed) return;
            await parent.AddChildAsync([items.CreateDirectory(metadata, parent)], refresh.ItemComparisonKey);
            if(!explorer.IsClosed)
                await parent.SortingAsync(SystemItemSortType.Name);
        }
        catch(Exception exception)
        {
            await ReportRefreshErrorAsync(exception);
        }
    }

    internal void BeginRename(ISystemItem item)
    {
        if(_editing is not null)
            FinishRename(_editing, revert: true);
        _editing = item;
        _originalName = item.Name;
        item.IsEditing = true;
    }

    public void Dispose()
    {
        // A loaded row can outlive the window that started editing it.
        if(_editing is not null)
            FinishRename(_editing, revert: true);
    }

    internal bool IsEditing(object? parameter) =>
        _editing is { IsEditing: true } && ReferenceEquals(parameter, _editing);

    internal async Task CancelRenameAsync(ISystemItem item, CancellationToken token)
    {
        Guid id = await messages.ShowMessage(LocalizationManager.GetString("Explorer.CancelOperation"),
            LocalizationManager.Format("Explorer.RenameCanceledConfirmation", Environment.NewLine), true);
        token.ThrowIfCancellationRequested();
        if(IsEditing(item) && messages.ShowConfirmation(id))
            FinishRename(item, revert: true);
    }

    internal async Task RenameAsync(ISystemItem item, CancellationToken token)
    {
        if(string.IsNullOrWhiteSpace(item.Name))
        {
            item.Name = _originalName;
            return;
        }
        string name = item is IFileItem file ? FileNameValidation.RenameFile(item.Name, file.Extension) : item.Name;
        if(FileNameValidation.Validate(name) is { } error)
        {
            item.Name = _originalName;
            await ShowAsync("Explorer.RenameError", error);
            return;
        }

        bool committed = false;
        try
        {
            var source = item.Location;
            if(storage.GetParent(source) is not { } parent) return;
            var target = storage.GetChild(parent, name);
            var result = ArchiveStorageProvider.IsArchive(source) && archives.IsAvailable
                ? await archives.RenameAsync(source, name, token)
                : await files.RenameAsync(item.FullPath, name, token);
            if(result is null) return;
            if(!result.Success)
            {
                await ShowAsync("Explorer.RenameError", result.ErrorMessage);
                return;
            }

            committed = true;
            await links.RenamedAsync(source, target);
            if(explorer.IsClosed) return;
            try
            {
                item.FullPath = storage.Format(target);
                if(item is IFileItem renamed)
                {
                    renamed.Name = localFiles.GetNameWithoutExtension(name);
                    renamed.Extension = localFiles.GetExtension(name);
                }
                item.DisplayPath = storage.FormatDisplayPath(target);
            }
            catch(Exception exception)
            {
                await ReportRefreshErrorAsync(exception);
            }
        }
        finally
        {
            if(!explorer.IsClosed)
                FinishRename(item, revert: !committed);
        }
    }

    private void FinishRename(ISystemItem item, bool revert)
    {
        if(revert) item.Name = _originalName;
        _editing = null;
        item.IsEditing = false;
    }

    private Task ReportRefreshErrorAsync(Exception exception) => ShowAsync("Explorer.RefreshError",
        LocalizationManager.Format("Explorer.RefreshAfterOperationFailed", Environment.NewLine, exception.Message));

    private Task ShowAsync(string title, string? message) =>
        explorer.IsClosed ? Task.CompletedTask :
            messages.ShowMessage(LocalizationManager.GetString(title), message ?? string.Empty);
}

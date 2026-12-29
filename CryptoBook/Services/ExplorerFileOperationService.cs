using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;

namespace CryptoBook.Services;

/// <summary>Connects one explorer's clipboard, confirmations and refresh to the shared coordinator.</summary>
public sealed class ExplorerFileOperationService(
    IExplorerOperationHost explorer,
    ExplorerRefreshService refresh,
    ExplorerNavigationService navigation,
    ExplorerDocumentLinkService links,
    IFileOperationCoordinator coordinator,
    IStorageFacade storage,
    IFileClipboardService clipboard,
    ITextClipboardService textClipboard,
    IFolderPickerService folders,
    IMessageService messages)
{
    internal Task CopyPathsAsync(IReadOnlyList<ISystemItem> items) =>
        textClipboard.TrySetText(string.Join(Environment.NewLine, items.Select(item => item.FullPath)))
            ? Task.CompletedTask
            : ShowAsync("Explorer.CopyPathError", LocalizationManager.GetString("AI.CopyFailed"));

    internal void SetClipboard(FileExplorerSelection selection, ClipboardOperationKind operation)
    {
        if(operation == ClipboardOperationKind.Move ? selection.CanCut : selection.CanCopy)
            clipboard.SetOperationItems(selection.OperationItems, operation);
    }

    internal bool CanPaste(ISystemItem? target, string directory) =>
        !string.IsNullOrWhiteSpace(directory) && target is IContainerSystemItem &&
        FileExplorerSelectionPolicy.Supports(target, StorageProviderCapabilities.Write) &&
        !clipboard.GetData().IsEmpty;

    internal Task PasteAsync(string directory, CancellationToken token)
    {
        ClipboardData data = clipboard.GetData();
        if(data.IsEmpty) return Task.CompletedTask;
        var operation = data.Operation == ClipboardOperationKind.Copy ? FileTransferKind.Copy : FileTransferKind.Move;
        return TransferAsync(data.SourcePaths, directory, operation, token, data);
    }

    internal async Task MoveAsync(IReadOnlyList<ISystemItem> items, CancellationToken token)
    {
        string[] paths = items.Select(item => item.FullPath).ToArray();
        string? initial = items[0].Parent?.FullPath ?? storage.GetParent(items[0].Location)?.ToString();
        string? destination = await folders.PickFolderAsync(initial, token);
        if(!string.IsNullOrWhiteSpace(destination))
            await TransferAsync(paths, destination, FileTransferKind.Move, token);
    }

    internal bool CanDrop(object? parameter)
    {
        if(parameter is not FileDropRequest request || request.SourcePaths.Count == 0 ||
            string.IsNullOrWhiteSpace(request.DestinationDirectory))
            return false;

        try
        {
            var destination = storage.Resolve(request.DestinationDirectory);
            foreach(string path in request.SourcePaths)
            {
                var source = storage.Resolve(path);
                if(storage.AreEquivalent(source, destination) || storage.IsDescendant(source, destination))
                    return false;
            }
            return true;
        }
        catch(Exception)
        {
            // Drag data can refer to an unavailable provider or a closed archive.
            return false;
        }
    }

    internal Task DropAsync(FileDropRequest request, CancellationToken token) =>
        TransferAsync(request.SourcePaths.ToArray(), request.DestinationDirectory, request.Operation, token);

    private async Task TransferAsync(IReadOnlyList<string> paths, string destination, FileTransferKind operation,
        CancellationToken token, ClipboardData? pasted = null)
    {
        token.ThrowIfCancellationRequested();
        string title = operation == FileTransferKind.Copy ? "Explorer.CopyError" : "Explorer.MoveError";
        FileOperationBatchResult result;
        try
        {
            result = await coordinator.TransferAsync(paths, destination, operation, token,
                () => RefreshAsync(paths, destination));
        }
        catch(Exception exception) when(exception is not OperationCanceledException)
        {
            await ShowAsync(title, exception.Message);
            return;
        }

        if(pasted is { Operation: ClipboardOperationKind.Move } && result.Success)
            clipboard.ClearIfCurrent(pasted);
        if(result.LocalMoves is { Count: > 0 } moved)
            await links.UpdatePathsAsync(moved);
        await ReportAsync(result, title);
    }

    internal async Task DeleteAsync(IReadOnlyList<ISystemItem> items, CancellationToken token)
    {
        string[] paths = items.Select(item => item.FullPath).ToArray();
        string? warning = FileExplorerSelectionPolicy.GetDeletionWarningKey(items);
        if(warning is not null && !await ConfirmAsync(
            warning == "Archive.DeleteWarning" ? "Archive.DeleteTitle" : "Explorer.PermanentDeleteTitle",
            warning, token))
            return;

        var result = await coordinator.DeleteAsync(paths, token,
            synchronizeViewAsync: () => RefreshAsync(paths, null),
            prepareLocalDeletionAsync: navigation.ReleaseForDeletionAsync);
        if(result.Failure is null && result.Canceled && result.HasPartialChanges)
        {
            string key = warning == "Archive.DeleteWarning" ? "Archive.DeleteCanceledPartial"
                : warning is null && result.PermanentlyDeletedCount == 0
                    ? "Explorer.RecycleCanceledPartial" : "Explorer.DeleteCanceledPartial";
            await ShowAsync("Explorer.DeleteCanceledTitle", LocalizationManager.GetString(key));
        }
        await ReportAsync(result, "Explorer.DeleteError");
    }

    internal async Task RestoreAsync(string directory, CancellationToken token)
    {
        if(!await ConfirmAsync("Explorer.RestoreFiles", "Explorer.RestoreFilesConfirmation", token))
            return;

        var result = await coordinator.RestoreAsync(directory, token);
        // Once recovery moved a file, complete the link updates even if the explorer closes.
        await links.UpdatePathsAsync(result.RestoredPaths);
        try { await RefreshAsync([directory], directory); }
        catch(Exception exception) { result.ViewRefreshError = exception.Message; }

        if(result.Success && result.ViewRefreshError is null)
            await ShowAsync("Explorer.RestoreFiles", LocalizationManager.GetString("Explorer.RestoreFilesDone"));
        await ReportAsync(result, "Explorer.RestoreFiles");
    }

    private Task RefreshAsync(IReadOnlyList<string> paths, string? destination) =>
        explorer.IsClosed ? Task.CompletedTask : explorer.RefreshAffectedContainersAsync(
            refresh.FindOperationContainers(explorer.ExplorerRoots, paths, destination));

    private async Task<bool> ConfirmAsync(string title, string message, CancellationToken token)
    {
        Guid id = await messages.ShowMessage(LocalizationManager.GetString(title),
            LocalizationManager.GetString(message), true);
        token.ThrowIfCancellationRequested();
        return !explorer.IsClosed && messages.ShowConfirmation(id);
    }

    private async Task ReportAsync(FileOperationBatchResult result, string title)
    {
        if(result.Failure is { } failure)
            await ShowAsync(title, failure.ErrorMessage);
        if(result.CleanupWarning is { } warning)
            await ShowAsync("Explorer.RestoreFiles", warning);
        if(result.ViewRefreshError is { } error)
            await ShowAsync("Explorer.RefreshError", result.Success
                ? LocalizationManager.Format("Explorer.RefreshAfterOperationFailed", Environment.NewLine, error)
                : error);
    }

    private Task ShowAsync(string title, string? message) =>
        explorer.IsClosed ? Task.CompletedTask :
            messages.ShowMessage(LocalizationManager.GetString(title), message ?? string.Empty);
}

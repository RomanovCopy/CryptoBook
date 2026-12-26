using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Security;

using System.IO;

namespace CryptoBook.Services;

/// <summary>Coordinates file protection and export for one explorer. The file services own the formats and writes.</summary>
public sealed class ExplorerFileSecurityService(
    IExplorerOperationHost explorer,
    ExplorerRefreshService refresh,
    ExplorerFileSecurityDialogs dialogs,
    IFileSecurityService security,
    IDecryptionExportService export,
    IKeyProvider keys,
    IProgressDialogService progressDialog,
    IMessageService messages,
    IStorageFacade storage,
    ILocalFileSystemFacade localFiles,
    IFileManagerService files)
{
    private readonly string _temporaryRoot = InitializeTemporaryRoot(localFiles);

    internal bool IsAvailable => !explorer.IsClosed && !explorer.IsCurrentDirectoryUnavailable && keys.HasKey;

    internal async Task CreateProtectedCopiesAsync(IReadOnlyList<ISystemItem> items, CancellationToken token)
    {
        string? directory = items is [IFileItem]
            ? dialogs.ParentOf(items[0])
            : await dialogs.PickFolderAsync(items[0], token);
        if(string.IsNullOrWhiteSpace(directory))
            return;

        var result = await RunAsync("Explorer.CreatingProtectedCopies", token,
            (progress, ct) => security.CreateProtectedCopiesAsync(items, directory, progress, ct),
            () => refresh.FindOperationContainers(Roots, items.Select(item => item.FullPath), directory));
        if(!result.Canceled)
            await dialogs.ShowProtectedCopyResultAsync(result, directory);
    }

    internal async Task EncryptAsync(IReadOnlyList<ISystemItem> items, CancellationToken token)
    {
        await ValidateSourcesAsync(items, token);
        if(items.Count > 1)
        {
            if(!await dialogs.ConfirmReplacementAsync(items, decrypt: false, token))
                return;
            var batch = await RunAsync("Explorer.Encryption", token,
                (progress, ct) => security.EncryptAsync(items, progress, ct),
                () => refresh.FindFileSecurityContainers(Roots, items, null, null));
            if(!batch.Canceled)
                await dialogs.ShowBatchResultAsync(batch, decrypt: false, token);
            return;
        }

        ISystemItem item = items[0];
        // Directory encryption always replaces files in place and does not change the saved file mode.
        var mode = item is IDirectoryItem ? EncryptionTargetMode.ReplaceSource : dialogs.ChooseMode(item, decrypt: false);
        token.ThrowIfCancellationRequested();
        string? target = item is IDirectoryItem ? item.FullPath : await dialogs.ChooseEncryptionTargetAsync(item, mode, token);
        if(string.IsNullOrWhiteSpace(target))
            return;
        if(mode == EncryptionTargetMode.ReplaceSource && !await dialogs.ConfirmReplacementAsync(items, decrypt: false, token))
            return;

        var result = await RunAsync("Explorer.Encryption", token,
            (progress, ct) => security.EncryptAsync(item, target, mode, progress, ct),
            () => refresh.FindFileSecurityContainers(Roots, items, target, null));
        if(!result.Success)
            await messages.ShowMessage(LocalizationManager.GetString("Explorer.EncryptionError"), result.ErrorMessage);
    }

    internal async Task DecryptAsync(IReadOnlyList<ISystemItem> items, CancellationToken token)
    {
        await ValidateSourcesAsync(items, token);
        ISystemItem item = items[0];
        if(items is [IFileItem] && (!item.Location.IsLocal || IsContainerFile(item.FullPath)))
        {
            await ExportAsync(item, token);
            return;
        }

        var mode = dialogs.ChooseMode(item, decrypt: true);
        token.ThrowIfCancellationRequested();
        if(mode == EncryptionTargetMode.ReplaceSource)
        {
            if(items.Any(source => !source.Location.IsLocal && !CanReplace(source)) ||
               !await dialogs.ConfirmReplacementAsync(items, decrypt: true, token))
                return;
        }
        else if(mode != EncryptionTargetMode.SaveAs)
            return;

        if(items.Count > 1 || (item is IDirectoryItem && mode == EncryptionTargetMode.SaveAs))
        {
            await DecryptBatchAsync(items, mode, token);
            return;
        }

        if(mode == EncryptionTargetMode.SaveAs)
        {
            await DecryptCopyAsync(item, token);
            return;
        }

        var result = await RunAsync("Explorer.Decryption", token,
            (progress, ct) => security.DecryptAsync(item, item.FullPath, mode, progress, ct),
            () => refresh.FindFileSecurityContainers(Roots, items, item.FullPath, null));
        if(!result.Success)
            await messages.ShowMessage(LocalizationManager.GetString("Explorer.DecryptionError"), result.ErrorMessage);
    }

    private async Task ValidateSourcesAsync(IReadOnlyList<ISystemItem> items, CancellationToken token)
    {
        foreach(var item in items)
        {
            token.ThrowIfCancellationRequested();
            if(item is not (IFileItem or IDirectoryItem) || string.IsNullOrWhiteSpace(item.FullPath) ||
               (item.Location.IsLocal ? !localFiles.Exists(item.FullPath)
                   : await storage.GetMetadataAsync(item.Location, token) is null))
                throw new FileNotFoundException(LocalizationManager.GetString("Explorer.ItemDoesNotExist"));
        }
        token.ThrowIfCancellationRequested();
    }

    private bool IsContainerFile(string path)
    {
        string extension = localFiles.GetExtension(path);
        return extension.Equals(".cbook", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".cbox", StringComparison.OrdinalIgnoreCase);
    }

    private async Task DecryptBatchAsync(
        IReadOnlyList<ISystemItem> items, EncryptionTargetMode mode, CancellationToken token)
    {
        string? directory = null;
        if(mode == EncryptionTargetMode.SaveAs)
        {
            directory = await dialogs.PickFolderAsync(items[0], token);
            if(string.IsNullOrWhiteSpace(directory))
                return;
        }

        var result = await RunAsync("Explorer.Decryption", token,
            (progress, ct) => directory is null
                ? security.DecryptAsync(items, progress, ct)
                : security.DecryptAsync(items, directory, progress, ct),
            () => refresh.FindFileSecurityContainers(Roots, items, null, directory));
        if(!result.Canceled)
            await dialogs.ShowBatchResultAsync(result, decrypt: true, token);
    }

    private static bool CanReplace(ISystemItem item) =>
        FileExplorerSelectionPolicy.Supports(item, StorageProviderCapabilities.Write | StorageProviderCapabilities.Delete);

    private async Task ExportAsync(ISystemItem item, CancellationToken token)
    {
        // Take ownership inside the callback: the progress window can be cancelled or fail while closing.
        PreparedDecryption? pending = null;
        try
        {
            var prepared = await RunAsync("Explorer.Decryption", token,
                async (progress, ct) => pending = await export.PrepareAsync(item.FullPath, progress, ct));
            var options = dialogs.ChooseExport(prepared, CanReplace(item),
                export.GetAvailableFormats(prepared.OriginalExtension), export.GetDefaultFormat(prepared.OriginalExtension));
            token.ThrowIfCancellationRequested();
            if(options is null)
                return;

            string extension = export.GetOutputExtension(prepared.OriginalExtension, options.OutputFormat);
            string? target;
            if(options.TargetMode == EncryptionTargetMode.ReplaceSource)
            {
                if(!CanReplace(item) ||
                   !await dialogs.ConfirmReplacementAsync([item], decrypt: true, token))
                    return;
                if(options.OutputFormat == DecryptionOutputFormat.PlainText &&
                   !await dialogs.ConfirmPlainTextReplacementAsync(prepared.SourcePath, token))
                    return;

                StorageLocation parent = storage.GetParent(item.Location) ??
                    throw new IOException(LocalizationManager.Format("Security.SourceDirectoryUnknown", prepared.SourcePath));
                string name = item.Location.IsLocal ? localFiles.GetNameWithoutExtension(prepared.SourcePath) : item.Name;
                target = storage.Format(storage.GetChild(parent, name + extension));
            }
            else if(options.TargetMode == EncryptionTargetMode.SaveAs)
                target = await dialogs.PickFileAsync(item, extension, decrypt: true, token);
            else
                return;

            if(string.IsNullOrWhiteSpace(target))
                return;

            await RunAsync("Explorer.SavingDecryptedCopy", token,
                (progress, ct) => export.PublishAsync(prepared, options, target, progress, ct),
                () => refresh.FindFileSecurityContainers(Roots, [item], target, null));
        }
        finally
        {
            if(pending is not null)
                await pending.DisposeAsync();
        }
    }

    private static string InitializeTemporaryRoot(ILocalFileSystemFacade localFiles)
    {
        string root = localFiles.TemporaryPath("CryptoBook", "Decrypt");
        DecryptionExportService.CleanupOrphanedDirectories(root);
        return root;
    }

    // A local file without a container extension must be decrypted before the output extension is known.
    private async Task DecryptCopyAsync(ISystemItem item, CancellationToken token)
    {
        string directory = localFiles.Combine(_temporaryRoot, $"{Environment.ProcessId}-{Guid.NewGuid():N}");
        try
        {
            localFiles.EnsureDirectory(directory);
            var result = await RunAsync("Explorer.Decryption", token,
                (progress, ct) => security.DecryptAsync(item, localFiles.Combine(directory, "payload"),
                    EncryptionTargetMode.SaveAs, progress, ct));
            if(!result.Success || string.IsNullOrWhiteSpace(result.AffectedPath) || !localFiles.FileExists(result.AffectedPath))
            {
                await messages.ShowMessage(LocalizationManager.GetString("Explorer.DecryptionError"),
                    result.ErrorMessage ?? LocalizationManager.GetString("Security.DecryptionResultUnknown"));
                return;
            }

            string? target = await dialogs.PickFileAsync(item, localFiles.GetExtension(result.AffectedPath), decrypt: true, token);
            if(string.IsNullOrWhiteSpace(target))
                return;
            await RunAsync("Explorer.SavingDecryptedCopy", token, async (progress, ct) =>
            {
                await PublishCopyAsync(result.AffectedPath, target, progress, ct);
                return true;
            }, () => refresh.FindFileSecurityContainers(Roots, [item], target, null));
        }
        finally
        {
            localFiles.DeleteDirectoryIfExists(directory);
        }
    }

    private async Task PublishCopyAsync(string source, string target, IProgressReporter progress, CancellationToken token)
    {
        StorageLocation destination = storage.Resolve(target);
        if(destination.IsLocal)
        {
            await localFiles.CopyFileAtomicallyAsync(source, destination.OpaqueId, progress, token);
            return;
        }

        if(await storage.GetMetadataAsync(destination, token) is not null)
            destination = await storage.CreateUniqueLocationAsync(destination, isContainer: false, token);
        var result = await files.MoveAsync(source, storage.Format(destination), progress, token);
        if(!result.Success)
            throw new IOException(result.ErrorMessage);
    }

    private IEnumerable<IContainerSystemItem> Roots => explorer.ExplorerRoots;

    private async Task<T> RunAsync<T>(
        string titleKey, CancellationToken token,
        Func<IProgressReporter, CancellationToken, Task<T>> operation,
        Func<IReadOnlyList<IContainerSystemItem>>? affectedContainers = null)
    {
        token.ThrowIfCancellationRequested();
        CancellationToken dialogToken = default;
        var result = await progressDialog.RunAsync(LocalizationManager.GetString(titleKey), async (progress, cancellation) =>
        {
            dialogToken = cancellation;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, cancellation);
            linked.Token.ThrowIfCancellationRequested();
            if(!IsAvailable)
                throw new OperationCanceledException();
            try
            {
                return await operation(progress, linked.Token);
            }
            finally
            {
                // A cancelled operation can have committed changes. Only closing the explorer stops the refresh.
                if(affectedContainers is not null && !explorer.IsClosed)
                    await RefreshAsync(progress, affectedContainers);
            }
        });
        token.ThrowIfCancellationRequested();
        dialogToken.ThrowIfCancellationRequested();
        return result;
    }

    private async Task RefreshAsync(IProgressReporter progress, Func<IReadOnlyList<IContainerSystemItem>> affectedContainers)
    {
        try
        {
            progress.Report(null, LocalizationManager.GetString("Explorer.RefreshingAfterOperation"));
            await explorer.RefreshAffectedContainersAsync(affectedContainers());
        }
        catch(Exception exception)
        {
            if(!explorer.IsClosed)
                await messages.ShowMessage(LocalizationManager.GetString("Explorer.RefreshError"),
                    LocalizationManager.Format("Explorer.RefreshAfterOperationFailed", Environment.NewLine, exception.Message));
        }
    }
}

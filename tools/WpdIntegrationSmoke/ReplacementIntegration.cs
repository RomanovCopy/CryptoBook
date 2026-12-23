using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Services;

internal static class ReplacementIntegration
{
    internal static async Task RunAsync(StorageFacade storage, WpdStorageProvider provider,
        StorageLocation folder, string localRoot)
    {
        const string name = "Проверка замены.txt";
        string local = Path.Combine(localRoot, name);
        StorageLocation remote = storage.GetChild(folder, name);
        byte[] old = "previous"u8.ToArray(), next = "incoming"u8.ToArray();
        var dialog = new ReplacementDialog();
        var coordinator = new FileOperationCoordinator(new FileManagerService([], storage), dialog, dialog, storage);
        await File.WriteAllBytesAsync(local, old);
        EnsureSuccess(await provider.PushFromLocalAsync(storage.Resolve(local), remote));
        await File.WriteAllBytesAsync(local, next);

        dialog.AfterCopy = cancellation => cancellation.Cancel();
        var canceled = await coordinator.TransferAsync([local], folder.ToString(), FileTransferKind.Move);
        if(!canceled.Canceled || canceled.HasPartialChanges || canceled.Failure is not null)
            throw new IOException("Cancellation did not roll back. " + canceled.Failure?.ErrorMessage);
        await CheckAsync(old, next);
        Console.WriteLine("Cancel after upload, original and move source preserved: OK");

        dialog.AfterCopy = _ => File.WriteAllBytes(local, "modified"u8.ToArray());
        var changed = await coordinator.TransferAsync([local], folder.ToString(), FileTransferKind.Move);
        if(changed.Success || changed.Canceled || changed.HasPartialChanges)
            throw new IOException("Unverified replacement. " + changed.Failure?.ErrorMessage);
        await CheckAsync(old, "modified"u8.ToArray());
        Console.WriteLine("Same-size source change before verification rejected: OK");

        await File.WriteAllBytesAsync(local, next);
        dialog.CancelAfterPublish = true;
        var rollback = await coordinator.TransferAsync([local], folder.ToString(), FileTransferKind.Move);
        if(!rollback.Canceled || rollback.HasPartialChanges || rollback.Failure is not null || dialog.CancelAfterPublish)
            throw new IOException("Rollback after publication failed. " + rollback.Failure?.ErrorMessage);
        await CheckAsync(old, next);
        Console.WriteLine("Cancel after both MTP renames, original restored from backup: OK");

        var copied = await coordinator.TransferAsync([local], folder.ToString(), FileTransferKind.Copy);
        EnsureTransfer(copied);
        await CheckAsync(next, next);
        Console.WriteLine("Verified MTP replacement, no temporary files: OK");

        await File.WriteAllBytesAsync(local, old);
        EnsureTransfer(await coordinator.TransferAsync([local], folder.ToString(), FileTransferKind.Move));
        await CheckAsync(old, null);
        Console.WriteLine("Verified Windows to MTP move with replacement: OK");

        StorageLocation sourceFolder = provider.GetChild(folder, "Source");
        StorageLocation source = provider.GetChild(sourceFolder, name);
        EnsureSuccess(await provider.CreateContainerAsync(sourceFolder));
        await File.WriteAllBytesAsync(local, next);
        EnsureSuccess(await provider.PushFromLocalAsync(storage.Resolve(local), source));
        EnsureTransfer(await coordinator.TransferAsync([source.ToString()], folder.ToString(), FileTransferKind.Move));
        if((await provider.GetChildrenAsync(sourceFolder, includeHidden: true)).Count != 0)
            throw new IOException("Unexpected files left in MTP source folder.");
        EnsureSuccess(await provider.DeleteAsync(sourceFolder));
        await CheckAsync(next, next);
        Console.WriteLine("Verified move with replacement on the same MTP device: OK");

        await File.WriteAllBytesAsync(local, old);
        EnsureTransfer(await coordinator.TransferAsync([remote.ToString()], localRoot, FileTransferKind.Move));
        await CheckAsync(null, next);
        if(Directory.GetDirectories(localRoot).Length != 0)
            throw new IOException("A local staging directory remains.");
        Console.WriteLine("Verified MTP to Windows move with journaled replacement: OK");

        async Task CheckAsync(byte[]? expectedRemote, byte[]? expectedLocal)
        {
            var children = await provider.GetChildrenAsync(folder, includeHidden: true);
            if(children.Count != (expectedRemote is null ? 0 : 1) || children.Any(child => child.Name != name))
                throw new IOException("Unexpected MTP test folder contents.");
            if(expectedRemote is not null)
            {
                await using Stream input = await provider.OpenRawReadAsync(remote);
                using var buffer = new MemoryStream();
                await input.CopyToAsync(buffer);
                if(!buffer.ToArray().SequenceEqual(expectedRemote)) throw new IOException("MTP content mismatch.");
            }
            if(expectedLocal is null ? File.Exists(local) : !File.ReadAllBytes(local).SequenceEqual(expectedLocal))
                throw new IOException("Local content mismatch.");
        }
    }

    private static void EnsureTransfer(FileOperationBatchResult result)
    {
        if(!result.Success || result.CompletedCount != 1)
            throw new IOException("Replacement failed. " + result.Failure?.ErrorMessage);
    }

    private static void EnsureSuccess(FileOperationResult result)
    {
        if(!result.Success) throw new IOException(result.ErrorMessage);
    }

    private sealed class ReplacementDialog: IProgressDialogService, IProgressReporter, IFileConflictResolver
    {
        public Action<CancellationTokenSource>? AfterCopy { get; set; }
        public bool CancelAfterPublish { get; set; }
        private CancellationTokenSource? active;

        public Task<FileConflictDecision> ResolveAsync(string sourcePath, string destinationPath, bool isDirectory,
            CancellationToken cancellationToken) => Task.FromResult(new FileConflictDecision(FileConflictAction.Replace));

        public async Task<T> RunAsync<T>(string operationName, Func<IProgressReporter, CancellationToken, Task<T>> operation)
        {
            using var cancellation = new CancellationTokenSource();
            active = cancellation;
            try { return await operation(this, cancellation.Token); }
            finally { active = null; }
        }

        public void Report(double? value, string? currentInfo = null)
        {
            if(CancelAfterPublish && currentInfo == LocalizationManager.GetString("Explorer.VerifyingReplacement"))
            {
                CancelAfterPublish = false;
                active!.Cancel();
            }
            if(value != 1 || AfterCopy is not { } callback) return;
            AfterCopy = null;
            callback(active!);
        }
    }
}

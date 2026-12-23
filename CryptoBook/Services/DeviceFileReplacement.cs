using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;

using System.IO;
using System.Security.Cryptography;

using TransferPlan = CryptoBook.Services.FileOperationCoordinator.TransferPlan;

namespace CryptoBook.Services;

/// <summary>One replacement in a mixed batch. A move keeps its source until publication is committed.</summary>
internal sealed class DeviceFileReplacement(IStorageFacade storage, IFileManagerService fileManager)
{
    private const StorageProviderCapabilities Read = StorageProviderCapabilities.Read | StorageProviderCapabilities.RawStreams;
    private const StorageProviderCapabilities RemoteWrite = Read | StorageProviderCapabilities.Write |
        StorageProviderCapabilities.Rename | StorageProviderCapabilities.RenameWithoutOverwrite | StorageProviderCapabilities.Delete;

    private readonly List<string> recoveryErrors = [];
    private bool committed;

    internal static bool CanReplace(StorageItemMetadata? source, StorageItemMetadata target, FileTransferKind operation) =>
        source is { IsContainer: false } && !target.IsContainer && !target.IsReadOnly &&
        source.Capabilities.HasFlag(Read) &&
        (operation != FileTransferKind.Move || source.Capabilities.HasFlag(StorageProviderCapabilities.Delete)) &&
        (target.Location.IsLocal || target.Capabilities.HasFlag(RemoteWrite));

    internal async Task<FileOperationBatchResult> RunAsync(TransferPlan plan, FileTransferKind operation,
        IProgressReporter progress, CancellationToken token)
    {
        try
        {
            StorageLocation from = storage.Resolve(plan.SourcePath);
            StorageItemMetadata source = await storage.GetMetadataAsync(from, token) ?? throw VerificationFailed();
            StorageItemMetadata target = plan.ReplacementTarget!;
            if(!CanReplace(source, target, operation) || !storage.AreEquivalent(target.Location, storage.Resolve(plan.DestinationPath)))
                throw new IOException(LocalizationManager.GetString("Explorer.UnsafeReplacement"));

            if(target.Location.IsLocal)
                await PublishLocalAsync(source, target, plan.DestinationIdentity!, progress, token);
            else
                await PublishRemoteAsync(source, target, operation, progress, token);

            // A failed device delete may have actually succeeded. Never undo a committed copy here.
            if(operation == FileTransferKind.Move)
            {
                token.ThrowIfCancellationRequested();
                if(!SameFile(source, await storage.GetMetadataAsync(from, token)))
                    throw VerificationFailed();
                token.ThrowIfCancellationRequested();
                EnsureSuccess(await storage.GetProvider(from).DeleteAsync(from, token));
            }
            return new([FileOperationResult.Ok(plan.DestinationPath)], 1, 0, false, true);
        }
        catch(Exception error)
        {
            bool canceled = error is OperationCanceledException;
            bool partial = committed || recoveryErrors.Count != 0;
            if(!canceled) recoveryErrors.Insert(0, error.Message);
            if(committed) recoveryErrors.Insert(0, LocalizationManager.GetString("Explorer.ReplacementCommitted"));
            return new(recoveryErrors.Count == 0 ? [] : [FileOperationResult.Fail(string.Join(Environment.NewLine, recoveryErrors))],
                0, 0, canceled, partial);
        }
    }

    private async Task PublishLocalAsync(StorageItemMetadata source, StorageItemMetadata target,
        string identity, IProgressReporter progress, CancellationToken token)
    {
        string destination = target.Location.OpaqueId;
        using var journal = LocalOperationJournal.Create(Path.GetDirectoryName(destination)!);
        try
        {
            string stage = journal.Allocate(destination);
            await StageAsync(source, storage.Resolve(stage), progress, token);
            await CheckTargetAsync(target, token);
            token.ThrowIfCancellationRequested();
            journal.Move(destination, journal.Allocate(destination), identity);
            journal.Move(stage, destination);
            token.ThrowIfCancellationRequested();
            journal.Complete();
            committed = true;
        }
        catch
        {
            committed = journal.IsCommitted;
            if(!committed && journal.Rollback() is { } error) recoveryErrors.Add(error);
            throw;
        }
    }

    private async Task PublishRemoteAsync(StorageItemMetadata source, StorageItemMetadata target,
        FileTransferKind operation, IProgressReporter progress, CancellationToken token)
    {
        StorageLocation destination = target.Location;
        IStorageProvider provider = storage.GetProvider(destination);
        StorageLocation parent = storage.GetParent(destination) ?? throw VerificationFailed();
        string prefix = "CryptoBook-" + Guid.NewGuid().ToString("N");
        string stageName = prefix + ".tmp", backupName = prefix + ".bak";
        StorageLocation stage = storage.GetChild(parent, stageName);
        StorageLocation backup = storage.GetChild(parent, backupName);
        if(await storage.GetMetadataAsync(stage, token) is not null || await storage.GetMetadataAsync(backup, token) is not null)
            throw TargetChanged();

        progress.Report(null, LocalizationManager.GetString("Explorer.VerifyingTransfer"));
        byte[] original = await TransferEngine.ReadFileHashAsync(storage, target, token) ?? throw VerificationFailed();
        bool backupAttempted = false;
        byte[]? publishing = null;
        try
        {
            byte[] replacement = await StageAsync(source, stage, progress, token);
            await CheckTargetAsync(target, token);
            token.ThrowIfCancellationRequested();
            // Record the attempt first. A driver can lose the acknowledgement after a successful rename.
            backupAttempted = true;
            EnsureSuccess(await provider.RenameAsync(destination, backupName, token));
            token.ThrowIfCancellationRequested();
            if(await storage.GetMetadataAsync(destination, token) is not null ||
                await storage.GetMetadataAsync(backup, token) is not { IsContainer: false } saved || saved.Size != target.Size)
                throw TargetChanged();
            // ADB and MTP may expose the very same file through different locators.
            if(operation == FileTransferKind.Move && !source.Location.IsLocal &&
                source.Location.ProviderId != destination.ProviderId &&
                !SameFile(source, await storage.GetMetadataAsync(source.Location, token)))
                throw VerificationFailed();
            publishing = replacement;
            EnsureSuccess(await provider.RenameAsync(stage, target.Name, token));
            progress.Report(null, LocalizationManager.GetString("Explorer.VerifyingReplacement"));
            token.ThrowIfCancellationRequested();
            await VerifyAsync(destination, source.Size, replacement, token);
            await VerifyAsync(backup, target.Size, original, token);
            if(operation == FileTransferKind.Move)
                await VerifyAsync(source.Location, source.Size, replacement, token);
            token.ThrowIfCancellationRequested();
            committed = true;
            EnsureSuccess(await provider.DeleteAsync(backup, CancellationToken.None));
        }
        catch
        {
            if(committed)
            {
                recoveryErrors.Add(LocalizationManager.Format("Explorer.TransferCleanup", storage.FormatDisplayPath(backup)));
                throw;
            }
            if(backupAttempted)
                await RestoreRemoteAsync(target, original, backup, stage, stageName, publishing, source.Size);
            try
            {
                if(await storage.GetMetadataAsync(stage) is { IsContainer: false })
                    EnsureSuccess(await provider.DeleteAsync(stage, CancellationToken.None));
            }
            catch(Exception cleanupError)
            {
                recoveryErrors.Add(LocalizationManager.Format("Explorer.TransferCleanup", storage.FormatDisplayPath(stage)) +
                    Environment.NewLine + cleanupError.Message);
            }
            throw;
        }
    }

    private async Task RestoreRemoteAsync(StorageItemMetadata target, byte[] original, StorageLocation backup,
        StorageLocation stage, string stageName, byte[]? publishing, long size)
    {
        StorageLocation destination = target.Location;
        IStorageProvider provider = storage.GetProvider(destination);
        try
        {
            // The token may already be canceled. Infer the rename outcome from the files, not its return value.
            if(await storage.GetMetadataAsync(backup) is { IsContainer: false })
            {
                if(await storage.GetMetadataAsync(destination) is not null)
                {
                    if(publishing is null || await storage.GetMetadataAsync(stage) is not null)
                        throw TargetChanged();
                    // Never move aside a different writer's file to make room for the original.
                    await VerifyAsync(destination, size, publishing, CancellationToken.None);
                    EnsureSuccess(await provider.RenameAsync(destination, stageName, CancellationToken.None));
                }
                EnsureSuccess(await provider.RenameAsync(backup, target.Name, CancellationToken.None));
            }
            await VerifyAsync(destination, target.Size, original, CancellationToken.None);
        }
        catch(Exception recoveryError)
        {
            recoveryErrors.Add(LocalizationManager.Format("Explorer.DeviceRecovery",
                storage.FormatDisplayPath(destination), storage.FormatDisplayPath(backup)) +
                Environment.NewLine + recoveryError.Message);
        }
    }

    private async Task<byte[]> StageAsync(StorageItemMetadata source, StorageLocation stage,
        IProgressReporter progress, CancellationToken token)
    {
        EnsureSuccess(await fileManager.CopyAsync(storage.Format(source.Location), storage.Format(stage), progress, token));
        token.ThrowIfCancellationRequested();
        progress.Report(null, LocalizationManager.GetString("Explorer.VerifyingTransfer"));
        byte[] hash = await TransferEngine.ReadFileHashAsync(storage, source, token) ?? throw VerificationFailed();
        await VerifyAsync(stage, source.Size, hash, token);
        return hash;
    }

    private async Task VerifyAsync(StorageLocation location, long size, byte[] expected, CancellationToken token)
    {
        if(await storage.GetMetadataAsync(location, token) is not { IsContainer: false } file ||
            file.Size != size || await TransferEngine.ReadFileHashAsync(storage, file, token) is not { } actual ||
            !CryptographicOperations.FixedTimeEquals(actual, expected))
            throw VerificationFailed();
    }

    private async Task CheckTargetAsync(StorageItemMetadata target, CancellationToken token)
    {
        if(!SameFile(target, await storage.GetMetadataAsync(target.Location, token)))
            throw TargetChanged();
    }

    private static bool SameFile(StorageItemMetadata expected, StorageItemMetadata? actual) =>
        actual is { IsContainer: false } && actual.Name == expected.Name && actual.IsReadOnly == expected.IsReadOnly &&
        actual.Size == expected.Size && actual.LastWriteTimeUtc == expected.LastWriteTimeUtc;

    private static void EnsureSuccess(FileOperationResult result)
    {
        if(!result.Success) throw new IOException(result.ErrorMessage);
    }

    private static IOException VerificationFailed() => new(LocalizationManager.GetString("Explorer.TransferVerificationFailed"));
    private static IOException TargetChanged() => new(LocalizationManager.GetString("Explorer.TransferTargetChanged"));
}

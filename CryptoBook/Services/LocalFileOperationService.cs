using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;

using System.IO;
using System.Security.Cryptography;

using TransferPlanSet = CryptoBook.Services.FileOperationCoordinator.TransferPlanSet;

namespace CryptoBook.Services;

/// <summary>Owns native local paths; the coordinator only routes provider locations.</summary>
internal sealed class LocalFileOperationService(IFileManagerService fileManager, IStorageFacade storage,
    IRecycleBinService recycleBin, IMessageService? messageService)
{
    private readonly IFileManagerService _fileManager = fileManager;
    private readonly IStorageFacade _storage = storage;
    internal Task<bool> HasRecoveryAsync(string directory, CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        StorageLocation location = _storage.Resolve(directory);
        return location.IsLocal && LocalOperationJournal.HasRecovery(location.OpaqueId);
    }, token);
    public Task<FileOperationBatchResult> RestoreAsync(string directory,
        CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        StorageLocation location = _storage.Resolve(directory);
        if(!location.IsLocal) throw new NotSupportedException();
        var restored = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<string> errors = LocalOperationJournal.Recover(location.OpaqueId, restored);
        return new FileOperationBatchResult(errors.Select(e => FileOperationResult.Fail(e)).ToArray(),
            0, 0, false, errors.Count > 0) { RestoredPaths = restored };
    }, cancellationToken);

    internal async Task<FileOperationBatchResult> TransferAsync(TransferPlanSet plans,
        FileTransferKind operation, long[] sizes, long totalBytes, IProgressReporter progress,
        CancellationToken token)
    {
        string firstTarget = _storage.Resolve(plans.Items[0].DestinationPath).OpaqueId;
        using var journal = LocalOperationJournal.Create(Path.GetDirectoryName(firstTarget)!);
        var results = new List<FileOperationResult>();
        Dictionary<string, string>? moved = operation == FileTransferKind.Move ? new(StringComparer.OrdinalIgnoreCase) : null;
        string? cleanupWarning = null;
        long completedBytes = 0;
        try
        {
            for(int index = 0; index < plans.Items.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var plan = plans.Items[index];
                string source = _storage.Resolve(plan.SourcePath).OpaqueId;
                string destination = _storage.Resolve(plan.DestinationPath).OpaqueId;
                string stage = journal.Allocate(destination);
                string readSource = source;
                if(operation == FileTransferKind.Move)
                {
                    readSource = journal.Allocate(source);
                    journal.Move(source, readSource);
                }
                if(operation == FileTransferKind.Move && LocalOperationJournal.Identity(readSource)[..8] ==
                    LocalOperationJournal.Identity(Path.GetDirectoryName(stage)!)[..8])
                    journal.Move(readSource, stage);
                else
                {
                    var itemProgress = new FileOperationCoordinator.AggregateProgressReporter(progress, completedBytes,
                        sizes[index], totalBytes, plan.SourcePath);
                    FileOperationResult copied = await _fileManager.CopyAsync(readSource, stage, itemProgress, token);
                    if(!copied.Success) throw new IOException(copied.ErrorMessage);
                    if(operation == FileTransferKind.Move)
                        await VerifyCopyAsync(readSource, stage, token);
                }
                token.ThrowIfCancellationRequested();
                if(plan.ReplaceExisting && Path.Exists(destination))
                    journal.Move(destination, journal.Allocate(destination), plan.DestinationIdentity);
                journal.Move(stage, destination); // No overwrite even if a new target appeared.
                results.Add(FileOperationResult.Ok(destination));
                moved?[source] = destination;
                completedBytes += sizes[index];
                progress.Report(FileOperationCoordinator.CalculateOverall(completedBytes, totalBytes, index + 1, plans.Items.Count),
                    plan.SourcePath);
            }
            token.ThrowIfCancellationRequested();
            journal.Complete();
        }
        catch(Exception e) when(journal.IsCommitted)
        {
            cleanupWarning = e.Message;
        }
        catch(Exception e)
        {
            string? recoveryError = journal.Rollback();
            var failures = new List<FileOperationResult>();
            if(e is not OperationCanceledException || recoveryError is not null)
                failures.Add(FileOperationResult.Fail(string.Join(Environment.NewLine,
                    new[] { e is OperationCanceledException ? null : e.Message, recoveryError }
                    .Where(s => !string.IsNullOrEmpty(s)))));
            return new(failures, 0, plans.SkippedCount,
                e is OperationCanceledException, recoveryError is not null);
        }
        return new(results, results.Count, plans.SkippedCount, false, results.Count > 0)
        {
            LocalMoves = moved,
            CleanupWarning = cleanupWarning
        };
    }

    internal async Task<FileOperationBatchResult> DeleteAsync(string[] sources, IProgressReporter progress,
        CancellationToken token, Func<IReadOnlyList<string>, CancellationToken, Task>? prepareDeletionAsync = null)
    {
        FileOperationBatchResult? recycled = null;
        try
        {
            IReadOnlyList<string> paths = sources.Select(path => _storage.Resolve(path).OpaqueId).ToArray();
            RecycleBinDeletionPlan plan = await recycleBin.PlanDeletionAsync(paths, token);
            string message = plan.Fits
                ? LocalizationManager.GetString("Explorer.RecoverableDeleteWarning")
                : LocalizationManager.Format("Explorer.PermanentDeleteWholeSelectionWarning", paths.Count,
                    string.Join(Environment.NewLine, plan.Volumes.Select(volume => volume.AvailableBytes is long available
                        ? LocalizationManager.Format("Explorer.RecycleSpaceLine", volume.VolumePath,
                            volume.RequiredBytes / 1048576.0, available / 1048576.0)
                        : LocalizationManager.Format("Explorer.RecycleSpaceUnknown", volume.VolumePath))));
            if(!await ConfirmDeletionAsync(paths, message, permanent: !plan.Fits, token))
                return new([], 0, 0, true, false);
            token.ThrowIfCancellationRequested();
            if(prepareDeletionAsync is not null) await prepareDeletionAsync(paths, token);
            token.ThrowIfCancellationRequested();
            if(plan.Fits)
            {
                progress.Report(null, LocalizationManager.GetString("Explorer.Deleting"));
                FileOperationBatchResult result = await recycleBin.RecycleBatchAsync(paths, progress, token);
                if(result.Canceled || result.RecycleFallbackPaths.Count == 0 || messageService is null)
                    return result;

                recycled = result;
                paths = result.RecycleFallbackPaths;
                message = LocalizationManager.Format("Explorer.PermanentDeleteRemainingWarning", paths.Count, result.CompletedCount);
                if(!await ConfirmDeletionAsync(paths, message, permanent: true, token))
                    return CombineDeletionResults(recycled, new([], 0, 0, true, false));
            }

            token.ThrowIfCancellationRequested();
            progress.Report(null, LocalizationManager.GetString("Explorer.DeletingPermanently"));
            return CombineDeletionResults(recycled, await recycleBin.DeletePermanentlyAsync(paths, progress, token));
        }
        catch(OperationCanceledException) { return CombineDeletionResults(recycled, new([], 0, 0, true, false)); }
        catch(Exception e)
        {
            return CombineDeletionResults(recycled, new([FileOperationResult.Fail(e.Message)], 0, 0, false, false));
        }
    }

    private async Task<bool> ConfirmDeletionAsync(IReadOnlyList<string> paths, string message, bool permanent, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(messageService is null) return !permanent;
        if(paths.Count == 1)
            message += Environment.NewLine + Environment.NewLine + paths[0];
        Guid id = await messageService.ShowMessage(LocalizationManager.GetString(
            permanent ? "Explorer.PermanentDeleteTitle" : "Common.Delete"), message, true);
        token.ThrowIfCancellationRequested();
        return messageService.ShowConfirmation(id);
    }

    private static FileOperationBatchResult CombineDeletionResults(FileOperationBatchResult? recycled, FileOperationBatchResult result) =>
        recycled is null ? result : new(
            recycled.Results.Where(item => item.Success).Concat(result.Results).ToArray(),
            recycled.CompletedCount + result.CompletedCount, recycled.SkippedCount + result.SkippedCount,
            result.Canceled, recycled.HasPartialChanges || result.HasPartialChanges)
        { PermanentlyDeletedCount = result.PermanentlyDeletedCount };

    internal static async Task VerifyCopyAsync(string source, string destination, CancellationToken token)
    {
        if((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new IOException(LocalizationManager.GetString("Explorer.TransferVerificationFailed"));
        if(Directory.Exists(source))
        {
            string[] children = Directory.GetFileSystemEntries(source);
            if(children.Length != Directory.GetFileSystemEntries(destination).Length)
                throw new IOException(LocalizationManager.GetString("Explorer.TransferVerificationFailed"));
            foreach(string child in children)
            {
                token.ThrowIfCancellationRequested();
                await VerifyCopyAsync(child, Path.Combine(destination, Path.GetFileName(child)), token);
            }
            return;
        }
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] sourceHash = await SHA256.HashDataAsync(input, token);
        byte[] targetHash = await SHA256.HashDataAsync(output, token);
        if(input.Length != output.Length || !CryptographicOperations.FixedTimeEquals(sourceHash, targetHash))
            throw new IOException(LocalizationManager.GetString("Explorer.TransferVerificationFailed"));
    }

}

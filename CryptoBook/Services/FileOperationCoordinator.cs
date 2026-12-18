using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;

namespace CryptoBook.Services
{
    public sealed class FileOperationCoordinator: IFileOperationCoordinator
    {
        private readonly IFileManagerService _fileManager;
        private readonly IProgressDialogService _progressDialog;
        private readonly IFileConflictResolver _conflictResolver;
        private readonly IStorageFacade _storage;
        private readonly LocalFileOperationService _localOperations;

        public FileOperationCoordinator(
            IFileManagerService fileManager,
            IProgressDialogService progressDialog,
            IFileConflictResolver conflictResolver,
            IStorageFacade? storageFacade = null,
            IRecycleBinService? recycleBin = null,
            IMessageService? messageService = null)
        {
            _fileManager = fileManager ?? throw new ArgumentNullException(nameof(fileManager));
            _progressDialog = progressDialog ?? throw new ArgumentNullException(nameof(progressDialog));
            _conflictResolver = conflictResolver ?? throw new ArgumentNullException(nameof(conflictResolver));
            _storage = storageFacade ?? new StorageFacade([new LocalStorageProvider()]);
            _localOperations = new LocalFileOperationService(_fileManager, _storage,
                recycleBin ?? new WindowsRecycleBinService(), messageService);
        }

        public async Task<FileOperationBatchResult> TransferAsync(
            IEnumerable<string> sourcePaths,
            string destinationDirectory,
            FileTransferKind operation,
            CancellationToken cancellationToken = default,
            Func<Task>? synchronizeViewAsync = null)
        {
            ArgumentNullException.ThrowIfNull(sourcePaths);
            if(string.IsNullOrWhiteSpace(destinationDirectory))
                throw new ArgumentException("Destination directory is empty.", nameof(destinationDirectory));

            string[] sources = NormalizeTopLevelSources(sourcePaths);
            if(sources.Length == 0)
                return EmptyResult();

            using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var plans = await CreateTransferPlansAsync(
                sources,
                destinationDirectory,
                operation,
                linkedCancellation.Token);
            if(plans.Canceled)
                return new FileOperationBatchResult([], 0, plans.SkippedCount, true, false);
            if(plans.Error is not null)
                return new([FileOperationResult.Fail(plans.Error)], 0, plans.SkippedCount, false, false);
            if(plans.Items.Count == 0)
                return new FileOperationBatchResult([], 0, plans.SkippedCount, false, false);

            string operationName = LocalizationManager.GetString(
                operation == FileTransferKind.Copy
                    ? "Explorer.Copying"
                    : "Explorer.Moving");
            var results = new List<FileOperationResult>(plans.Items.Count);
            int completed = 0;

            try
            {
                return await _progressDialog.RunAsync(
                    operationName,
                    async (progress, dialogToken) =>
                    {
                        try
                        {
                            using var operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                                linkedCancellation.Token,
                                dialogToken);
                            CancellationToken token = operationCancellation.Token;
                            progress.Report(
                                null,
                                LocalizationManager.GetString("Explorer.CalculatingSize"));
                            long[] itemSizes = await Task.WhenAll(plans.Items
                                .Select(item => _storage.GetTotalSizeAsync(
                                    _storage.Resolve(item.SourcePath),
                                    token)));
                            long totalBytes = itemSizes.Sum();
                            long completedBytes = 0;

                            if(plans.Items.All(p => _storage.Resolve(p.SourcePath).IsLocal &&
                                _storage.Resolve(p.DestinationPath).IsLocal))
                                return await Task.Run(() => _localOperations.TransferAsync(plans, operation, itemSizes, totalBytes, progress, token), token);

                            for(int index = 0; index < plans.Items.Count; index++)
                            {
                                TransferPlan plan = plans.Items[index];
                                long itemSize = itemSizes[index];
                                token.ThrowIfCancellationRequested();
                                var itemProgress = new AggregateProgressReporter(
                                    progress,
                                    completedBytes,
                                    itemSize,
                                    totalBytes,
                                    _storage.FormatDisplayPath(_storage.Resolve(plan.SourcePath)));
                                StorageLocation source = _storage.Resolve(plan.SourcePath);
                                StorageLocation destination = _storage.Resolve(plan.DestinationPath);
                                if(plan.ReplaceExisting)
                                {
                                    // A mixed batch commits per item. Keep local pairs on the journaled path.
                                    FileOperationBatchResult item = await Task.Run(() =>
                                        source.IsLocal && destination.IsLocal
                                            ? _localOperations.TransferAsync(new([plan], 0, false), operation,
                                                [itemSize], itemSize, itemProgress, token)
                                            : new DeviceFileReplacement(_storage, _fileManager).RunAsync(
                                                plan, operation, itemProgress, token), token);
                                    results.AddRange(item.Results);
                                    if(!item.Success)
                                        return new(results, completed, plans.SkippedCount, item.Canceled,
                                            completed > 0 || item.HasPartialChanges);
                                }
                                else
                                {
                                    // A prior item or another writer may have taken a planned free name.
                                    if(await _storage.GetMetadataAsync(destination, token) is not null)
                                    {
                                        results.Add(FileOperationResult.Fail(LocalizationManager.GetString("Explorer.TransferTargetChanged")));
                                        break;
                                    }
                                    FileOperationResult result = operation == FileTransferKind.Copy
                                        ? await _fileManager.CopyAsync(plan.SourcePath, plan.DestinationPath, itemProgress, token)
                                        : await _fileManager.MoveAsync(plan.SourcePath, plan.DestinationPath, itemProgress, token);
                                    results.Add(result);
                                    if(!result.Success)
                                        break;
                                }

                                completed++;
                                completedBytes += itemSize;
                                progress.Report(
                                    CalculateOverall(completedBytes, totalBytes, completed, plans.Items.Count),
                                    _storage.FormatDisplayPath(_storage.Resolve(plan.SourcePath)));
                            }

                            return new FileOperationBatchResult(
                                results,
                                completed,
                                plans.SkippedCount,
                                false,
                                completed > 0);
                        }
                        finally
                        {
                            try { await SynchronizeViewAsync(progress, synchronizeViewAsync); }
                            catch(Exception) when(results.Any(result => !result.Success))
                            {
                                // A disconnected device can also fail refresh. Preserve the recovery instructions.
                            }
                        }
                    });
            }
            catch(OperationCanceledException)
            {
                return new FileOperationBatchResult(
                    results,
                    completed,
                    plans.SkippedCount,
                    true,
                    completed > 0);
            }
        }

        public async Task<FileOperationBatchResult> DeleteAsync(
            IEnumerable<string> sourcePaths,
            CancellationToken cancellationToken = default,
            Func<Task>? synchronizeViewAsync = null,
            Func<FileOperationBatchResult, Task>? synchronizeResultAsync = null,
            Func<IReadOnlyList<string>, CancellationToken, Task>? prepareLocalDeletionAsync = null)
        {
            ArgumentNullException.ThrowIfNull(sourcePaths);
            string[] sources = NormalizeTopLevelSources(sourcePaths);
            if(sources.Length == 0)
                return EmptyResult();

            using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var results = new List<FileOperationResult>();
            int completed = 0;
            int permanentlyDeleted = 0;
            FileOperationBatchResult? operationResult = null;

            try
            {
                return await _progressDialog.RunAsync(
                    LocalizationManager.GetString("Explorer.Deleting"),
                    async (progress, dialogToken) =>
                    {
                        try
                        {
                            using var operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                                linkedCancellation.Token,
                                dialogToken);
                            CancellationToken token = operationCancellation.Token;
                            progress.Report(
                                null,
                                LocalizationManager.GetString("Explorer.CalculatingSize"));
                            if(sources.All(p => _storage.Resolve(p).IsLocal))
                                return operationResult = await _localOperations.DeleteAsync(sources, progress, token, prepareLocalDeletionAsync);
                            string[] localSources = sources.Where(p => _storage.Resolve(p).IsLocal).ToArray();
                            if(localSources.Length > 0)
                            {
                                FileOperationBatchResult local = await _localOperations.DeleteAsync(localSources, progress, token, prepareLocalDeletionAsync);
                                if(!local.Success) return operationResult = local;
                                results.AddRange(local.Results);
                                completed += local.CompletedCount;
                                permanentlyDeleted += local.PermanentlyDeletedCount;
                            }
                            IReadOnlyList<StorageDeletionEntry> entries =
                                await BuildDeletionPlanAsync(sources.Where(p => !_storage.Resolve(p).IsLocal), token);
                            long totalBytes = entries.Sum(entry => entry.Size);
                            long completedBytes = 0;

                            // Удаление намеренно не транзакционно: отмена сохраняет уже удалённые элементы.
                            foreach(StorageDeletionEntry entry in entries)
                            {
                                token.ThrowIfCancellationRequested();
                                string path = _storage.Format(entry.Location);
                                FileOperationResult result = await _fileManager.DeleteAsync(path, token);
                                results.Add(result);
                                if(!result.Success)
                                    break;

                                completed++;
                                permanentlyDeleted++;
                                completedBytes += entry.Size;
                                progress.Report(
                                    CalculateOverall(completedBytes, totalBytes, completed, entries.Count),
                                    _storage.FormatDisplayPath(entry.Location));
                            }

                            return operationResult = new FileOperationBatchResult(
                                results,
                                completed,
                                0,
                                false,
                                completed > 0) { PermanentlyDeletedCount = permanentlyDeleted };
                        }
                        catch(Exception exception)
                        {
                            operationResult = new(
                                exception is OperationCanceledException ? results : results.Append(FileOperationResult.Fail(exception.Message)).ToArray(),
                                completed, 0, exception is OperationCanceledException, completed > 0)
                            { PermanentlyDeletedCount = permanentlyDeleted };
                            throw;
                        }
                        finally
                        {
                            await SynchronizeViewAsync(progress, synchronizeViewAsync);
                            if(synchronizeResultAsync is not null && operationResult is not null)
                            {
                                progress.Report(null, LocalizationManager.GetString("Explorer.RefreshingAfterOperation"));
                                await synchronizeResultAsync(operationResult);
                            }
                        }
                    });
            }
            catch(OperationCanceledException)
            {
                return new FileOperationBatchResult(operationResult?.Results ?? results,
                    operationResult?.CompletedCount ?? completed, 0, true,
                    operationResult?.HasPartialChanges ?? completed > 0)
                { PermanentlyDeletedCount = operationResult?.PermanentlyDeletedCount ?? permanentlyDeleted };
            }
            catch(Exception exception)
            {
                IReadOnlyList<FileOperationResult> failures = operationResult?.Results ?? results;
                if(!failures.Any(result => !result.Success && result.ErrorMessage == exception.Message))
                    failures = failures.Append(FileOperationResult.Fail(exception.Message)).ToArray();
                return new FileOperationBatchResult(failures,
                    operationResult?.CompletedCount ?? completed, 0, false,
                    operationResult?.HasPartialChanges ?? completed > 0)
                { PermanentlyDeletedCount = operationResult?.PermanentlyDeletedCount ?? permanentlyDeleted };
            }
        }

        private static async Task SynchronizeViewAsync(
            IProgressReporter progress,
            Func<Task>? synchronizeViewAsync)
        {
            if(synchronizeViewAsync is null)
                return;

            progress.Report(
                null,
                LocalizationManager.GetString("Explorer.RefreshingAfterOperation"));
            await synchronizeViewAsync();
        }

        public Task<FileOperationBatchResult> RestoreAsync(string directory,
            CancellationToken cancellationToken = default) => _localOperations.RestoreAsync(directory, cancellationToken);
        public Task<bool> HasRecoveryAsync(string directory, CancellationToken cancellationToken = default) =>
            _localOperations.HasRecoveryAsync(directory, cancellationToken);

        private async Task<TransferPlanSet> CreateTransferPlansAsync(
            IReadOnlyList<string> sources,
            string destinationDirectory,
            FileTransferKind operation,
            CancellationToken token)
        {
            var plans = new List<TransferPlan>(sources.Count);
            FileConflictDecision? applyToAll = null;
            int skipped = 0;

            foreach(string source in sources)
            {
                token.ThrowIfCancellationRequested();
                StorageLocation sourceLocation = _storage.Resolve(source);
                StorageLocation destinationContainer = _storage.Resolve(destinationDirectory);
                StorageItemMetadata? metadata = await _storage.GetMetadataAsync(
                    sourceLocation,
                    token);
                bool isDirectory = metadata?.IsContainer == true;
                ValidateDestination(sourceLocation, destinationContainer, isDirectory);

                string itemName = metadata?.Name ?? source;
                StorageLocation destinationLocation = _storage.GetChild(
                    destinationContainer,
                    itemName);
                if(_storage.AreEquivalent(sourceLocation, destinationLocation))
                {
                    if(operation == FileTransferKind.Move)
                    {
                        skipped++;
                        continue;
                    }

                    destinationLocation = await _storage.CreateUniqueLocationAsync(
                        destinationLocation,
                        isDirectory,
                        token);
                }

                StorageItemMetadata? replacementTarget = null;
                string? destinationIdentity = null;
                if(await _storage.GetMetadataAsync(destinationLocation, token) is { } existing &&
                   !_storage.AreEquivalent(sourceLocation, destinationLocation))
                {
                    if(destinationLocation.IsLocal)
                        destinationIdentity = LocalOperationJournal.Identity(destinationLocation.OpaqueId);
                    string destination = _storage.Format(destinationLocation);
                    bool archive = ArchiveStorageProvider.IsArchive(sourceLocation) || ArchiveStorageProvider.IsArchive(destinationLocation);
                    bool canReplace = !archive && (sourceLocation.IsLocal && destinationLocation.IsLocal ||
                        DeviceFileReplacement.CanReplace(metadata, existing, operation));
                    FileConflictDecision? automatic = !canReplace && applyToAll?.Action == FileConflictAction.Replace
                        ? null : applyToAll;
                    FileConflictDecision decision = automatic ?? await _conflictResolver.ResolveAsync(
                        source,
                        destination,
                        existing.IsContainer,
                        canReplace,
                        token);
                    if(decision.ApplyToAll)
                        applyToAll = decision;

                    switch(decision.Action)
                    {
                        case FileConflictAction.Cancel:
                            return new TransferPlanSet(plans, skipped, true);
                        case FileConflictAction.Skip:
                            skipped++;
                            continue;
                        case FileConflictAction.KeepBoth:
                            destinationLocation = await _storage.CreateUniqueLocationAsync(
                                destinationLocation,
                                isDirectory,
                                token);
                            break;
                        case FileConflictAction.Replace:
                            if(!canReplace)
                                return new(plans, skipped, false, archive ? ArchivePathPolicy.Text("OutputExists")
                                    : LocalizationManager.GetString("Explorer.UnsafeReplacement"));
                            replacementTarget = existing;
                            break;
                    }
                }

                plans.Add(new TransferPlan(
                    source,
                    _storage.Format(destinationLocation),
                    replacementTarget,
                    destinationIdentity));
            }

            return new TransferPlanSet(plans, skipped, false);
        }

        internal static void ValidateDestination(
            string sourcePath,
            string destinationDirectory,
            bool sourceIsDirectory)
        {
            var storage = new StorageFacade([new LocalStorageProvider()]);
            StorageLocation source = storage.Resolve(sourcePath);
            StorageLocation destination = storage.Resolve(destinationDirectory);
            ValidateDestination(storage, source, destination, sourceIsDirectory);
        }

        private void ValidateDestination(
            StorageLocation source,
            StorageLocation destination,
            bool sourceIsDirectory) =>
            ValidateDestination(_storage, source, destination, sourceIsDirectory);

        private static void ValidateDestination(
            IStorageFacade storage,
            StorageLocation source,
            StorageLocation destination,
            bool sourceIsDirectory)
        {
            if(sourceIsDirectory &&
               (storage.AreEquivalent(source, destination) ||
                storage.IsDescendant(source, destination)))
            {
                throw new InvalidOperationException(
                    LocalizationManager.GetString("Explorer.DropIntoSelfError"));
            }
        }

        private async Task<IReadOnlyList<StorageDeletionEntry>> BuildDeletionPlanAsync(
            IEnumerable<string> sourcePaths,
            CancellationToken token)
        {
            var entries = new List<StorageDeletionEntry>();
            foreach(string sourcePath in sourcePaths)
            {
                token.ThrowIfCancellationRequested();
                entries.AddRange(await _storage.BuildDeletionPlanAsync(
                    _storage.Resolve(sourcePath),
                    token));
            }
            return entries;
        }

        internal string[] NormalizeTopLevelSources(IEnumerable<string> sourcePaths)
        {
            string Key(StorageLocation location) => location.ProviderId + "\0" +
                _storage.GetProvider(location).GetComparisonKey(location);
            var selected = new Dictionary<string, (string Path, StorageLocation Location)>(
                StringComparer.Ordinal);
            foreach(string path in sourcePaths.Where(path => !string.IsNullOrWhiteSpace(path)))
            {
                StorageLocation location = _storage.Resolve(path);
                selected.TryAdd(Key(location), (path, location));
            }

            var ancestorCache = new Dictionary<string, bool>(StringComparer.Ordinal);
            var result = new List<string>(selected.Count);
            foreach(var (path, location) in selected.Values)
            {
                var visited = new HashSet<string>(StringComparer.Ordinal);
                StorageLocation? parent = _storage.GetParent(location);
                bool covered = false;
                while(parent is { } ancestor)
                {
                    string key = Key(ancestor);
                    if(selected.ContainsKey(key)) { covered = true; break; }
                    if(ancestorCache.TryGetValue(key, out covered)) break;
                    if(!visited.Add(key))
                        throw new InvalidOperationException("Storage provider returned a cyclic parent chain.");
                    parent = _storage.GetParent(ancestor);
                }
                foreach(string key in visited)
                    ancestorCache[key] = covered;
                if(!covered)
                    result.Add(path);
            }
            return result.ToArray();
        }

        internal static double CalculateOverall(
            long completedBytes,
            long totalBytes,
            int completedItems,
            int totalItems) =>
            totalBytes > 0
                ? Math.Clamp((double)completedBytes / totalBytes, 0, 1)
                : Math.Clamp((double)completedItems / Math.Max(1, totalItems), 0, 1);

        private static FileOperationBatchResult EmptyResult() => new([], 0, 0, false, false);

        internal sealed record TransferPlan(
            string SourcePath,
            string DestinationPath,
            StorageItemMetadata? ReplacementTarget,
            string? DestinationIdentity)
        {
            public bool ReplaceExisting => ReplacementTarget is not null;
        }

        internal sealed record TransferPlanSet(
            IReadOnlyList<TransferPlan> Items,
            int SkippedCount,
            bool Canceled,
            string? Error = null);

        internal sealed class AggregateProgressReporter: IProgressReporter
        {
            private readonly IProgressReporter _outer;
            private readonly long _completedBytes;
            private readonly long _itemSize;
            private readonly long _totalBytes;
            private readonly string _itemName;

            public AggregateProgressReporter(
                IProgressReporter outer,
                long completedBytes,
                long itemSize,
                long totalBytes,
                string itemName)
            {
                _outer = outer;
                _completedBytes = completedBytes;
                _itemSize = itemSize;
                _totalBytes = totalBytes;
                _itemName = itemName;
            }

            public void Report(double? value, string? currentInfo = null)
            {
                if(value is null || _totalBytes == 0)
                {
                    _outer.Report(value, currentInfo ?? _itemName);
                    return;
                }

                double overall = (_completedBytes + _itemSize * value.Value) / _totalBytes;
                _outer.Report(Math.Clamp(overall, 0, 1), currentInfo ?? _itemName);
            }
        }
    }
}

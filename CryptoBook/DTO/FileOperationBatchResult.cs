namespace CryptoBook.DTO
{
    public sealed class FileOperationBatchResult
    {
        public FileOperationBatchResult(
            IReadOnlyList<FileOperationResult> results,
            int completedCount,
            int skippedCount,
            bool canceled,
            bool hasPartialChanges)
        {
            Results = results;
            CompletedCount = completedCount;
            SkippedCount = skippedCount;
            Canceled = canceled;
            HasPartialChanges = hasPartialChanges;
        }

        public IReadOnlyList<FileOperationResult> Results { get; }
        public int CompletedCount { get; }
        public int SkippedCount { get; }
        public bool Canceled { get; }
        public bool HasPartialChanges { get; }
        // A failed refresh cannot undo a committed file operation or change its outcome.
        public string? ViewRefreshError { get; internal set; }
        public string? CleanupWarning { get; internal set; }
        internal IReadOnlyDictionary<string, string>? LocalMoves { get; set; }
        public int PermanentlyDeletedCount { get; init; }
        internal IReadOnlyList<string> RecycleFallbackPaths { get; init; } = [];
        public IReadOnlyDictionary<string, string> RestoredPaths { get; init; } = new Dictionary<string, string>();
        public bool Success => !Canceled && Results.All(result => result.Success);
        public FileOperationResult? Failure => Results.FirstOrDefault(result => !result.Success);
    }
}

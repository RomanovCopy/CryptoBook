using CryptoBook.DTO;
using CryptoBook.Interfaces;

namespace CryptoBook.Services
{
    /// <summary>
    /// Хранит только намерение Copy/Move; файловую операцию выполняет общий координатор.
    /// </summary>
    public sealed class FileClipboardService(IStorageFacade storage): IFileClipboardService
    {
        private readonly object _sync = new();
        private ClipboardData _clipboard = new();

        public void SetCopy(IEnumerable<string> sourcePaths) =>
            Set(sourcePaths, ClipboardOperationKind.Copy);

        public void SetMove(IEnumerable<string> sourcePaths) =>
            Set(sourcePaths, ClipboardOperationKind.Move);

        public void SetOperationItems(IReadOnlyList<ISystemItem> items, ClipboardOperationKind operation) =>
            Store(items.Select(item => item.FullPath).ToArray(), operation);

        public ClipboardData GetData()
        {
            lock(_sync)
                return _clipboard;
        }

        public void Clear()
        {
            lock(_sync)
                _clipboard = new ClipboardData();
        }

        public void ClearIfCurrent(ClipboardData source)
        {
            lock(_sync)
            {
                if(ReferenceEquals(_clipboard, source))
                    _clipboard = new ClipboardData();
            }
        }

        private void Set(
            IEnumerable<string> sourcePaths,
            ClipboardOperationKind operation)
        {
            ArgumentNullException.ThrowIfNull(sourcePaths);
            string[] paths = sourcePaths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .DistinctBy(path => storage.GetComparisonKey(storage.Resolve(path)), StringComparer.Ordinal)
                .ToArray();
            Store(paths, operation);
        }

        private void Store(string[] paths, ClipboardOperationKind operation)
        {
            lock(_sync)
            {
                _clipboard = new ClipboardData
                {
                    SourcePaths = paths,
                    Operation = operation,
                    TimestampUtc = DateTime.UtcNow
                };
            }
        }
    }
}

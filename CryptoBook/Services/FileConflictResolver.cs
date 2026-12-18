using CryptoBook.DTO;
using CryptoBook.Interfaces;
using CryptoBook.Views;

namespace CryptoBook.Services
{
    public sealed class FileConflictResolver: IFileConflictResolver
    {
        private readonly IWindowManager _windowManager;
        private readonly StoragePathDisplayService _pathDisplay;

        public FileConflictResolver(
            IWindowManager windowManager,
            StoragePathDisplayService pathDisplay)
        {
            _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
            _pathDisplay = pathDisplay ??
                throw new ArgumentNullException(nameof(pathDisplay));
        }

        public Task<FileConflictDecision> ResolveAsync(
            string sourcePath,
            string destinationPath,
            bool isDirectory,
            CancellationToken cancellationToken) =>
            ResolveAsync(sourcePath, destinationPath, isDirectory, true, cancellationToken);

        public Task<FileConflictDecision> ResolveAsync(
            string sourcePath,
            string destinationPath,
            bool isDirectory,
            bool canReplace,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var context = new Dictionary<string, object?>
            {
                ["sourcePath"] = _pathDisplay.FormatPath(sourcePath),
                ["destinationPath"] = _pathDisplay.FormatPath(destinationPath),
                ["isDirectory"] = isDirectory,
                ["canReplace"] = canReplace &&
                    !sourcePath.StartsWith(ArchiveStorageProvider.ProviderId + "://", StringComparison.OrdinalIgnoreCase) &&
                    !destinationPath.StartsWith(ArchiveStorageProvider.ProviderId + "://", StringComparison.OrdinalIgnoreCase)
            };
            Guid windowId = _windowManager.CreateWindow<FileConflictDialog>(context);
            _windowManager.ShowWindowDialog(windowId);
            cancellationToken.ThrowIfCancellationRequested();
            FileConflictDecision decision =
                _windowManager.GetResult<FileConflictDecision?>(windowId)
                ?? new FileConflictDecision(FileConflictAction.Cancel);
            return Task.FromResult(decision);
        }
    }
}

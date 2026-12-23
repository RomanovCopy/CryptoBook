using CryptoBook.DTO;

namespace CryptoBook.Interfaces
{
    public interface IFileConflictResolver: IService
    {
        Task<FileConflictDecision> ResolveAsync(
            string sourcePath,
            string destinationPath,
            bool isDirectory,
            CancellationToken cancellationToken);

        Task<FileConflictDecision> ResolveAsync(
            string sourcePath,
            string destinationPath,
            bool isDirectory,
            bool canReplace,
            CancellationToken cancellationToken) =>
            ResolveAsync(sourcePath, destinationPath, isDirectory, cancellationToken);
    }
}

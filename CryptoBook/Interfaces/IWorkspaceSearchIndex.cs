using CryptoBook.DTO;
using CryptoBook.Services;

namespace CryptoBook.Interfaces;

public interface IWorkspaceSearchIndex: IService
{
    WorkspaceContentSearchOptions Options { get; }

    IDocumentTextExtractor? FindExtractor(string extension);

    Task<(WorkspaceSearchIndexUpdateOutcome Update, WorkspaceSearchMatches Matches)> SearchAsync(
        string workspaceRoot,
        string query,
        IProgress<WorkspaceContentSearchProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Security;

using System.IO;

namespace CryptoBook.Services;

/// <summary>
/// Ищет открытые документы через инкрементальный индекс, а защищённые — только
/// в памяти после явного доступа к ключу.
/// </summary>
public sealed class WorkspaceContentSearchService: IWorkspaceContentSearchService
{
    private readonly IWorkspaceService workspaceService;
    private readonly IWorkspaceSearchIndex searchIndex;
    private readonly ISecureFileProcessor secureFileProcessor;
    private readonly IEncryptionKeyRequestService keyRequestService;

    public WorkspaceContentSearchService(
        IWorkspaceService workspaceService,
        IWorkspaceSearchIndex searchIndex,
        ISecureFileProcessor secureFileProcessor,
        IEncryptionKeyRequestService keyRequestService)
    {
        this.workspaceService = workspaceService ??
            throw new ArgumentNullException(nameof(workspaceService));
        this.searchIndex = searchIndex ??
            throw new ArgumentNullException(nameof(searchIndex));
        this.secureFileProcessor = secureFileProcessor ??
            throw new ArgumentNullException(nameof(secureFileProcessor));
        this.keyRequestService = keyRequestService ??
            throw new ArgumentNullException(nameof(keyRequestService));

        WorkspaceContentSearchOptions options = searchIndex.Options;
        if(options.MaxResults <= 0)
            throw new ArgumentOutOfRangeException(nameof(options.MaxResults));
        if(options.MaxFileSizeBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(options.MaxFileSizeBytes));
        if(options.SnippetLength <= 0)
            throw new ArgumentOutOfRangeException(nameof(options.SnippetLength));
    }

    public async Task<WorkspaceContentSearchOutcome> SearchAsync(
        string query,
        IProgress<WorkspaceContentSearchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string normalizedQuery = query?.Trim() ?? string.Empty;
        if(normalizedQuery.Length == 0)
        {
            throw new ArgumentException(
                LocalizationManager.GetString(
                    "Workspace.ContentSearch.EnterQuery"),
                nameof(query));
        }

        string root = workspaceService.WorkspaceDirectory;
        if(string.IsNullOrWhiteSpace(root))
        {
            throw new InvalidOperationException(
                LocalizationManager.GetString("Workspace.NotSelected"));
        }
        root = Path.GetFullPath(root);
        if(!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException(
                LocalizationManager.Format(
                    "Workspace.DirectoryNotFound",
                    root));
        }

        var (update, matches) = await searchIndex
            .SearchAsync(root, normalizedQuery, progress, cancellationToken);

        WorkspaceContentSearchOptions options = searchIndex.Options;
        int skippedEncryptedFileCount = 0;
        if(update.EncryptedFiles.Count > 0)
        {
            if(!keyRequestService.EnsureKeyAvailable())
            {
                skippedEncryptedFileCount = update.EncryptedFiles.Count;
            }
            else
            {
                int processedEncryptedCount = 0;
                foreach(string filePath in update.EncryptedFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    processedEncryptedCount++;
                    string relativePath = Path.GetRelativePath(root, filePath);
                    progress?.Report(new WorkspaceContentSearchProgress(
                        processedEncryptedCount,
                        relativePath));

                    try
                    {
                        await using DecryptedFileContent decrypted =
                            await secureFileProcessor.DecryptFileContentAsync(
                                filePath,
                                cancellationToken: cancellationToken);
                        if(decrypted.Content.CanSeek &&
                           decrypted.Content.Length > options.MaxFileSizeBytes)
                        {
                            skippedEncryptedFileCount++;
                            continue;
                        }

                        IDocumentTextExtractor? extractor =
                            searchIndex.FindExtractor(
                                decrypted.OriginalExtension);
                        if(extractor is null)
                            continue;

                        string text = await extractor.ExtractAsync(
                            decrypted.Content,
                            decrypted.OriginalExtension,
                            cancellationToken);
                        matches.AddIfMatched(
                            Path.GetFileName(filePath),
                            filePath,
                            relativePath,
                            text,
                            isEncrypted: true,
                            cancellationToken);
                    }
                    catch(OperationCanceledException)
                    {
                        throw;
                    }
                    catch(Exception exception) when(
                        exception is UnauthorizedAccessException or
                            InvalidDataException or
                            IOException or
                            System.Security.Cryptography.CryptographicException or
                            NotSupportedException or
                            ArgumentException or
                            System.Xml.XmlException or
                            System.Windows.Markup.XamlParseException)
                    {
                        skippedEncryptedFileCount++;
                    }
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new WorkspaceContentSearchOutcome(
            matches.Results,
            matches.IsTruncated,
            update.SkippedDirectoryCount,
            update.SkippedFileCount,
            skippedEncryptedFileCount);
    }
}

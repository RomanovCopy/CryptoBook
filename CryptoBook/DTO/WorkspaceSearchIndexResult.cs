namespace CryptoBook.DTO;

public sealed record WorkspaceSearchIndexUpdateOutcome(
    IReadOnlyList<string> EncryptedFiles,
    int SkippedDirectoryCount,
    int SkippedFileCount);

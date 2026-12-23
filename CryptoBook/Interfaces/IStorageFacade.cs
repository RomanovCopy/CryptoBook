using CryptoBook.DTO;

namespace CryptoBook.Interfaces;

public interface IStorageFacade: IService
{
    StorageLocation Resolve(string value);
    string Format(StorageLocation location);
    string FormatDisplayPath(StorageLocation location);
    StorageLocation ResolveDisplayPath(
        StorageLocation context,
        string displayPath);
    IStorageProvider GetProvider(StorageLocation location);
    StorageProviderCapabilities GetCapabilities(StorageLocation location);

    Task<IReadOnlyList<StorageItemMetadata>> GetRootsAsync(
        CancellationToken cancellationToken = default);
    Task<StorageItemMetadata?> GetMetadataAsync(
        StorageLocation location,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StorageItemMetadata>> GetChildrenAsync(
        StorageLocation location,
        bool includeHidden = false,
        CancellationToken cancellationToken = default);

    StorageLocation? GetParent(StorageLocation location);
    StorageLocation GetChild(StorageLocation container, string name);
    /// <summary>Provider-qualified identity for ordinal comparisons. Never use as a path.</summary>
    string GetComparisonKey(StorageLocation location);
    bool AreEquivalent(StorageLocation left, StorageLocation right);
    bool PathsEqual(string? left, string? right);
    bool IsDescendant(StorageLocation parent, StorageLocation candidate);

    Task<StorageLocation> CreateUniqueLocationAsync(
        StorageLocation desiredLocation,
        bool isContainer,
        CancellationToken cancellationToken = default);
    Task<long> GetTotalSizeAsync(
        StorageLocation location,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StorageDeletionEntry>> BuildDeletionPlanAsync(
        StorageLocation location,
        CancellationToken cancellationToken = default);
}

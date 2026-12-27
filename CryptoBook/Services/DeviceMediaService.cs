using CryptoBook.DTO;
using CryptoBook.FileTemplates;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;

using System.IO;

namespace CryptoBook.Services;

/// <summary>Read-only playback of media identified by an Android or MTP locator.</summary>
public sealed class DeviceMediaService(IStorageFacade storage)
{
    private const StorageProviderCapabilities Required =
        StorageProviderCapabilities.Read | StorageProviderCapabilities.RawStreams;
    private static readonly HashSet<string> Images = new(new ImageFileTemplate().Extensions, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Videos = new(new VideoFileTemplate().Extensions, StringComparer.OrdinalIgnoreCase);

    internal static bool IsDevice(StorageLocation location) =>
        location.ProviderId is AndroidLocatorCodec.ProviderId or WpdLocatorCodec.ProviderId;

    internal static bool TryParse(string path, out StorageLocation location) =>
        StorageLocation.TryParse(path, out location) && IsDevice(location);

    internal static bool CanOpen(IFileItem file) =>
        IsDevice(file.Location) && Supports(file.Extension, file.Capabilities);

    private static bool Supports(string extension, StorageProviderCapabilities capabilities) =>
        capabilities.HasFlag(Required) && (Images.Contains(extension) || Videos.Contains(extension));

    internal static MediaCatalogSelection? CaptureFolder(IFileItem file) =>
        IsDevice(file.Location) && file.Parent is IContainerSystemItem folder
            ? new MediaCatalogSelection(file.FullPath, folder.Children.OfType<IFileItem>()
                .Where(CanOpen).Select(item => item.FullPath).ToArray())
            : null;

    internal string GetName(StorageLocation location) => Path.GetFileName(storage.FormatDisplayPath(location));
    internal string? GetDirectory(StorageLocation location) => storage.GetParent(location)?.ToString();

    internal async Task<bool> CanReadAsync(StorageLocation location, CancellationToken token)
    {
        var metadata = await storage.GetMetadataAsync(location, token);
        return metadata is { Kind: StorageItemKind.File } &&
            Supports(Path.GetExtension(metadata.Name), metadata.Capabilities);
    }

    internal async Task<IPreparedMediaSource> PrepareAsync(StorageLocation location, CancellationToken token)
    {
        string name = GetName(location);
        string extension = Path.GetExtension(name);
        var provider = storage.GetProvider(location);
        if(!Supports(extension, provider.Capabilities))
            throw new NotSupportedException(LocalizationManager.GetString("Media.OpenFailed"));

        token.ThrowIfCancellationRequested();
        var stream = await provider.OpenRawReadAsync(location, token);
        try
        {
            token.ThrowIfCancellationRequested();
            if(!stream.CanRead || !stream.CanSeek)
                throw new IOException(LocalizationManager.GetString("Media.OpenFailed"));
            return new DeviceSource(location, name, extension, stream);
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    internal (IReadOnlyList<string> Paths, int Index) BuildSequence(
        StorageLocation selected, IReadOnlyList<string> catalog, bool images)
    {
        var extensions = images ? Images : Videos;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        string selectedKey = storage.GetComparisonKey(selected);
        var paths = new List<string>();
        int index = -1;
        foreach(string path in catalog)
        {
            if(!TryParse(path, out var item) || item.ProviderId != selected.ProviderId ||
                !extensions.Contains(Path.GetExtension(GetName(item))))
                continue;
            string key = storage.GetComparisonKey(item);
            if(!keys.Add(key)) continue;
            if(key == selectedKey) index = paths.Count;
            paths.Add(path);
        }
        if(index < 0)
        {
            index = paths.Count;
            paths.Add(selected.ToString());
        }
        return (paths, index);
    }

    internal sealed class DeviceSource(StorageLocation location, string name, string extension, Stream stream): IPreparedMediaSource
    {
        public string OriginalPath { get; } = location.ToString();
        public string PlaybackPath => name;
        public string OriginalExtension => extension;
        public Stream? PlaybackStream { get; private set; } = stream;
        public bool IsEncrypted => false;
        public bool IsTemporary { get; } = location.ProviderId == AndroidLocatorCodec.ProviderId;
        public void ReleaseStream()
        {
            PlaybackStream?.Dispose();
            PlaybackStream = null;
        }

        public void Dispose() => ReleaseStream();
    }
}

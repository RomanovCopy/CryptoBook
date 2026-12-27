using CryptoBook.DTO;
using CryptoBook.Interfaces;
using CryptoBook.Services;

using System.IO;

using Xunit;

namespace CryptoBook.Tests;

public sealed class WpdStorageProviderTests
{
    [Fact]
    public void DisplayPath_CanBeResolvedWithoutExposingDeviceId()
    {
        var provider = new WpdStorageProvider(new BridgeStub());
        StorageLocation context = WpdLocatorCodec.Encode(
            "wpd-device-id",
            "/Внутреннее хранилище");
        var storage = new StorageFacade([new LocalStorageProvider(), provider]);

        StorageLocation resolved = storage.ResolveDisplayPath(
            context,
            "/Внутреннее хранилище/Download");

        Assert.Equal(
            "/Внутреннее хранилище/Download",
            storage.FormatDisplayPath(resolved));
        Assert.DoesNotContain("wpd-device-id", resolved.OpaqueId);
    }

    [Fact]
    public async Task Roots_ExposeAvailableMtpDevices_WithOpaqueLocators()
    {
        var bridge = new BridgeStub
        {
            Devices =
            [
                new("wpd-device-id", "Pixel", true, "online"),
                new("locked-device-id", "Locked phone", false, "unauthorized")
            ]
        };
        var provider = new WpdStorageProvider(bridge);

        IReadOnlyList<StorageItemMetadata> roots = await provider.GetRootsAsync();

        Assert.Equal(2, roots.Count);
        StorageItemMetadata online = Assert.Single(roots, root => root.Name == "Pixel");
        Assert.Equal("mtp", online.Location.ProviderId);
        Assert.DoesNotContain("wpd-device-id", online.Location.OpaqueId);
        Assert.True(online.Capabilities.HasFlag(StorageProviderCapabilities.Browse));
        Assert.True(online.Capabilities.HasFlag(StorageProviderCapabilities.Preview));
        Assert.False(online.Capabilities.HasFlag(StorageProviderCapabilities.Encrypt));
        StorageItemMetadata locked = Assert.Single(
            roots,
            root => root.StatusText == "unauthorized");
        Assert.Equal(StorageProviderCapabilities.None, locked.Capabilities);
    }

    [Fact]
    public async Task Browse_MapsEntries_WithoutExposingTransportPaths()
    {
        var bridge = new BridgeStub
        {
            Devices = [new("device", "Phone")]
        };
        bridge.Entries[("device", "/DCIM")] = new WpdStorageEntry(
            "/DCIM",
            "DCIM",
            true,
            0,
            null);
        bridge.Entries[("device", "/note.txt")] = new WpdStorageEntry(
            "/note.txt",
            "note.txt",
            false,
            12,
            DateTime.UtcNow);
        var provider = new WpdStorageProvider(bridge);
        StorageLocation root = WpdLocatorCodec.Encode("device", "/");

        IReadOnlyList<StorageItemMetadata> children = await provider.GetChildrenAsync(root);

        Assert.Equal(2, children.Count);
        Assert.Contains(children, item => item.Name == "DCIM" && item.IsContainer);
        StorageItemMetadata file = Assert.Single(children, item => item.Name == "note.txt");
        Assert.Equal(12, file.Size);
        Assert.True(file.Capabilities.HasFlag(StorageProviderCapabilities.Encrypt));
        Assert.False(Assert.Single(children, item => item.IsContainer)
            .Capabilities.HasFlag(StorageProviderCapabilities.Encrypt));
        Assert.DoesNotContain("/note.txt", file.Location.OpaqueId);
        Assert.Equal(root, provider.GetParent(file.Location));
    }

    [Fact]
    public async Task Traversal_UsesListedSizes_AndRefreshesThemBetweenOperations()
    {
        var bridge = new BridgeStub { Devices = [new("device", "Phone")] };
        bridge.Entries[("device", "/dir")] = new("/dir", "dir", true, 0, null);
        bridge.Entries[("device", "/dir/sub")] = new("/dir/sub", "sub", true, 0, null);
        const string file = "/dir/sub/.file";
        bridge.Entries[("device", file)] = new(file, ".file", false, 12, null, true);
        var provider = new WpdStorageProvider(bridge);
        StorageLocation location = WpdLocatorCodec.Encode("device", "/dir");

        Assert.Equal(12, await provider.GetTotalSizeAsync(location));
        Assert.Equal(1, bridge.DeviceRequests);
        Assert.Equal(["/dir"], bridge.MetadataRequests);
        Assert.Equal(["/dir", "/dir/sub"], bridge.BrowsedPaths);

        bridge.MetadataRequests.Clear();
        bridge.BrowsedPaths.Clear();
        bridge.Entries[("device", file)] = bridge.Entries[("device", file)] with { Size = 34 };
        var plan = await provider.BuildDeletionPlanAsync(location);
        Assert.Equal(2, bridge.DeviceRequests);
        Assert.Equal(["/dir"], bridge.MetadataRequests);
        Assert.Equal(["/dir", "/dir/sub"], bridge.BrowsedPaths);
        Assert.Equal([file, "/dir/sub", "/dir"],
            plan.Select(item => provider.FormatDisplayPath(item.Location)));
        Assert.Equal([34L, 0, 0], plan.Select(item => item.Size));
    }

    [Fact]
    public async Task TransferEngine_MtpDeviceToMtpDevice_UsesLocalStaging()
    {
        var bridge = new BridgeStub
        {
            Devices = [new("device-a", "Phone A"), new("device-b", "Phone B")]
        };
        bridge.Entries[("device-a", "/payload.bin")] = new WpdStorageEntry(
            "/payload.bin",
            "payload.bin",
            false,
            3,
            DateTime.UtcNow);
        bridge.Content[("device-a", "/payload.bin")] = [1, 2, 3];
        var mtp = new WpdStorageProvider(bridge);
        var storage = new StorageFacade([new LocalStorageProvider(), mtp]);
        var engine = new TransferEngine(storage);

        FileOperationResult result = await engine.CopyAsync(
            WpdLocatorCodec.Encode("device-a", "/payload.bin"),
            WpdLocatorCodec.Encode("device-b", "/payload.bin"));

        Assert.True(result.Success);
        Assert.True(bridge.CopyToLocalCalled);
        Assert.True(bridge.CopyFromLocalCalled);
        Assert.Equal(
            new byte[] { 1, 2, 3 },
            bridge.Content[("device-b", "/payload.bin")]);
    }

    [Fact]
    public async Task TransferEngine_CrossDeviceMove_VerifiesBeforePermanentDelete()
    {
        var bridge = new BridgeStub
        {
            Devices = [new("device-a", "Phone A"), new("device-b", "Phone B")]
        };
        bridge.Entries[("device-a", "/payload.bin")] = new WpdStorageEntry(
            "/payload.bin",
            "payload.bin",
            false,
            3,
            DateTime.UtcNow);
        bridge.Content[("device-a", "/payload.bin")] = [4, 5, 6];
        var mtp = new WpdStorageProvider(bridge);
        var storage = new StorageFacade([new LocalStorageProvider(), mtp]);
        var engine = new TransferEngine(storage);
        StorageLocation source = WpdLocatorCodec.Encode("device-a", "/payload.bin");

        FileOperationResult result = await engine.MoveAsync(
            source,
            WpdLocatorCodec.Encode("device-b", "/payload.bin"));

        Assert.True(result.Success);
        Assert.True(bridge.DestinationExistedBeforeDelete);
        Assert.Null(await mtp.GetMetadataAsync(source));
    }

    [Fact]
    public async Task TransferEngine_CrossDeviceMove_KeepsSourceWhenSameSizeContentIsCorrupted()
    {
        var bridge = new BridgeStub
        {
            Devices = [new("device-a", "Phone A"), new("device-b", "Phone B")],
            CorruptCopiedFiles = true
        };
        bridge.Entries[("device-a", "/payload.bin")] = new WpdStorageEntry(
            "/payload.bin",
            "payload.bin",
            false,
            3,
            DateTime.UtcNow);
        bridge.Content[("device-a", "/payload.bin")] = [4, 5, 6];
        var mtp = new WpdStorageProvider(bridge);
        var storage = new StorageFacade([new LocalStorageProvider(), mtp]);
        var engine = new TransferEngine(storage);
        StorageLocation source = WpdLocatorCodec.Encode("device-a", "/payload.bin");
        StorageLocation destination = WpdLocatorCodec.Encode("device-b", "/payload.bin");

        FileOperationResult result = await engine.MoveAsync(source, destination);

        Assert.False(result.Success);
        Assert.NotNull(await mtp.GetMetadataAsync(source));
        Assert.Equal(3, await mtp.GetTotalSizeAsync(source));
        Assert.Equal(3, await mtp.GetTotalSizeAsync(destination));
        Assert.NotEqual(
            bridge.Content[("device-a", "/payload.bin")],
            bridge.Content[("device-b", "/payload.bin")]);
    }

    [Fact]
    public async Task TransferEngine_CrossDeviceMove_KeepsSourceWhenDirectoryCompositionDiffers()
    {
        var bridge = new BridgeStub
        {
            Devices = [new("device-a", "Phone A"), new("device-b", "Phone B")],
            AddUnexpectedDestinationEntry = true
        };
        bridge.Entries[("device-a", "/archive")] = new WpdStorageEntry(
            "/archive",
            "archive",
            true,
            0,
            DateTime.UtcNow);
        bridge.Entries[("device-a", "/archive/payload.bin")] = new WpdStorageEntry(
            "/archive/payload.bin",
            "payload.bin",
            false,
            3,
            DateTime.UtcNow);
        bridge.Content[("device-a", "/archive/payload.bin")] = [1, 2, 3];
        var mtp = new WpdStorageProvider(bridge);
        var storage = new StorageFacade([new LocalStorageProvider(), mtp]);
        var engine = new TransferEngine(storage);
        StorageLocation source = WpdLocatorCodec.Encode("device-a", "/archive");
        StorageLocation destination = WpdLocatorCodec.Encode("device-b", "/archive");

        FileOperationResult result = await engine.MoveAsync(source, destination);

        Assert.False(result.Success);
        Assert.NotNull(await mtp.GetMetadataAsync(source));
        Assert.Equal(
            await mtp.GetTotalSizeAsync(source),
            await mtp.GetTotalSizeAsync(destination));
        Assert.Contains(
            await mtp.GetChildrenAsync(destination, includeHidden: true),
            item => item.Name == "unexpected.bin");
    }

    internal sealed class BridgeStub: IWpdStorageBridge
    {
        public IReadOnlyList<WpdDeviceInfo> Devices { get; init; } = [];
        public Dictionary<(string Device, string Path), WpdStorageEntry> Entries { get; } = [];
        public List<string> BrowsedPaths { get; } = [];
        public List<string> MetadataRequests { get; } = [];
        public int DeviceRequests { get; private set; }
        public Dictionary<(string Device, string Path), byte[]> Content { get; } = [];
        public bool CopyToLocalCalled { get; private set; }
        public bool CopyFromLocalCalled { get; private set; }
        public bool DestinationExistedBeforeDelete { get; private set; }
        public bool CorruptCopiedFiles { get; set; }
        public bool AddUnexpectedDestinationEntry { get; init; }
        public Action<string>? AfterCopy { get; set; }
        public Action<string, string>? BeforeRename { get; set; }
        public Action<string, string>? AfterRename { get; set; }
        public Action<string>? BeforeDelete { get; set; }
        public bool Disconnected { get; set; }
        public Func<CancellationToken, Task>? BeforeDiscovery { get; set; }
        public Func<string, CancellationToken, Task>? BeforeBrowse { get; set; }

        public async Task<IReadOnlyList<WpdDeviceInfo>> GetDevicesAsync(
            CancellationToken cancellationToken = default)
        {
            DeviceRequests++;
            if(BeforeDiscovery is not null) await BeforeDiscovery(cancellationToken);
            return Devices;
        }

        public Task<WpdStorageEntry?> GetMetadataAsync(
            string deviceId,
            string relativePath,
            CancellationToken cancellationToken = default)
        {
            MetadataRequests.Add(relativePath);
            return Disconnected
                ? throw new IOException("Device disconnected")
                : Task.FromResult(Entries.TryGetValue((deviceId, relativePath), out WpdStorageEntry? entry)
                    ? entry
                    : null);
        }

        public async Task<IReadOnlyList<WpdStorageEntry>> GetChildrenAsync(
            string deviceId,
            string containerRelativePath,
            CancellationToken cancellationToken = default)
        {
            BrowsedPaths.Add(containerRelativePath);
            if(BeforeBrowse is not null) await BeforeBrowse(containerRelativePath, cancellationToken);
            string prefix = containerRelativePath == "/"
                ? "/"
                : containerRelativePath.TrimEnd('/') + "/";
            WpdStorageEntry[] children = Entries
                .Where(pair => pair.Key.Device == deviceId &&
                    pair.Key.Path.StartsWith(prefix, StringComparison.Ordinal) &&
                    !pair.Key.Path[prefix.Length..].Contains('/'))
                .Select(pair => pair.Value)
                .ToArray();
            return children;
        }

        public Task<Stream> OpenReadAsync(
            string deviceId,
            string relativePath,
            CancellationToken cancellationToken = default) => Task.FromResult<Stream>(
                new MemoryStream(Content[(deviceId, relativePath)], writable: false));

        public Task<Stream> OpenWriteAsync(
            string deviceId,
            string relativePath,
            bool overwrite,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async Task CopyToLocalAsync(
            string deviceId,
            string sourceRelativePath,
            string localDestination,
            CancellationToken cancellationToken = default)
        {
            CopyToLocalCalled = true;
            await CopyToLocalCoreAsync(
                deviceId,
                sourceRelativePath,
                localDestination,
                cancellationToken);
            AfterCopy?.Invoke(localDestination);
        }

        public async Task CopyFromLocalAsync(
            string localSource,
            string deviceId,
            string destinationRelativePath,
            CancellationToken cancellationToken = default)
        {
            CopyFromLocalCalled = true;
            bool isContainer = Directory.Exists(localSource);
            await CopyFromLocalCoreAsync(
                localSource,
                deviceId,
                destinationRelativePath,
                cancellationToken);
            AfterCopy?.Invoke(destinationRelativePath);
            if(isContainer && AddUnexpectedDestinationEntry)
            {
                string unexpectedPath = CombineRemote(
                    destinationRelativePath,
                    "unexpected.bin");
                Content[(deviceId, unexpectedPath)] = [];
                Entries[(deviceId, unexpectedPath)] = new WpdStorageEntry(
                    unexpectedPath,
                    "unexpected.bin",
                    false,
                    0,
                    DateTime.UtcNow);
            }
        }

        public Task CopyAsync(
            string deviceId,
            string sourceRelativePath,
            string destinationRelativePath,
            CancellationToken cancellationToken = default)
        {
            Entries.Add((deviceId, destinationRelativePath), Entries[(deviceId, sourceRelativePath)] with
                { RelativePath = destinationRelativePath, Name = destinationRelativePath.Split('/').Last() });
            Content.Add((deviceId, destinationRelativePath), Content[(deviceId, sourceRelativePath)].ToArray());
            AfterCopy?.Invoke(destinationRelativePath);
            return Task.CompletedTask;
        }

        public Task MoveAsync(
            string deviceId,
            string sourceRelativePath,
            string destinationRelativePath,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DeleteAsync(
            string deviceId,
            string relativePath,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if(Disconnected) throw new IOException("Device disconnected");
            BeforeDelete?.Invoke(relativePath);
            DestinationExistedBeforeDelete = Entries.ContainsKey(("device-b", "/payload.bin"));
            Entries.Remove((deviceId, relativePath));
            Content.Remove((deviceId, relativePath));
            return Task.CompletedTask;
        }

        public Task CreateContainerAsync(
            string deviceId,
            string relativePath,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task RenameAsync(
            string deviceId,
            string relativePath,
            string newName,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if(Disconnected) throw new IOException("Device disconnected");
            string destination = relativePath[..(relativePath.LastIndexOf('/') + 1)] + newName;
            BeforeRename?.Invoke(relativePath, destination);
            if(Entries.ContainsKey((deviceId, destination))) throw new IOException("Name occupied");
            Entries.Add((deviceId, destination), Entries[(deviceId, relativePath)] with
                { RelativePath = destination, Name = newName });
            Content.Add((deviceId, destination), Content[(deviceId, relativePath)]);
            Entries.Remove((deviceId, relativePath));
            Content.Remove((deviceId, relativePath));
            AfterRename?.Invoke(relativePath, destination);
            return Task.CompletedTask;
        }

        private async Task CopyToLocalCoreAsync(
            string deviceId,
            string sourceRelativePath,
            string localDestination,
            CancellationToken cancellationToken)
        {
            WpdStorageEntry entry = Entries[(deviceId, sourceRelativePath)];
            if(!entry.IsContainer)
            {
                await File.WriteAllBytesAsync(
                    localDestination,
                    Content[(deviceId, sourceRelativePath)],
                    cancellationToken);
                return;
            }

            Directory.CreateDirectory(localDestination);
            foreach(WpdStorageEntry child in await GetChildrenAsync(
                deviceId,
                sourceRelativePath,
                cancellationToken))
            {
                await CopyToLocalCoreAsync(
                    deviceId,
                    child.RelativePath,
                    Path.Combine(localDestination, child.Name),
                    cancellationToken);
            }
        }

        private async Task CopyFromLocalCoreAsync(
            string localSource,
            string deviceId,
            string destinationRelativePath,
            CancellationToken cancellationToken)
        {
            if(Directory.Exists(localSource))
            {
                Entries[(deviceId, destinationRelativePath)] = new WpdStorageEntry(
                    destinationRelativePath,
                    destinationRelativePath.Split('/').Last(),
                    true,
                    0,
                    DateTime.UtcNow);
                foreach(string child in Directory.EnumerateFileSystemEntries(localSource))
                {
                    await CopyFromLocalCoreAsync(
                        child,
                        deviceId,
                        CombineRemote(destinationRelativePath, Path.GetFileName(child)),
                        cancellationToken);
                }
                return;
            }

            byte[] content = await File.ReadAllBytesAsync(localSource, cancellationToken);
            if(CorruptCopiedFiles && content.Length > 0)
                content[0] ^= 0xFF;
            Content[(deviceId, destinationRelativePath)] = content;
            Entries[(deviceId, destinationRelativePath)] = new WpdStorageEntry(
                destinationRelativePath,
                destinationRelativePath.Split('/').Last(),
                false,
                content.LongLength,
                DateTime.UtcNow);
        }

        private static string CombineRemote(string parent, string name) =>
            parent.TrimEnd('/') + "/" + name;
    }
}

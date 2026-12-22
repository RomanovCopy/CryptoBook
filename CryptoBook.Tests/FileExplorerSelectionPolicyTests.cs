using CryptoBook.DTO;
using CryptoBook.Interfaces;
using CryptoBook.Services;

using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;

using Xunit;

namespace CryptoBook.Tests;

public sealed class FileExplorerSelectionPolicyTests
{
    [Theory]
    [InlineData(@"C:\work\file.txt", null, null)]
    [InlineData("archive://session/file.txt", null, "Archive.DeleteWarning")]
    [InlineData("archive://session/file.txt", "archive://other/entry.txt", "Archive.DeleteWarning")]
    [InlineData("android://opaque", null, "Explorer.PermanentDeleteAndroidWarning")]
    [InlineData("mtp://opaque", null, "Explorer.PermanentDeleteAndroidWarning")]
    [InlineData("android://opaque", "mtp://other", "Explorer.PermanentDeleteAndroidWarning")]
    [InlineData("archive://session/file.txt", "android://opaque", "Explorer.PermanentDeleteWarning")]
    [InlineData(@"C:\work\file.txt", "archive://session/file.txt", "Explorer.PermanentDeleteWarning")]
    [InlineData(@"C:\work\file.txt", "mtp://opaque", "Explorer.PermanentDeleteWarning")]
    [InlineData("cloud://opaque", null, "Explorer.PermanentDeleteWarning")]
    public void DeletionWarning_DescribesTheSelectedStorage(string first, string? second, string? expected)
    {
        IReadOnlyList<ISystemItem> items = second is null ? [CreateFile(first)] : [CreateFile(first), CreateFile(second)];
        Assert.Equal(expected, FileExplorerSelectionPolicy.GetDeletionWarningKey(items));
    }

    [Fact]
    public void CreateSnapshot_IsReadOnlyAndDetachedFromLiveSelection()
    {
        var source = new List<ISystemItem>
        {
            CreateFile(@"C:\work\one.txt")
        };

        IReadOnlyList<ISystemItem> snapshot =
            FileExplorerSelectionPolicy.CreateSnapshot(source);
        source.Add(CreateFile(@"C:\work\two.txt"));

        Assert.Single(snapshot);
        Assert.Throws<NotSupportedException>(() =>
            ((IList)snapshot).Add(CreateFile(@"C:\work\three.txt")));
    }

    [Fact]
    public void NormalizeForOperation_RemovesDuplicatesAndNestedSelections()
    {
        var directory = new ContainerStub(@"C:\work\folder");
        var nestedFile = CreateFile(@"C:\work\folder\nested.txt");
        var siblingFile = CreateFile(@"C:\work\sibling.txt");

        IReadOnlyList<ISystemItem> result =
            FileExplorerSelectionPolicy.NormalizeForOperation(new ISystemItem[]
            {
                directory,
                nestedFile,
                siblingFile,
                siblingFile
            }, new StorageFacade([new LocalStorageProvider()]));

        Assert.Equal(2, result.Count);
        Assert.Same(directory, result[0]);
        Assert.Same(siblingFile, result[1]);
    }

    [Fact]
    public void SelectionAndClipboard_KeepDistinctAndroidLocatorsAndFirstMtpAlias()
    {
        var storage = new StorageFacade([new LocalStorageProvider(),
            new AndroidStorageProvider(new AndroidStorageProviderTests.BridgeStub()),
            new WpdStorageProvider(new WpdStorageProviderTests.BridgeStub())]);
        string first = AndroidLocatorCodec.Encode("phone", "/storage/emulated/0/@.txt").ToString();
        string second = AndroidLocatorCodec.Encode("phone", "/storage/emulated/0/Z.txt").ToString();
        Assert.Equal(first, second, ignoreCase: true); // The base64url strings differ only by case.
        string mtp = WpdLocatorCodec.Encode("phone", "/Download/report.txt").ToString();
        string alias = WpdLocatorCodec.Encode("PHONE", "/download/REPORT.txt").ToString();
        string[] paths = [first, second, mtp, first, alias, @"C:\A.txt", @"local://c:\a.txt"];
        string[] expected = [first, second, mtp, @"C:\A.txt"];

        var selection = FileExplorerSelectionPolicy.NormalizeForOperation(paths.Select(CreateFile), storage);
        Assert.Equal(expected, selection.Select(item => item.FullPath));
        var clipboard = new FileClipboardService(storage);
        clipboard.SetCopy(paths);
        Assert.Equal(expected, clipboard.GetData().SourcePaths);
        clipboard.SetMove(paths);
        Assert.Equal(expected, clipboard.GetData().SourcePaths);
    }

    [Fact]
    public void NormalizeForOperation_UsesDeviceParentsAndPreservesCaseSensitiveSiblings()
    {
        var storage = new StorageFacade([new LocalStorageProvider(),
            new AndroidStorageProvider(new AndroidStorageProviderTests.BridgeStub()),
            new WpdStorageProvider(new WpdStorageProviderTests.BridgeStub())]);
        string Android(string path) => AndroidLocatorCodec.Encode("phone", "/storage/emulated/0/" + path).ToString();
        var android = new ContainerStub(Android("Docs"));
        var sibling = CreateFile(Android("docs/sub/file.txt"));
        var mtp = new ContainerStub(WpdLocatorCodec.Encode("phone", "/Docs").ToString());
        var otherDevice = CreateFile(WpdLocatorCodec.Encode("other", "/Docs/file.txt").ToString());

        var result = FileExplorerSelectionPolicy.NormalizeForOperation(new ISystemItem[]
        {
            CreateFile(Android("Docs/sub/file.txt")), sibling, android,
            CreateFile(WpdLocatorCodec.Encode("PHONE", "/docs/sub/file.txt").ToString()), mtp, otherDevice
        }, storage);

        Assert.Equal<ISystemItem>([sibling, android, mtp, otherDevice], result);
    }

    [Fact]
    public void NormalizeForOperation_InvalidLocatorDisablesTheWholeSelection()
    {
        var storage = new StorageFacade([new LocalStorageProvider(),
            new AndroidStorageProvider(new AndroidStorageProviderTests.BridgeStub())]);
        Assert.Empty(FileExplorerSelectionPolicy.NormalizeForOperation(
            new[] { CreateFile(@"C:\valid.txt"), CreateFile("android://invalid") }, storage));
    }

    [Fact]
    public void ContainsDrive_RejectsWholeDriveSelection()
    {
        Assert.True(FileExplorerSelectionPolicy.ContainsDrive(
            new ISystemItem[] { new DriveStub(@"C:\") }));
        Assert.False(FileExplorerSelectionPolicy.ContainsDrive(
            new ISystemItem[] { CreateFile(@"C:\work\one.txt") }));
    }

    private static FileItem CreateFile(string path) => new()
    {
        FullPath = path,
        Name = Path.GetFileName(path),
        RootDirectory = Path.GetPathRoot(path) ?? string.Empty
    };

    private class ContainerStub: IContainerSystemItem
    {
        private readonly ReadOnlyObservableCollection<ISystemItem> children =
            new(new ObservableCollection<ISystemItem>());
        private readonly ReadOnlyObservableCollection<IContainerSystemItem> directories =
            new(new ObservableCollection<IContainerSystemItem>());

        public ContainerStub(string path)
        {
            FullPath = path;
            Name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            RootDirectory = Path.GetPathRoot(path) ?? string.Empty;
        }

        public string Name { get; set; }
        public string FullPath { get; set; }
        public string RootDirectory { get; set; }
        public long Size { get; set; }
        public bool IsEditing { get; set; }
        public DateTime LastWriteTimeUtc { get; set; }
        public ISystemItem? Parent { get; set; }
        public bool IsLoaded { get; set; }
        public bool IsExpanded { get; set; }
        public bool IsSelected { get; set; }
        public ReadOnlyObservableCollection<ISystemItem> Children => children;
        public ReadOnlyObservableCollection<IContainerSystemItem> DirectoryChildren => directories;

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add { }
            remove { }
        }

        public Task<FileOperationResult> AddChildAsync(
            IEnumerable<ISystemItem> items,
            Func<ISystemItem, string> keySelector,
            CancellationToken ct = default) =>
            Task.FromResult(FileOperationResult.Ok());

        public Task<FileOperationResult> RenameChildAsync(
            ISystemItem item,
            string newName,
            CancellationToken ct = default) =>
            Task.FromResult(FileOperationResult.Ok());

        public Task<FileOperationResult> RemoveChildAsync(
            IEnumerable<ISystemItem> items,
            Func<ISystemItem, string> keySelector,
            CancellationToken ct = default) =>
            Task.FromResult(FileOperationResult.Ok());

        public Task<FileOperationResult> SortingAsync(
            SystemItemSortType sortType,
            int dir = 0,
            CancellationToken ct = default) =>
            Task.FromResult(FileOperationResult.Ok());

        public Task<FileOperationResult> ClearChildrenAsync() =>
            Task.FromResult(FileOperationResult.Ok());

        public Task SyncCollectionsAsync(
            IEnumerable<ISystemItem> source,
            Func<ISystemItem, string> keySelector,
            Action<ISystemItem, ISystemItem>? updateExisting,
            CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class DriveStub: ContainerStub, IDriveItem
    {
        public DriveStub(string path): base(path)
        {
        }

        public string VolumeLabel { get; set; } = string.Empty;
        public string DriveFormat { get; set; } = string.Empty;
        public System.IO.DriveType DriveType { get; set; }
        public long AvailableFreeSpace { get; set; }
        public long TotalSize { get; set; }
    }
}

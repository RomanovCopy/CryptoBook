using CryptoBook.DTO;
using CryptoBook.Interfaces;
using CryptoBook.Services;

using System.Collections.Specialized;
using System.IO;
using System.Reflection;
using System.Windows.Threading;

using Xunit;

namespace CryptoBook.Tests;

public sealed class FileExplorerCollectionPerformanceTests
{
    [Fact]
    public void TwoTrees_KeepOneMonitorUntilTheLastWindowReleasesTheDirectory()
    {
        var monitoring = new MonitoringStub();
        var folder = CreateContainer(monitoring);
        folder.FullPath = @"C:\catalog";
        using var left = new CancellationTokenSource();
        using var right = new CancellationTokenSource();
        var first = new ExplorerTreeState(left.Token);
        var second = new ExplorerTreeState(right.Token);
        first.Select(folder);
        second.Select(folder);
        var row = first.For(folder);
        Assert.Equal(1, monitoring.Starts);
        first.CollapseAll();
        Assert.False(row.IsExpanded);
        Assert.True(second.For(folder).IsExpanded);
        left.Cancel();
        Assert.False(row.IsSelected);
        Assert.True(folder.IsSelected);
        Assert.True(folder.IsExpanded);
        Assert.Equal(0, monitoring.Stops);

        right.Cancel();
        row.IsExpanded = true;
        Assert.False(folder.IsExpanded);
        Assert.False(folder.IsSelected);
        Assert.Equal(1, monitoring.Starts);
        Assert.Equal(1, monitoring.Stops);
    }

    [Fact]
    public async Task ExplorerRefresh_TenThousandItems_BatchesAndRetainsMatchingObjects()
    {
        var storage = DispatchProxy.Create<IStorageFacade, FileExplorerSelectionCommandTests.CountingStorage>();
        var calls = (FileExplorerSelectionCommandTests.CountingStorage)storage;
        calls.Inner = new StorageFacade([new LocalStorageProvider()]);
        var container = CreateContainer();
        container.FullPath = @"C:\catalog";
        var actions = new List<NotifyCollectionChangedAction>();
        ((INotifyCollectionChanged)container.Children).CollectionChanged += (_, e) => actions.Add(e.Action);
        var refresh = CreateRefreshService(storage, includeHidden =>
            CreateItems(includeHidden ? 5_000 : 0, 10_000).ToList());

        await refresh.EnsureLoadedAsync(container, false, CancellationToken.None);
        Assert.True(container.IsLoaded);
        Assert.Equal(10_000, container.Children.Count);
        Assert.Equal([NotifyCollectionChangedAction.Reset], actions);
        calls.Report("Explorer load");
        Assert.InRange(calls.Keys, 1, 10_000);
        var retained = Assert.IsType<FileItem>(container.Children[5_000]);
        retained.IsEditing = true;
        retained.IsReadOnly = true;
        retained.Size = 123;
        retained.StatusText = "old";
        retained.Capabilities = StorageProviderCapabilities.Delete;

        actions.Clear();
        calls.Keys = 0;
        await refresh.RefreshAsync(container, true, CancellationToken.None);
        calls.Report("Explorer sync");
        Assert.InRange(calls.Keys, 1, 35_000);
        Assert.Equal([NotifyCollectionChangedAction.Reset], actions);
        Assert.Equal(10_000, container.Children.Count);
        Assert.All(container.Children, item => Assert.Same(container, item.Parent));
        Assert.Same(retained, container.Children[0]);
        Assert.True(retained.IsEditing);
        Assert.False(retained.IsReadOnly);
        Assert.Equal(0, retained.Size);
        Assert.Null(retained.StatusText);
        Assert.Equal(StorageProviderCapabilities.None, retained.Capabilities);
        Assert.Equal("file-014999.txt", container.Children[^1].Name);
    }

    [Fact]
    public async Task InitialLoad_AcceptsAnEntryAlreadyAddedByMonitoringAndReusesTheSnapshot()
    {
        var storage = new StorageFacade([new LocalStorageProvider()]);
        var root = CreateContainer();
        root.FullPath = @"C:\catalog";
        int reads = 0;
        var refresh = CreateRefreshService(storage, _ =>
        {
            reads++;
            return CreateItems(0, 2).ToList();
        });
        var existing = CreateItems(0, 1)[0];
        existing.Parent = root;
        await root.AddChildAsync([existing], refresh.ItemComparisonKey);

        await refresh.EnsureLoadedAsync(root, false, CancellationToken.None);
        await refresh.EnsureLoadedAsync(root, false, CancellationToken.None);

        Assert.True(root.IsLoaded);
        Assert.Equal(1, reads);
        Assert.Equal(2, root.Children.Count);
        Assert.Same(existing, root.Children[0]);
        Assert.Same(root, root.Children[1].Parent);
    }

    [Fact]
    public async Task ExplorerRefresh_ReplacementAtTheSamePathChangesTheTreeNodeKind()
    {
        var storage = new StorageFacade([new LocalStorageProvider()]);
        var root = CreateContainer();
        root.FullPath = @"C:\catalog";
        var file = new FileItem { FullPath = @"C:\catalog\item" };
        var directory = CreateContainer();
        directory.FullPath = file.FullPath;
        ISystemItem current = file;
        var refresh = CreateRefreshService(storage, _ => [current]);
        await refresh.EnsureLoadedAsync(root, false, CancellationToken.None);

        current = directory;
        await refresh.RefreshAsync(root, false, CancellationToken.None);
        Assert.Same(directory, Assert.Single(root.Children));
        Assert.Same(directory, Assert.Single(root.DirectoryChildren));

        current = file;
        await refresh.RefreshAsync(root, false, CancellationToken.None);
        Assert.Same(file, Assert.Single(root.Children));
        Assert.Empty(root.DirectoryChildren);
    }

    [Fact]
    public async Task ExplorerRefresh_DrainsMonitoringBeforeBrowseAndAfterApplyingSnapshot()
    {
        using var directory = new ArchiveTestDirectory();
        string path = Path.Combine(directory.Path, "test.txt");
        File.WriteAllText(path, "content");
        var monitoring = new MonitoringStub();
        var container = CreateContainer(monitoring, new LocalItemFactoryStub());
        container.FullPath = directory.Path;
        container.IsSelected = true;
        var actions = new List<NotifyCollectionChangedAction>();
        ((INotifyCollectionChanged)container.Children).CollectionChanged += (_, e) => actions.Add(e.Action);
        var refresh = CreateRefreshService(new StorageFacade([new LocalStorageProvider()]), _ =>
        {
            var existing = Assert.Single(container.Children);
            existing.PropertyChanged += (_, change) =>
            {
                if(change.PropertyName != nameof(ISystemItem.Size)) return;
                File.Delete(path);
                monitoring.Deleted!(new FileSystemEventArgs(WatcherChangeTypes.Deleted, directory.Path, "test.txt"));
            };
            return [new FileItem { FullPath = path, Name = "test.txt", Size = 42 }];
        });

        monitoring.Created!(new FileSystemEventArgs(WatcherChangeTypes.Created, directory.Path, "test.txt"));
        await refresh.RefreshAsync(container, false, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(container.Children);
        Assert.Equal([NotifyCollectionChangedAction.Add, NotifyCollectionChangedAction.Remove], actions);
    }

    [Fact]
    public async Task AffectedContainers_UseProviderKeysAndVisitEachLoadedNodeOnce()
    {
        var storage = new StorageFacade([new LocalStorageProvider(),
            new AndroidStorageProvider(new AndroidStorageProviderTests.BridgeStub()),
            new WpdStorageProvider(new WpdStorageProviderTests.BridgeStub())]);
        var refresh = CreateRefreshService(storage, _ => throw new InvalidOperationException());
        DirectoryItem Folder(StorageLocation location)
        {
            var folder = CreateContainer();
            folder.Location = location;
            folder.IsLoaded = true;
            return folder;
        }
        var root = Folder(AndroidLocatorCodec.Encode("phone", "/storage/emulated/0"));
        var upper = Folder(storage.GetChild(root.Location, "Docs"));
        var lower = Folder(storage.GetChild(root.Location, "docs"));
        var unloaded = Folder(storage.GetChild(root.Location, "other"));
        unloaded.IsLoaded = false;
        var destination = Folder(WpdLocatorCodec.Encode("phone", "/Download"));
        await root.AddChildAsync([upper, lower, unloaded], refresh.ItemComparisonKey);
        string source = storage.GetChild(upper.Location, "file.txt").ToString();
        string other = storage.GetChild(unloaded.Location, "file.txt").ToString();

        var affected = refresh.FindOperationContainers([root, upper, destination],
            [source, source, other], WpdLocatorCodec.Encode("phone", "/DOWNLOAD").ToString());
        Assert.Equal([upper, destination], affected);

        var file = new FileItem { FullPath = source };
        var batch = refresh.FindFileSecurityContainers([root, destination],
            [file, new FileItem { FullPath = other }], null, destination.FullPath);
        Assert.Equal([upper, destination], batch);
        var inPlace = refresh.FindFileSecurityContainers([root], [upper], null, null);
        Assert.Equal([root, upper], inPlace);
    }

    private static ExplorerRefreshService CreateRefreshService(
        IStorageFacade storage, Func<bool, List<ISystemItem>> browse)
    {
        var files = DispatchProxy.Create<IFileManagerService, FileExplorerProgressTests.PassiveProxy>();
        ((FileExplorerProgressTests.PassiveProxy)files).Handler = (method, args) =>
            method.Name == nameof(IFileManagerService.BrowseAsync)
                ? Task.FromResult(browse((bool)args![3]!))
                : throw new NotSupportedException(method.Name);
        return new ExplorerRefreshService(files, storage,
            DispatchProxy.Create<IFileOperationCoordinator, FileExplorerProgressTests.PassiveProxy>());
    }

    [Fact]
    public async Task AddChildAsync_TenThousandItems_UsesLinearLookupAndOneReset()
    {
        DirectoryItem container = CreateContainer();
        ISystemItem[] items = CreateItems(0, 10_000);
        int keyCalls = 0;
        var actions = new List<NotifyCollectionChangedAction>();
        ((INotifyCollectionChanged)container.Children).CollectionChanged += (_, args) => actions.Add(args.Action);

        FileOperationResult result = await container.AddChildAsync(
            items,
            item =>
            {
                keyCalls++;
                return item.FullPath;
            });

        Assert.True(result.Success);
        Assert.Equal(10_000, container.Children.Count);
        Assert.InRange(keyCalls, 10_000, 20_000);
        TestContext.Current.TestOutputHelper?.WriteLine($"Add: keys={keyCalls}, events={string.Join(", ", actions)}");
        Assert.Equal([NotifyCollectionChangedAction.Reset], actions);
    }

    [Fact]
    public async Task SyncCollectionsAsync_TenThousandItems_IsLinearAndBatched()
    {
        DirectoryItem container = CreateContainer();
        await container.AddChildAsync(
            CreateItems(0, 10_000),
            item => item.FullPath);
        ISystemItem[] incoming = CreateItems(5_000, 10_000);
        int keyCalls = 0;
        var actions = new List<NotifyCollectionChangedAction>();
        ((INotifyCollectionChanged)container.Children).CollectionChanged += (_, args) => actions.Add(args.Action);

        await container.SyncCollectionsAsync(
            incoming,
            item =>
            {
                keyCalls++;
                return item.FullPath;
            },
            updateExisting: null,
            CancellationToken.None);

        Assert.Equal(10_000, container.Children.Count);
        Assert.Equal("file-005000.txt", container.Children[0].Name);
        Assert.Equal("file-014999.txt", container.Children[^1].Name);
        Assert.InRange(keyCalls, 1, 160_000);
        TestContext.Current.TestOutputHelper?.WriteLine($"Sync: keys={keyCalls}, events={string.Join(", ", actions)}");
        Assert.Equal([NotifyCollectionChangedAction.Reset], actions);
    }

    [Fact]
    public async Task ProviderKeys_KeepCaseSensitiveChildrenAcrossAddSyncAndRemove()
    {
        var storage = new StorageFacade([new LocalStorageProvider(),
            new AndroidStorageProvider(new AndroidStorageProviderTests.BridgeStub())]);
        string Key(ISystemItem item) => storage.GetComparisonKey(item.Location);
        FileItem Entry(string name) => new() { Location = AndroidLocatorCodec.Encode("phone", "/storage/emulated/0/" + name) };
        DirectoryItem container = CreateContainer();
        var first = Entry("A.txt");
        var second = Entry("a.txt");
        Assert.True((await container.AddChildAsync([first, second], Key)).Success);
        await container.SyncCollectionsAsync([Entry("a.txt"), Entry("B.txt")], Key);
        Assert.Same(second, container.Children[0]);
        Assert.Equal(2, container.Children.Count);
        Assert.True((await container.AddChildAsync([first], Key)).Success);
        Assert.True((await container.RemoveChildAsync([Entry("A.txt")], Key)).Success);
        Assert.Same(second, container.Children[0]);
        Assert.Equal(2, container.Children.Count);
    }

    [Fact]
    public async Task SortingAsync_UsesSingleCollectionReset()
    {
        DirectoryItem container = CreateContainer();
        await container.AddChildAsync(
            CreateItems(0, 1_000).Reverse(),
            item => item.FullPath);
        int resetEvents = 0;
        ((INotifyCollectionChanged)container.Children).CollectionChanged += (_, args) =>
        {
            if(args.Action == NotifyCollectionChangedAction.Reset)
                resetEvents++;
        };

        await container.SortingAsync(SystemItemSortType.Name);

        Assert.Equal("file-000000.txt", container.Children[0].Name);
        Assert.Equal("file-000999.txt", container.Children[^1].Name);
        Assert.Equal(1, resetEvents);
    }

    [Fact]
    public async Task SingleWatcherAdd_UsesIncrementalNotification()
    {
        DirectoryItem container = CreateContainer();
        await container.AddChildAsync(
            CreateItems(0, 3),
            item => item.FullPath);
        var actions = new List<NotifyCollectionChangedAction>();
        ((INotifyCollectionChanged)container.Children).CollectionChanged +=
            (_, args) => actions.Add(args.Action);

        ISystemItem added = CreateItems(3, 1)[0];
        FileOperationResult result = await container.AddChildAsync(
            [added],
            item => item.FullPath);

        Assert.True(result.Success);
        Assert.Equal([NotifyCollectionChangedAction.Add], actions);
        Assert.Same(added, container.Children[^1]);
    }

    [Fact]
    public async Task SingleWatcherDelete_PreservesRemainingItemsWithoutReset()
    {
        DirectoryItem container = CreateContainer();
        ISystemItem[] original = CreateItems(0, 3);
        await container.AddChildAsync(original, item => item.FullPath);
        var actions = new List<NotifyCollectionChangedAction>();
        ((INotifyCollectionChanged)container.Children).CollectionChanged +=
            (_, args) => actions.Add(args.Action);

        FileOperationResult result = await container.RemoveChildAsync(
            [original[1]],
            item => item.FullPath);

        Assert.True(result.Success);
        Assert.Equal([NotifyCollectionChangedAction.Remove], actions);
        Assert.Equal<ISystemItem>(
            [original[0], original[2]],
            container.Children);
    }

    [Fact]
    public async Task WatcherRename_UpdatesExistingItemWithoutCollectionReset()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "CryptoBook.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            string oldPath = Path.Combine(directory, "before.txt");
            string newPath = Path.Combine(directory, "after.txt");
            await File.WriteAllTextAsync(oldPath, "content");
            var monitoring = new MonitoringStub();
            DirectoryItem container = CreateContainer(
                monitoring,
                new LocalItemFactoryStub());
            container.FullPath = directory;
            var original = new FileItem
            {
                Name = Path.GetFileName(oldPath),
                FullPath = oldPath,
                Extension = ".txt",
                Parent = container
            };
            await container.AddChildAsync([original], item => item.FullPath);
            var actions = new List<NotifyCollectionChangedAction>();
            ((INotifyCollectionChanged)container.Children).CollectionChanged +=
                (_, args) => actions.Add(args.Action);
            container.IsSelected = true;

            File.Move(oldPath, newPath);
            monitoring.Renamed?.Invoke(new RenamedEventArgs(
                WatcherChangeTypes.Renamed,
                directory,
                Path.GetFileName(newPath),
                Path.GetFileName(oldPath)));

            await WaitUntilAsync(() =>
                string.Equals(
                    original.FullPath,
                    newPath,
                    StringComparison.OrdinalIgnoreCase));

            Assert.Empty(actions);
            Assert.Same(original, Assert.Single(container.Children));
            Assert.Equal("after.txt", original.Name);
        }
        finally
        {
            if(Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task WatcherChanged_DispatcherCancellation_IsHandled()
    {
        var monitoring = new MonitoringStub();
        var dispatcher = new CancelingDispatcher();
        DirectoryItem container = CreateContainer(
            monitoring,
            dispatcher: dispatcher);
        container.FullPath = "C:\\catalog";
        container.IsSelected = true;

        monitoring.Changed?.Invoke(new FileSystemEventArgs(
            WatcherChangeTypes.Changed,
            container.FullPath,
            "file.txt"));
        await container.FlushMonitoringAsync();

        Assert.Equal(1, dispatcher.InvocationCount);
    }

    [Fact]
    public async Task WatcherDelete_TenThousandItems_UsesOneCollectionReset()
    {
        var monitoring = new MonitoringStub();
        DirectoryItem container = CreateContainer(monitoring);
        container.FullPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        ISystemItem[] items = CreateItems(0, 10_000);
        foreach(ISystemItem item in items)
            item.FullPath = Path.Combine(container.FullPath, item.Name);
        await container.AddChildAsync(items, item => item.FullPath);
        var actions = new List<NotifyCollectionChangedAction>();
        ((INotifyCollectionChanged)container.Children).CollectionChanged +=
            (_, args) => actions.Add(args.Action);
        container.IsSelected = true;

        foreach(ISystemItem item in items)
            monitoring.Deleted!(new FileSystemEventArgs(
                WatcherChangeTypes.Deleted, container.FullPath, item.Name));
        await container.FlushMonitoringAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(container.Children);
        Assert.Equal([NotifyCollectionChangedAction.Reset], actions);
    }

    [Fact]
    public async Task WatcherCreate_ThousandItems_WaitsOnceForWholeBatch()
    {
        string directory = Path.Combine(Path.GetTempPath(), "CryptoBook.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            for(int index = 0; index < 1_000; index++)
                File.WriteAllText(Path.Combine(directory, $"file-{index}.txt"), "content");
            var monitoring = new MonitoringStub();
            DirectoryItem container = CreateContainer(monitoring, new LocalItemFactoryStub());
            container.FullPath = directory;
            container.IsSelected = true;
            var actions = new List<NotifyCollectionChangedAction>();
            ((INotifyCollectionChanged)container.Children).CollectionChanged +=
                (_, args) => actions.Add(args.Action);

            foreach(string file in Directory.GetFiles(directory))
                monitoring.Created!(new FileSystemEventArgs(
                    WatcherChangeTypes.Created, directory, Path.GetFileName(file)));
            await container.FlushMonitoringAsync().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(1_000, container.Children.Count);
            Assert.Equal([NotifyCollectionChangedAction.Reset], actions);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task WatcherRenameChain_PreservesObjectAndIgnoresTemporaryFile()
    {
        string directory = Path.Combine(Path.GetTempPath(), "CryptoBook.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string finalPath = Path.Combine(directory, "final.txt");
            File.WriteAllText(finalPath, "content");
            var monitoring = new MonitoringStub();
            DirectoryItem container = CreateContainer(monitoring, new LocalItemFactoryStub());
            container.FullPath = directory;
            var original = new FileItem { Name = "before.txt", FullPath = Path.Combine(directory, "before.txt") };
            await container.AddChildAsync([original], item => item.FullPath);
            container.IsSelected = true;
            var actions = new List<NotifyCollectionChangedAction>();
            ((INotifyCollectionChanged)container.Children).CollectionChanged +=
                (_, args) => actions.Add(args.Action);

            monitoring.Renamed!(new RenamedEventArgs(WatcherChangeTypes.Renamed, directory, "middle.txt", "before.txt"));
            monitoring.Renamed!(new RenamedEventArgs(WatcherChangeTypes.Renamed, directory, "final.txt", "middle.txt"));
            monitoring.Created!(new FileSystemEventArgs(WatcherChangeTypes.Created, directory, "transient.tmp"));
            monitoring.Deleted!(new FileSystemEventArgs(WatcherChangeTypes.Deleted, directory, "transient.tmp"));
            await container.FlushMonitoringAsync().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Same(original, Assert.Single(container.Children));
            Assert.Equal(finalPath, original.FullPath);
            Assert.Empty(actions);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RealWatcher_BulkCreateAndDelete_ConvergesWithoutPerFileDelay()
    {
        string directory = Path.Combine(Path.GetTempPath(), "CryptoBook.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using var monitoring = new DirectoryMonitoringService();
        var container = new DirectoryItem(new ImmediateDispatcher(), monitoring,
            new LocalItemFactoryStub(), new SystemItemSortService())
        {
            FullPath = directory, IsSelected = true
        };
        try
        {
            for(int index = 0; index < 250; index++)
                File.WriteAllText(Path.Combine(directory, $"file-{index}.txt"), "content");
            await WaitUntilAsync(() => container.Children.Count == 250);
            await container.FlushMonitoringAsync();

            foreach(string path in Directory.GetFiles(directory))
                File.Delete(path);
            await WaitUntilAsync(() => container.Children.Count == 0);
            await container.FlushMonitoringAsync();

            Assert.Empty(container.Children);
        }
        finally
        {
            container.IsSelected = false;
            await container.FlushMonitoringAsync();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DirectoryChildren_ExcludesFiles_AndIgnoresFileOnlyUpdates()
    {
        DirectoryItem container = CreateContainer();
        DirectoryItem firstDirectory = CreateContainer();
        firstDirectory.Name = "folder-a";
        firstDirectory.FullPath = "C:\\catalog\\folder-a";

        int treeResetEvents = 0;
        ((INotifyCollectionChanged)container.DirectoryChildren).CollectionChanged += (_, args) =>
        {
            if(args.Action == NotifyCollectionChangedAction.Reset)
                treeResetEvents++;
        };

        await container.AddChildAsync(
            CreateItems(0, 10_000).Append(firstDirectory),
            item => item.FullPath);

        Assert.Single(container.DirectoryChildren);
        Assert.Same(firstDirectory, container.DirectoryChildren[0]);
        Assert.Equal(1, treeResetEvents);

        await container.AddChildAsync(
            CreateItems(10_000, 1),
            item => item.FullPath);

        Assert.Single(container.DirectoryChildren);
        Assert.Equal(1, treeResetEvents);
    }

    private static DirectoryItem CreateContainer(
        MonitoringStub? monitoring = null,
        ISystemItemCreateService? itemFactory = null,
        IDispatcherService? dispatcher = null) => new(
            dispatcher ?? new ImmediateDispatcher(),
            monitoring ?? new MonitoringStub(),
            itemFactory ?? new ItemFactoryStub(),
            new SystemItemSortService());

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while(!condition())
            await Task.Delay(20, timeout.Token);
    }

    private static ISystemItem[] CreateItems(int start, int count) =>
        Enumerable.Range(start, count)
            .Select(index =>
            {
                string name = $"file-{index:D6}.txt";
                return (ISystemItem)new FileItem
                {
                    Name = name,
                    FullPath = Path.Combine("C:\\catalog", name),
                    Extension = ".txt"
                };
            })
            .ToArray();

    private sealed class ImmediateDispatcher: IDispatcherService
    {
        public bool CheckAccess() => true;
        public void Invoke(Action action) => action();
        public void BeginInvoke(Action action) => action();
        public Task InvokeAsync(
            Action action,
            DispatcherPriority priority = DispatcherPriority.Background)
        {
            action();
            return Task.CompletedTask;
        }
        public Task<T> InvokeAsync<T>(
            Func<T> func,
            DispatcherPriority priority = DispatcherPriority.Background) =>
            Task.FromResult(func());
    }

    private sealed class CancelingDispatcher: IDispatcherService
    {
        private int invocationCount;

        public int InvocationCount => Volatile.Read(ref invocationCount);
        public bool CheckAccess() => false;
        public void Invoke(Action action) => throw new NotSupportedException();
        public void BeginInvoke(Action action) => throw new NotSupportedException();
        public Task InvokeAsync(
            Action action,
            DispatcherPriority priority = DispatcherPriority.Background)
        {
            Interlocked.Increment(ref invocationCount);
            return Task.FromCanceled(new CancellationToken(canceled: true));
        }
        public Task<T> InvokeAsync<T>(
            Func<T> func,
            DispatcherPriority priority = DispatcherPriority.Background)
        {
            Interlocked.Increment(ref invocationCount);
            return Task.FromCanceled<T>(new CancellationToken(canceled: true));
        }
    }

    private sealed class MonitoringStub: IDirectoryMonitoringService
    {
        public int Starts { get; private set; }
        public int Stops { get; private set; }
        public Action<RenamedEventArgs>? Renamed { get; private set; }
        public Action<FileSystemEventArgs>? Changed { get; private set; }
        public Action<FileSystemEventArgs>? Created { get; private set; }
        public Action<FileSystemEventArgs>? Deleted { get; private set; }

        public bool StartMonitoring(
            string directoryPath,
            Action<FileSystemEventArgs>? onCreated = null,
            Action<FileSystemEventArgs>? onDeleted = null,
            Action<RenamedEventArgs>? onRenamed = null,
            Action<FileSystemEventArgs>? onChanged = null,
            Action<Exception?>? onOverflowOrError = null,
            bool includeSubdirectories = false,
            NotifyFilters notifyFilters = NotifyFilters.FileName |
                NotifyFilters.DirectoryName |
                NotifyFilters.LastWrite,
            int internalBufferSize = 64 * 1024)
        {
            Starts++;
            Renamed = onRenamed;
            Changed = onChanged;
            Created = onCreated;
            Deleted = onDeleted;
            return true;
        }
        public bool StopMonitoring(string directoryPath)
        {
            Stops++;
            return true;
        }
        public void Dispose()
        {
        }
    }

    private sealed class ItemFactoryStub: ISystemItemCreateService
    {
        public IDriveItem CreateRoot(string rootPath) =>
            throw new NotSupportedException();
        public IDirectoryItem CreateDirectory(
            string path,
            ISystemItem? parent) => throw new NotSupportedException();
        public IFileItem CreateFile(
            string path,
            ISystemItem? parent) => throw new NotSupportedException();
    }

    private sealed class LocalItemFactoryStub: ISystemItemCreateService
    {
        public IDriveItem CreateRoot(string rootPath) =>
            throw new NotSupportedException();

        public IDirectoryItem CreateDirectory(
            string path,
            ISystemItem? parent) =>
            throw new NotSupportedException();

        public IFileItem CreateFile(string path, ISystemItem? parent)
        {
            var info = new FileInfo(path);
            return new FileItem
            {
                Name = info.Name,
                FullPath = info.FullName,
                RootDirectory = info.DirectoryName ?? string.Empty,
                Extension = info.Extension,
                Size = info.Length,
                LastWriteTimeUtc = info.LastWriteTimeUtc,
                Parent = parent
            };
        }
    }
}

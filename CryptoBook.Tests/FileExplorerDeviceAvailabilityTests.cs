using CryptoBook.DTO;
using CryptoBook.Interfaces;
using CryptoBook.Models;
using CryptoBook.Services;
using CryptoBook.ViewModels;

using System.Reflection;
using System.Windows.Threading;

using Xunit;

namespace CryptoBook.Tests;

public sealed class FileExplorerDeviceAvailabilityTests
{
    [WpfFact]
    public async Task DeviceMedia_OpenAndPickerUseLoadedFolderWithoutAnotherDeviceScan()
    {
        using var explorer = new ExplorerFixture();
        foreach(string name in new[] { "A.jpg", "B.JPG", "C.mp4" })
            explorer.Bridge.Entries[("phone", "/Download/" + name)] =
                new("/Download/" + name, name, false, 5, null);
        await explorer.OpenAsync("/Download");
        explorer.Bridge.BrowsedPaths.Clear();
        var folder = Assert.IsAssignableFrom<IContainerSystemItem>(explorer.Model.SelectedItem);
        var files = folder.Children.OfType<IFileItem>().ToArray();
        var photo = Assert.Single(files, file => file.Extension == ".jpg");
        var video = Assert.Single(files, file => file.Extension == ".mp4");
        var text = Assert.Single(files, file => file.Extension == ".txt");

        Assert.True(explorer.ViewModel.OpenCommand.CanExecute(new[] { photo }));
        Assert.True(explorer.ViewModel.OpenCommand.CanExecute(new[] { video }));
        Assert.False(explorer.ViewModel.OpenCommand.CanExecute(new[] { text }));
        Assert.False(explorer.ViewModel.OpenWithCommand.CanExecute(new[] { video }));
        var catalog = FileExplorerViewModel.CreateMediaCatalogSelection(photo.FullPath, false, [], photo);
        Assert.Equal(photo.FullPath, catalog.SelectedPath);
        Assert.Equal(files.Where(file => file != text).Select(file => file.FullPath), catalog.FilePaths);
        Assert.Empty(explorer.Bridge.BrowsedPaths);
    }

    [WpfFact]
    public async Task RefreshCommand_UpdatesTreeTargetWithoutLeavingTheCurrentFolder()
    {
        using var explorer = new ExplorerFixture();
        await explorer.OpenAsync("/Download/Reports");
        var current = Assert.IsAssignableFrom<IContainerSystemItem>(explorer.Model.SelectedItem);
        var parent = Assert.IsAssignableFrom<IContainerSystemItem>(current.Parent);
        explorer.Bridge.Entries[("phone", "/Download/New")] = new("/Download/New", "New", true, 0, null);
        explorer.Bridge.BrowsedPaths.Clear();

        await Assert.IsAssignableFrom<IAsyncCommand>(explorer.ViewModel.RefreshCommand).ExecuteAsync(parent);

        Assert.Equal(["/Download"], explorer.Bridge.BrowsedPaths);
        Assert.Same(current, explorer.Model.SelectedItem);
        Assert.Contains(current, parent.DirectoryChildren);
        Assert.Contains(parent.DirectoryChildren, item => item.Name == "New" && item.Parent == parent);
    }

    [WpfFact]
    public async Task RepeatedNavigation_ReusesLoadedAncestorsAndRefreshesMissingChildren()
    {
        using var explorer = new ExplorerFixture();
        await explorer.OpenAsync("/Download/Reports");
        IDriveItem root = Assert.Single(explorer.Manager.WritableDrives);
        var download = Assert.Single(root.DirectoryChildren);
        Assert.True(root.IsLoaded);
        Assert.True(download.IsLoaded);

        explorer.Bridge.BrowsedPaths.Clear();
        await explorer.OpenAsync("/Download/Reports");
        Assert.Equal(["/Download/Reports"], explorer.Bridge.BrowsedPaths);

        explorer.Bridge.Entries[("phone", "/Download/New")] = new("/Download/New", "New", true, 0, null);
        explorer.Bridge.BrowsedPaths.Clear();
        await explorer.OpenAsync("/Download/New");
        Assert.Equal(["/Download", "/Download/New"], explorer.Bridge.BrowsedPaths);
        Assert.Same(download, explorer.Model.SelectedItem!.Parent);
    }

    [WpfTheory]
    [InlineData("/")]
    [InlineData("/Download")]
    [InlineData("/Download/Reports")]
    public async Task CollapseAll_SelectsTopmostParentAndLeavesItsBranchCollapsed(string path)
    {
        using var explorer = new ExplorerFixture();
        await explorer.OpenAsync(path);
        IDriveItem root = Assert.Single(explorer.Manager.WritableDrives);
        var selected = Assert.IsAssignableFrom<IContainerSystemItem>(explorer.Model.SelectedItem);
        Assert.False(explorer.ViewModel.OpenWithCommand.CanExecute(new[] { selected }));
        var branch = new List<IContainerSystemItem>();
        for(IContainerSystemItem? item = selected; item is not null; item = item.Parent as IContainerSystemItem)
            branch.Add(item);

        await Assert.IsAssignableFrom<IAsyncCommand>(explorer.ViewModel.CollapseAllCommand).ExecuteAsync();
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);

        Assert.Same(root, explorer.Model.SelectedItem);
        Assert.Equal(root.FullPath, explorer.Model.CurrentPath);
        Assert.True(root.IsSelected);
        Assert.All(branch, item => Assert.False(item.IsExpanded));
        if(!ReferenceEquals(selected, root))
            Assert.False(selected.IsSelected);
        Assert.Equal(root.Children, explorer.ViewModel.ChildrenView.Cast<ISystemItem>());
    }

    [WpfTheory]
    [InlineData("/")]
    [InlineData("/Download")]
    public async Task Disconnect_BlocksCurrentFolderAndRetryRecoversAfterReconnect(string path)
    {
        using var explorer = new ExplorerFixture();
        await explorer.OpenAsync(path);
        Assert.NotEmpty(explorer.ViewModel.ChildrenView.Cast<ISystemItem>());
        var file = new FileItem { FullPath = WpdLocatorCodec.Encode("phone", "/Download/note.txt").ToString(), Capabilities = StorageProviderCapabilities.Read };
        explorer.Model.SelectedItemsSnapshot = [file];
        Assert.True(explorer.ViewModel.CopyCommand.CanExecute(new[] { file }));

        explorer.Devices.Clear();
        await explorer.Manager.RefreshAsync();

        Assert.True(explorer.Model.IsCurrentDirectoryUnavailable);
        Assert.Empty(explorer.Manager.WritableDrives);
        Assert.Empty(explorer.ViewModel.ChildrenView.Cast<ISystemItem>());
        Assert.True(explorer.Model.CanExecute_RetryNavigationCommand(null));
        Assert.False(explorer.ViewModel.CopyCommand.CanExecute(new[] { file }));
        Assert.Empty(explorer.Model.SelectedItemsSnapshot);

        explorer.Devices.Add(new("phone", "Phone"));
        await explorer.Manager.RefreshAsync();
        Assert.True(explorer.Model.IsCurrentDirectoryUnavailable);
        await explorer.OpenAsync(path);
        Assert.False(explorer.Model.IsCurrentDirectoryUnavailable);
        Assert.False(explorer.Model.CanExecute_RetryNavigationCommand(null));
    }

    [WpfTheory]
    [InlineData("offline", FileExplorerNavigationErrorKind.DriveNotReady)]
    [InlineData("unauthorized", FileExplorerNavigationErrorKind.AccessDenied)]
    public async Task AccessLost_UpdatesOpenNestedFolderEvenWhenDeviceRootRemains(
        string status, FileExplorerNavigationErrorKind expectedError)
    {
        using var explorer = new ExplorerFixture();
        await explorer.OpenAsync("/Download");
        IDriveItem root = Assert.Single(explorer.Manager.WritableDrives);

        explorer.Devices[0] = new("phone", "Phone", false, status);
        await explorer.Manager.RefreshAsync();

        if(status == "offline")
            Assert.Empty(explorer.Manager.WritableDrives);
        else
            Assert.Same(root, Assert.Single(explorer.Manager.WritableDrives));
        Assert.True(explorer.Model.IsCurrentDirectoryUnavailable);
        Assert.Empty(explorer.ViewModel.ChildrenView.Cast<ISystemItem>());
        Assert.Equal(expectedError, explorer.Model.LastNavigationError);
        Assert.True(explorer.Model.CanExecute_RetryNavigationCommand(null));
    }

    [WpfFact]
    public async Task FlatView_VisitsEquivalentMtpDirectoriesOnce()
    {
        var factory = new ItemFactory(new WpfDispatcherService(Dispatcher.CurrentDispatcher));
        var bridge = new WpdStorageProviderTests.BridgeStub { Devices = [new("phone", "Phone")] };
        foreach(string folder in new[] { "/Docs", "/DOCS" })
        {
            bridge.Entries[("phone", folder)] = new(folder, folder[1..], true, 0, null);
            bridge.Entries[("phone", folder + "/note.txt")] = new(folder + "/note.txt", "note.txt", false, 1, null);
        }
        var provider = new WpdStorageProvider(bridge);
        var storage = new StorageFacade([new LocalStorageProvider(), provider]);
        var files = new FileManagerService([new WpdFileProviderAdapter(provider, factory)], storage);
        using var flat = new FileExplorerFlatViewService(files, storage);
        string root = WpdLocatorCodec.Encode("phone", "/").ToString();
        flat.StartMonitoring(root);
        var result = await flat.ScanAsync(root, includeHidden: false);
        var note = Assert.Single(result.Files);
        Assert.Equal("note.txt", note.Name + note.Extension);
        Assert.Equal(0, result.SkippedDirectoryCount);
        Assert.Equal(2, bridge.BrowsedPaths.Count);
    }

    [WpfFact]
    public async Task CaseOnlyMtpChanges_PreserveDeviceAndDirectoryInstances()
    {
        using var explorer = new ExplorerFixture();
        await explorer.OpenAsync("/");
        var root = Assert.Single(explorer.Manager.WritableDrives);
        var download = Assert.Single(root.DirectoryChildren);
        explorer.Bridge.Entries.Remove(("phone", "/Download"));
        explorer.Bridge.Entries[("phone", "/DOWNLOAD")] = new("/DOWNLOAD", "DOWNLOAD", true, 0, null);
        await explorer.OpenAsync("/");
        Assert.Same(download, Assert.Single(root.DirectoryChildren));
        Assert.Equal("DOWNLOAD", download.Name);

        explorer.Devices[0] = new("PHONE", "Phone");
        await explorer.Manager.RefreshAsync();
        Assert.Same(root, Assert.Single(explorer.Manager.WritableDrives));
        Assert.False(explorer.Model.IsCurrentDirectoryUnavailable);
    }

    [WpfFact]
    public async Task ClosedExplorer_UnsubscribesFromRootAndDriveCollectionChanges()
    {
        using var explorer = new ExplorerFixture();
        await explorer.OpenAsync("/Download");
        IDriveItem root = Assert.Single(explorer.Manager.WritableDrives);
        explorer.Close();

        root.Capabilities = StorageProviderCapabilities.None;
        explorer.Devices.Clear();
        await explorer.Manager.RefreshAsync();

        Assert.False(explorer.Model.IsCurrentDirectoryUnavailable);
    }

    private sealed class ExplorerFixture: IDisposable
    {
        private readonly DriveMonitoringService monitoring;
        private readonly string previousDirectory = CryptoBook.Properties.Settings.Default.LastDirectory_FileExplorer;
        private bool closed;
        public List<WpdDeviceInfo> Devices { get; } = [new("phone", "Phone")];
        public WpdStorageProviderTests.BridgeStub Bridge { get; }
        public DriveManagerService Manager { get; }
        public FileExplorerModel Model { get; }
        public FileExplorerViewModel ViewModel { get; }

        public ExplorerFixture()
        {
            var dispatcher = new WpfDispatcherService(Dispatcher.CurrentDispatcher);
            var factory = new ItemFactory(dispatcher);
            Bridge = new WpdStorageProviderTests.BridgeStub { Devices = Devices };
            Bridge.Entries[("phone", "/Download")] = new("/Download", "Download", true, 0, null);
            Bridge.Entries[("phone", "/Download/Reports")] = new("/Download/Reports", "Reports", true, 0, null);
            Bridge.Entries[("phone", "/Download/note.txt")] = new("/Download/note.txt", "note.txt", false, 3, null);
            var provider = new WpdStorageProvider(Bridge);
            var storage = new StorageFacade([new LocalStorageProvider(), provider]);
            monitoring = new DriveMonitoringService(factory, () => []);
            Manager = new DriveManagerService(monitoring, dispatcher, storage, factory);
            var files = new FileManagerService([new WpdFileProviderAdapter(provider, factory)], storage);
            var selection = new ExplorerSelectionService(storage);
            ConstructorInfo constructor = typeof(FileExplorerModel).GetConstructors().Single();
            object?[] services = constructor.GetParameters().Select(parameter =>
                parameter.ParameterType == typeof(IFileManagerService) ? (object)files :
                parameter.ParameterType == typeof(IDriveManagerService) ? Manager :
                parameter.ParameterType == typeof(ISystemItemCreateService) ? factory :
                parameter.ParameterType == typeof(IStorageFacade) ? storage :
                parameter.ParameterType == typeof(ExplorerSelectionService) ? selection :
                parameter.ParameterType == typeof(ExplorerRefreshService) ? new ExplorerRefreshService(files, storage) :
                parameter.ParameterType == typeof(ExplorerArchiveService) ? new ExplorerArchiveService(storage,
                    DispatchProxy.Create<IProgressDialogService, PassiveProxy>(), DispatchProxy.Create<IWindowManager, PassiveProxy>(),
                    DispatchProxy.Create<IMessageService, PassiveProxy>()) :
                parameter.HasDefaultValue ? parameter.DefaultValue :
                DispatchProxy.Create(parameter.ParameterType, typeof(PassiveProxy))).ToArray();
            Model = (FileExplorerModel)constructor.Invoke(services);
            ViewModel = new FileExplorerViewModel(Model,
                DispatchProxy.Create<IFavoriteDirectoriesViewModel, PassiveProxy>(),
                DispatchProxy.Create<IFilePreviewViewModel, PassiveProxy>(),
                DispatchProxy.Create<IFileExplorerFlatViewService, PassiveProxy>(),
                DispatchProxy.Create<IMessageService, PassiveProxy>(),
                DispatchProxy.Create<IFilePropertiesService, PassiveProxy>(),
                DispatchProxy.Create<IWindowManager, PassiveProxy>(),
                new WindowContext(new Dictionary<string, object?>()), storage, selection);
        }

        public async Task OpenAsync(string path)
        {
            await Manager.RefreshAsync();
            Assert.True(await Model.NavigateAsync(WpdLocatorCodec.Encode("phone", path).ToString(),
                FileExplorerNavigationMode.Standard), Model.NavigationErrorMessage);
        }

        public void Close()
        {
            if(closed)
                return;
            closed = true;
            ViewModel.Closed.Execute(null);
        }

        public void Dispose()
        {
            Close();
            Manager.Dispose();
            monitoring.Dispose();
            CryptoBook.Properties.Settings.Default.LastDirectory_FileExplorer = previousDirectory;
        }
    }

    public class PassiveProxy: DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Type type = targetMethod!.ReturnType;
            if(type == typeof(Task))
                return Task.CompletedTask;
            if(type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
            {
                Type resultType = type.GenericTypeArguments[0];
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(resultType)
                    .Invoke(null, [resultType.IsValueType ? Activator.CreateInstance(resultType) : null]);
            }
            return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
        }
    }

    private sealed class ItemFactory(IDispatcherService dispatcher): ISystemItemCreateService
    {
        private readonly IDirectoryMonitoringService monitor = DispatchProxy.Create<IDirectoryMonitoringService, PassiveProxy>();
        private readonly ISystemItemSortService sort = new SystemItemSortService();
        public IDriveItem CreateRoot(string path) => new DriveItem(dispatcher, monitor, this, sort)
            { Name = path, FullPath = path, RootDirectory = path };
        public IDriveItem CreateRoot(StorageItemMetadata metadata)
        {
            IDriveItem item = CreateRoot(metadata.Location.ToString());
            Apply(item, metadata, null);
            return item;
        }
        public IDirectoryItem CreateDirectory(StorageItemMetadata metadata, ISystemItem parent)
        {
            var item = new DirectoryItem(dispatcher, monitor, this, sort);
            Apply(item, metadata, parent);
            return item;
        }
        public IFileItem CreateFile(StorageItemMetadata metadata, ISystemItem parent)
        {
            var item = new FileItem { Extension = System.IO.Path.GetExtension(metadata.Name) };
            Apply(item, metadata, parent);
            item.Name = System.IO.Path.GetFileNameWithoutExtension(metadata.Name);
            return item;
        }
        public IDirectoryItem CreateDirectory(string path, ISystemItem? parent) => throw new NotSupportedException();
        public IFileItem CreateFile(string path, ISystemItem? parent) => throw new NotSupportedException();
        private static void Apply(ISystemItem item, StorageItemMetadata metadata, ISystemItem? parent)
        {
            item.Name = metadata.Name;
            item.FullPath = metadata.Location.ToString();
            item.RootDirectory = parent?.RootDirectory ?? item.FullPath;
            item.Parent = parent;
            item.Capabilities = metadata.Capabilities;
            item.StatusText = metadata.StatusText;
        }
    }
}

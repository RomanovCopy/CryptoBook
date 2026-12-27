using CryptoBook.DTO;
using CryptoBook.Interfaces;
using CryptoBook.Models;
using CryptoBook.Security;
using CryptoBook.Services;
using CryptoBook.ViewModels;

using System.Reflection;
using System.Windows.Threading;

using Xunit;

namespace CryptoBook.Tests;

[Collection("Settings UI")]
public sealed class FileExplorerDeviceAvailabilityTests
{
    [WpfFact]
    public async Task AddressAndDocumentCommands_UseDisplayPathsAndKeepProviderLocations()
    {
        string file = WpdLocatorCodec.Encode("phone", "/Download/note.txt").ToString();
        using var explorer = new ExplorerFixture(file);
        await explorer.OpenAsync("/");
        var vm = explorer.ViewModel;
        var apply = Assert.IsAssignableFrom<IAsyncCommand>(vm.ApplyAddressCommand);
        int changes = 0;
        apply.CanExecuteChanged += (_, _) => changes++;
        vm.AddressText = " ";
        Assert.False(apply.CanExecute(null));
        Assert.True(changes > 0);
        vm.CancelAddressCommand.Execute(null);
        Assert.Equal("/", vm.AddressText);

        vm.AddressText = "/Download/Reports";
        Assert.Equal("/", vm.CurrentDisplayPath);
        await apply.ExecuteAsync();
        Assert.Equal(WpdLocatorCodec.Encode("phone", "/Download/Reports").ToString(), vm.CurrentPath);
        Assert.Equal("/Download/Reports", vm.CurrentDisplayPath);
        Assert.Equal(vm.CurrentDisplayPath, vm.AddressText);
        Assert.True(vm.CurrentDocumentCommand.CanExecute(null));
        await Assert.IsAssignableFrom<IAsyncCommand>(vm.CurrentDocumentCommand).ExecuteAsync();
        Assert.Equal("/Download", vm.AddressText);
        Assert.Equal(file, Assert.IsAssignableFrom<IFileItem>(vm.SelectedListItem).FullPath);
        await Assert.IsAssignableFrom<IAsyncCommand>(vm.UpCommand).ExecuteAsync();
        Assert.Equal("/", vm.CurrentDisplayPath);
        Assert.Null(vm.SelectedListItem);
        Assert.False(vm.UpCommand.CanExecute(null));
    }

    [WpfFact]
    public async Task AndroidAddressAndHistory_DistinguishCaseAndRecoverAfterAuthorization()
    {
        const string root = AndroidStorageProvider.SharedStorageRoot;
        var devices = new List<AndroidDeviceInfo> { new("device", "Phone", AndroidDeviceState.Online) };
        var bridge = new AndroidStorageProviderTests.BridgeStub
        {
            Devices = devices,
            Children = [new(root + "/Docs", "Docs", true, 0, null), new(root + "/docs", "docs", true, 0, null)]
        };
        using var explorer = new ExplorerFixture(androidBridge: bridge);
        var vm = explorer.ViewModel;
        await explorer.Navigation.RefreshDrivesAsync(default);
        string first = AndroidLocatorCodec.Encode("device", root + "/Docs").ToString();
        Assert.True(await explorer.Navigation.NavigateAsync(first, FileExplorerNavigationMode.Restore));
        vm.AddressText = root + "/docs";
        await Assert.IsAssignableFrom<IAsyncCommand>(vm.ApplyAddressCommand).ExecuteAsync();
        Assert.Equal(AndroidLocatorCodec.Encode("device", root + "/docs").ToString(), vm.CurrentPath);
        Assert.Equal("docs", vm.SelectedItem?.Name);
        await Assert.IsAssignableFrom<IAsyncCommand>(vm.BackCommand).ExecuteAsync();
        Assert.Equal(first, vm.CurrentPath);
        Assert.Equal("Docs", vm.SelectedItem?.Name);

        devices[0] = new("device", "Phone", AndroidDeviceState.Unauthorized);
        await explorer.Navigation.RefreshDrivesAsync(default);
        Assert.True(vm.IsCurrentDirectoryUnavailable);
        Assert.Equal(FileExplorerNavigationErrorKind.AccessDenied, vm.LastNavigationError);
        devices[0] = new("device", "Phone", AndroidDeviceState.Online);
        await explorer.Navigation.RefreshDrivesAsync(default);
        await Assert.IsAssignableFrom<IAsyncCommand>(vm.RetryNavigationCommand).ExecuteAsync();
        Assert.False(vm.IsCurrentDirectoryUnavailable);
        Assert.Equal(first, vm.CurrentPath);
        await Assert.IsAssignableFrom<IAsyncCommand>(vm.ForwardCommand).ExecuteAsync();
        Assert.Equal(root + "/docs", vm.CurrentDisplayPath);
    }

    [WpfFact]
    public async Task FailedLoad_PreservesCurrentDirectoryAndBothDirectionsOfHistory()
    {
        using var explorer = new ExplorerFixture();
        var vm = explorer.ViewModel;
        var back = Assert.IsAssignableFrom<IAsyncCommand>(vm.BackCommand);
        var forward = Assert.IsAssignableFrom<IAsyncCommand>(vm.ForwardCommand);
        int changes = 0;
        back.CanExecuteChanged += (_, _) => changes++;
        await explorer.OpenAsync("/");
        await explorer.OpenAsync("/Download");
        await explorer.OpenAsync("/Download/Reports");
        Assert.True(changes > 0);
        await back.ExecuteAsync();
        var selected = vm.SelectedItem;
        explorer.Bridge.BeforeBrowse = (_, _) => throw new UnauthorizedAccessException();
        await forward.ExecuteAsync();
        Assert.Equal(FileExplorerNavigationErrorKind.AccessDenied, vm.LastNavigationError);
        Assert.False(vm.IsCurrentDirectoryUnavailable);
        Assert.Equal("/Download", vm.AddressText);
        Assert.Same(selected, vm.SelectedItem);
        Assert.True(back.CanExecute(null));
        Assert.True(forward.CanExecute(null));

        explorer.Bridge.BeforeBrowse = null;
        await forward.ExecuteAsync();
        Assert.Equal("/Download/Reports", vm.CurrentDisplayPath);
        Assert.Null(vm.LastNavigationError);
        await back.ExecuteAsync();
        await back.ExecuteAsync();
        Assert.Equal("/", vm.CurrentDisplayPath);
        Assert.False(back.CanExecute(null));
    }

    [WpfFact]
    public async Task TreeSelection_QueuesTheLastClickAndIgnoresProgrammaticReselection()
    {
        using var explorer = new ExplorerFixture();
        await explorer.OpenAsync("/Download");
        var vm = explorer.ViewModel;
        var folder = Assert.IsAssignableFrom<IContainerSystemItem>(vm.SelectedItem);
        var reports = Assert.Single(folder.DirectoryChildren);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        explorer.Bridge.BrowsedPaths.Clear();
        explorer.Bridge.BeforeBrowse = (path, token) =>
        {
            if(path == "/Download/Reports") started.TrySetResult();
            return ready.Task.WaitAsync(token);
        };
        vm.PropertyChanged += (_, args) =>
        {
            if(args.PropertyName != nameof(vm.CurrentPath)) return;
            vm.TreeViewItemSelectedCommand.Execute(vm.SelectedItem);
            if(vm.CurrentPath == folder.FullPath) returned.TrySetResult();
        };

        vm.TreeViewItemSelectedCommand.Execute(reports);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.TreeViewItemSelectedCommand.Execute(folder);
        Assert.Equal(["/Download/Reports"], explorer.Bridge.BrowsedPaths);
        ready.SetResult();
        await returned.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        Assert.Same(folder, vm.SelectedItem);
        Assert.Equal(["/Download/Reports", "/Download"], explorer.Bridge.BrowsedPaths);
    }

    [WpfFact]
    public async Task DelayedTreeSelection_DoesNotUndoAddressNavigationOrChangeTheNextUpTarget()
    {
        using var explorer = new ExplorerFixture();
        await explorer.OpenAsync("/Download");
        var vm = explorer.ViewModel;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        explorer.Bridge.BrowsedPaths.Clear();
        explorer.Bridge.BeforeBrowse = (_, token) =>
        {
            started.TrySetResult();
            return ready.Task.WaitAsync(token);
        };
        vm.AddressText = "/Download/Reports";
        Task address = Assert.IsAssignableFrom<IAsyncCommand>(vm.ApplyAddressCommand).ExecuteAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.TreeViewItemSelectedCommand.Execute(vm.SelectedItem);
        Task up = Assert.IsAssignableFrom<IAsyncCommand>(vm.UpCommand).ExecuteAsync();
        Assert.False(up.IsCompleted);
        ready.SetResult();
        await Task.WhenAll(address, up).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("/Download", vm.CurrentDisplayPath);
        Assert.Equal(["/Download/Reports", "/Download"], explorer.Bridge.BrowsedPaths);
        await Assert.IsAssignableFrom<IAsyncCommand>(vm.BackCommand).ExecuteAsync();
        Assert.Equal("/Download/Reports", vm.CurrentDisplayPath);
    }

    [WpfFact]
    public async Task RestoreUnavailableDirectory_UsesFirstDriveAndClearsHistory()
    {
        using var explorer = new ExplorerFixture();
        await explorer.OpenAsync("/Download");
        await explorer.OpenAsync("/Download/Reports");
        CryptoBook.Properties.Settings.Default.LastDirectory_FileExplorer =
            WpdLocatorCodec.Encode("absent", "/Missing").ToString();
        await explorer.Navigation.RestoreLastDirectoryAsync(default);
        var vm = explorer.ViewModel;
        Assert.Same(Assert.Single(vm.GetDrives), vm.SelectedItem);
        Assert.Equal("/", vm.CurrentDisplayPath);
        Assert.Null(vm.LastNavigationError);
        Assert.False(vm.BackCommand.CanExecute(null));
        Assert.False(vm.ForwardCommand.CanExecute(null));
    }

    [WpfFact]
    public async Task ClosingWindow_CancelsActiveAndQueuedNavigationEvenIfProviderReturnsLate()
    {
        using var explorer = new ExplorerFixture();
        await explorer.OpenAsync("/Download");
        var vm = explorer.ViewModel;
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        explorer.Bridge.BrowsedPaths.Clear();
        explorer.Bridge.BeforeBrowse = (_, token) =>
        {
            started.TrySetResult(token);
            return ready.Task;
        };
        Task<bool> Navigate(string path) => explorer.Navigation.NavigateAsync(
            WpdLocatorCodec.Encode("phone", path).ToString(), FileExplorerNavigationMode.Standard);
        Task<bool> first = Navigate("/Download/Reports");
        var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task<bool> next = Navigate("/");
        explorer.Close();
        ready.SetResult();
        Assert.True(token.IsCancellationRequested);
        Assert.False(await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(await next.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(await Navigate("/"));
        Assert.Equal(["/Download/Reports"], explorer.Bridge.BrowsedPaths);
        Assert.Equal("/Download", vm.CurrentDisplayPath);
        Assert.Null(vm.LastNavigationError);
        Assert.False(vm.UpCommand.CanExecute(null));
        Assert.False(vm.ApplyAddressCommand.CanExecute(null));
    }

    [WpfFact]
    public Task OpenButton_DisablesOnDisconnectAndRecoversAfterRetry() => WpfTestApplication.RunAsync(async _ =>
    {
        using var explorer = new ExplorerFixture();
        await explorer.OpenAsync("/Download");
        var vm = explorer.ViewModel;
        var folder = Assert.Single(vm.ChildrenView.OfType<IContainerSystemItem>());
        var button = new System.Windows.Controls.Button { Command = vm.OpenCommand, CommandParameter = folder };
        Assert.True(button.IsEnabled);
        explorer.Devices.Clear();
        await explorer.Manager.RefreshAsync();
        Assert.False(button.IsEnabled);
        Assert.False(vm.ListViewItemDoubleClickCommand.CanExecute(folder));
        explorer.Devices.Add(new("phone", "Phone"));
        await explorer.Manager.RefreshAsync();
        Assert.False(button.IsEnabled);
        await Assert.IsAssignableFrom<IAsyncCommand>(vm.RetryNavigationCommand).ExecuteAsync();
        Assert.True(button.IsEnabled);
        await Assert.IsAssignableFrom<IAsyncCommand>(vm.ListViewItemDoubleClickCommand)
            .ExecuteAsync(Assert.Single(vm.ChildrenView.OfType<IContainerSystemItem>()));
        Assert.Equal("/Download/Reports", vm.CurrentDisplayPath);
    });

    [WpfFact]
    public async Task DeviceMedia_OpenAndPickerUseLoadedFolderWithoutAnotherDeviceScan()
    {
        MediaCatalogSelection? catalog = null;
        var workspace = DispatchProxy.Create<IWorkspaceFileOpenService, FileExplorerProgressTests.PassiveProxy>();
        ((FileExplorerProgressTests.PassiveProxy)workspace).Handler = (method, args) =>
        {
            if(method.Name != nameof(IWorkspaceFileOpenService.OpenAsync)) return null;
            catalog = (MediaCatalogSelection?)args![1];
            return Task.FromResult(WorkspaceFileOpenResult.Cancel());
        };
        using var explorer = new ExplorerFixture(workspace: workspace);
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
        await Assert.IsAssignableFrom<IAsyncCommand>(explorer.ViewModel.OpenCommand).ExecuteAsync(photo);
        Assert.NotNull(catalog);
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
        Assert.True(explorer.ViewModel.RetryNavigationCommand.CanExecute(null));
        Assert.False(explorer.ViewModel.CopyCommand.CanExecute(new[] { file }));
        Assert.Empty(explorer.Model.SelectedItemsSnapshot);

        explorer.Devices.Add(new("phone", "Phone"));
        await explorer.Manager.RefreshAsync();
        Assert.True(explorer.Model.IsCurrentDirectoryUnavailable);
        await Assert.IsAssignableFrom<IAsyncCommand>(explorer.ViewModel.RetryNavigationCommand).ExecuteAsync();
        Assert.Equal(path, explorer.ViewModel.CurrentDisplayPath);
        Assert.False(explorer.Model.IsCurrentDirectoryUnavailable);
        Assert.False(explorer.ViewModel.RetryNavigationCommand.CanExecute(null));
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
        Assert.True(explorer.ViewModel.RetryNavigationCommand.CanExecute(null));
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

        await root.ClearChildrenAsync();
        root.Capabilities = StorageProviderCapabilities.None;
        explorer.Devices.Clear();
        await explorer.Manager.RefreshAsync();

        Assert.False(explorer.Model.IsCurrentDirectoryUnavailable);
    }

    internal sealed class ExplorerFixture: IDisposable
    {
        private readonly DriveMonitoringService monitoring;
        private readonly string previousDirectory = CryptoBook.Properties.Settings.Default.LastDirectory_FileExplorer;
        private bool closed;
        public List<WpdDeviceInfo> Devices { get; } = [new("phone", "Phone")];
        public WpdStorageProviderTests.BridgeStub Bridge { get; }
        public DriveManagerService Manager { get; }
        public FileExplorerModel Model { get; }
        public ExplorerNavigationService Navigation { get; }
        public FileExplorerViewModel ViewModel { get; }

        public ExplorerFixture(string? documentPath = null, IAndroidStorageBridge? androidBridge = null,
            IWorkspaceFileOpenService? workspace = null)
        {
            var dispatcher = new WpfDispatcherService(Dispatcher.CurrentDispatcher);
            var factory = new ItemFactory(dispatcher);
            Bridge = new WpdStorageProviderTests.BridgeStub { Devices = Devices };
            Bridge.Entries[("phone", "/Download")] = new("/Download", "Download", true, 0, null);
            Bridge.Entries[("phone", "/Download/Reports")] = new("/Download/Reports", "Reports", true, 0, null);
            Bridge.Entries[("phone", "/Download/note.txt")] = new("/Download/note.txt", "note.txt", false, 3, null);
            var provider = new WpdStorageProvider(Bridge);
            var android = new AndroidStorageProvider(androidBridge ?? new AndroidStorageProviderTests.BridgeStub());
            var storage = new StorageFacade([new LocalStorageProvider(), provider, android]);
            monitoring = new DriveMonitoringService(factory, () => []);
            Manager = new DriveManagerService(monitoring, dispatcher, storage, factory);
            var files = new FileManagerService([new WpdFileProviderAdapter(provider, factory),
                new AndroidFileProviderAdapter(android, factory)], storage);
            var selection = new ExplorerSelectionService(storage);
            var display = new StoragePathDisplayService(storage);
            var coordinator = DispatchProxy.Create<IFileOperationCoordinator, PassiveProxy>();
            var refresh = new ExplorerRefreshService(files, storage, coordinator);
            var messages = DispatchProxy.Create<IMessageService, PassiveProxy>();
            var progress = DispatchProxy.Create<IProgressDialogService, PassiveProxy>();
            var windows = DispatchProxy.Create<IWindowManager, PassiveProxy>();
            var archives = new ExplorerArchiveService(storage, progress, windows, messages);
            var document = DispatchProxy.Create<IDocumentSession, PassiveProxy>();
            ((PassiveProxy)document).FilePath = documentPath;
            var local = new LocalFileSystemFacade();
            Model = new FileExplorerModel(Manager, selection, archives, windows);
            var view = new ExplorerViewSynchronizationService(Model, refresh, storage, windows,
                DispatchProxy.Create<IViewRenderSynchronizationService, PassiveProxy>());
            Navigation = new ExplorerNavigationService(Manager, storage, local, display,
                refresh, archives, factory, document, messages, Model, view);
            var open = new ExplorerItemOpenService(Navigation, archives,
                workspace ?? DispatchProxy.Create<IWorkspaceFileOpenService, PassiveProxy>(),
                DispatchProxy.Create<IFileLauncherService, PassiveProxy>(), messages);
            var folders = DispatchProxy.Create<IFolderPickerService, PassiveProxy>();
            var dialogs = new ExplorerFileSecurityDialogs(windows, folders,
                DispatchProxy.Create<ITextInputService, PassiveProxy>(), messages, storage, local, display);
            var security = new ExplorerFileSecurityService(view, refresh, dialogs,
                DispatchProxy.Create<IFileSecurityService, PassiveProxy>(), DispatchProxy.Create<IDecryptionExportService, PassiveProxy>(),
                DispatchProxy.Create<IKeyProvider, PassiveProxy>(), progress, messages, storage, local, files);
            var links = new ExplorerDocumentLinkService(document, DispatchProxy.Create<IPinnedDocumentService, PassiveProxy>(),
                DispatchProxy.Create<IRecentDocumentService, PassiveProxy>(), storage, view, messages);
            var operations = new ExplorerFileOperationService(view, refresh, Navigation, links, coordinator,
                storage, new FileClipboardService(storage), DispatchProxy.Create<ITextClipboardService, PassiveProxy>(),
                folders, messages);
            var edit = new ExplorerItemEditService(view, archives, links, refresh, files, storage, local, factory, windows, messages);
            ViewModel = new FileExplorerViewModel(Model,
                DispatchProxy.Create<IFavoriteDirectoriesViewModel, PassiveProxy>(),
                DispatchProxy.Create<IFilePreviewViewModel, PassiveProxy>(),
                DispatchProxy.Create<IFileExplorerFlatViewService, PassiveProxy>(),
                messages,
                DispatchProxy.Create<IFilePropertiesService, PassiveProxy>(),
                windows, new WindowContext(new Dictionary<string, object?>()), storage, selection, Navigation, security,
                operations, edit, open, view);
        }

        public async Task OpenAsync(string path)
        {
            await Manager.RefreshAsync();
            Assert.True(await Navigation.NavigateAsync(WpdLocatorCodec.Encode("phone", path).ToString(),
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
        public string? FilePath { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if(targetMethod?.Name == "get_FilePath") return FilePath;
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

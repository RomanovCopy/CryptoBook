using Autofac;

using CryptoBook.DTO;
using CryptoBook.Interfaces;
using CryptoBook.Models;
using CryptoBook.Security;
using CryptoBook.Services;
using CryptoBook.Validation;
using CryptoBook.ViewModels;

using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows.Threading;

using Xunit;

namespace CryptoBook.Tests;

[Collection("Settings UI")]
public sealed class FileExplorerProgressTests
{
    public FileExplorerProgressTests() => MemorySettingsProvider.Install();

    [WpfFact]
    public async Task RefreshCommand_AwaitsTheUpdatedContainerAndFlatList()
    {
        using var explorer = new ExplorerFixture();
        await explorer.LoadAsync();
        string added = Path.Combine(explorer.Path, "new.txt");
        File.WriteAllText(added, "test");
        explorer.FlatView.GateNextScan = true;
        var refresh = Assert.IsAssignableFrom<IAsyncCommand>(explorer.ViewModel.RefreshCommand);

        Task pending = refresh.ExecuteAsync();
        await explorer.FlatView.ScanStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(pending.IsCompleted);
        Assert.False(refresh.CanExecute(explorer.Root));
        Assert.Contains(explorer.Root.Children, item => item.FullPath == added);
        Assert.DoesNotContain(explorer.ViewModel.ChildrenView.Cast<IFileItem>(), item => item.FullPath == added);

        explorer.FlatView.ReleaseScan.TrySetResult();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(refresh.CanExecute(explorer.Root));
        var file = Assert.Single(explorer.ViewModel.ChildrenView.Cast<IFileItem>(), item => item.FullPath == added);
        await Assert.IsAssignableFrom<IAsyncCommand>(explorer.ViewModel.OpenCommand).ExecuteAsync(file);
        Assert.Equal(added, explorer.Catalog?.SelectedPath);
        Assert.Equal(Directory.GetFiles(explorer.Path).Order(), explorer.Catalog!.FilePaths.Order());
    }

    [WpfTheory]
    [InlineData(ClipboardOperationKind.Copy, "Explorer.CopyError")]
    [InlineData(ClipboardOperationKind.Move, "Explorer.MoveError")]
    public async Task ArchivePasteFailure_UsesTheRequestedOperationTitle(ClipboardOperationKind operation, string expectedKey)
    {
        var coordinator = Stub<IFileOperationCoordinator>((method, _) => method.Name == "TransferAsync"
            ? throw new IOException("archive transfer failed") : null);
        using var explorer = new ExplorerFixture(coordinator);
        explorer.Clipboard = new ClipboardData { SourcePaths = ["archive://session/file.txt"], Operation = operation };
        await Assert.IsAssignableFrom<IAsyncCommand>(explorer.ViewModel.PasteCommand).ExecuteAsync();
        var message = await explorer.MessageRaised.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(CryptoBook.Infrastructure.LocalizationManager.GetString(expectedKey), message.Title);
        Assert.Equal("archive transfer failed", message.Message);
    }

    [WpfFact]
    public async Task ProgressReports_BurstAppliesLatestValueBeforeCompletion()
    {
        using var scope = new ContainerBuilder().Build();
        var viewModel = new ProgressViewModel(scope);
        viewModel.Prepare("test");
        var reporter = new ProgressDialogService.DispatcherProgressReporter(
            Dispatcher.CurrentDispatcher, viewModel,
            new StoragePathDisplayService(new StorageFacade([new LocalStorageProvider()])));
        int updates = 0;
        viewModel.PropertyChanged += (_, e) =>
        {
            if(e.PropertyName == nameof(ProgressViewModel.Progress))
                updates++;
        };

        Task.Run(() =>
        {
            for(int index = 1; index <= 10_000; index++)
                reporter.Report(index / 10_000.0, $"file-{index}");
        }).GetAwaiter().GetResult();
        await reporter.CompleteAsync();
        reporter.Report(0, "late report");
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);

        Assert.Equal(100, viewModel.Progress);
        Assert.Equal("file-10000", viewModel.StatusMessage);
        Assert.Equal(1, updates);
    }

    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delete_FlatListFinishesBeforeProgressCloses(bool cancel)
    {
        using var explorer = new ExplorerFixture();
        await explorer.LoadAsync();
        explorer.FlatView.GateNextScan = true;
        explorer.Recycle.CancelAfter = cancel ? 75 : int.MaxValue;
        ISystemItem[] selection = explorer.Root.Children.ToArray();

        Task deletion = Assert.IsAssignableFrom<IAsyncCommand>(explorer.ViewModel.DeleteCommand).ExecuteAsync(selection);
        await explorer.FlatView.ScanStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(explorer.Progress.Active);
        Assert.False(explorer.Progress.Completed.Task.IsCompleted);
        explorer.FlatView.ReleaseScan.TrySetResult();
        await explorer.Progress.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await deletion.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(explorer.Progress.Error);
        Assert.False(explorer.Progress.Active);
        string[] expected = Directory.GetFiles(explorer.Path);
        Assert.Equal(cancel ? 125 : 0, expected.Length);
        Assert.Equal(expected.Order(), explorer.Root.Children.Select(item => item.FullPath).Order());
        Assert.Equal(expected.Order(), explorer.ViewModel.ChildrenView.Cast<ISystemItem>().Select(item => item.FullPath).Order());
        if(cancel)
        {
            var file = explorer.ViewModel.ChildrenView.Cast<IFileItem>().First();
            await Assert.IsAssignableFrom<IAsyncCommand>(explorer.ViewModel.OpenCommand).ExecuteAsync(file);
            Assert.Equal(expected.Order(), explorer.Catalog!.FilePaths.Order());
        }
        Assert.Contains(explorer.Progress.Messages, message => message ==
            CryptoBook.Infrastructure.LocalizationManager.GetString("Explorer.RefreshingAfterOperation"));
    }

    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EncryptionFailure_RefreshesPartialResultWhileProgressIsOpen(bool cancel)
    {
        using var explorer = new ExplorerFixture();
        await explorer.LoadAsync();
        explorer.FlatView.GateNextScan = true;
        explorer.EncryptAction = (items, token) =>
        {
            foreach(ISystemItem item in items.Take(75))
                File.Move(item.FullPath, item.FullPath + ".cbook");
            if(cancel)
            {
                explorer.Progress.Cancellation.Cancel();
                return Task.FromCanceled<FileOperationBatchResult>(token);
            }
            return Task.FromException<FileOperationBatchResult>(new IOException("simulated partial failure"));
        };

        var encrypt = Assert.IsAssignableFrom<IAsyncCommand>(explorer.ViewModel.EncryptCommand);
        Task pending = encrypt.ExecuteAsync(explorer.Root.Children.ToArray());
        await explorer.FlatView.ScanStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(pending.IsCompleted);
        Assert.True(explorer.Progress.Active);
        explorer.FlatView.ReleaseScan.TrySetResult();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.NotNull(explorer.Progress.Error);
        Assert.Equal(cancel, explorer.Progress.Error is OperationCanceledException);
        string[] expected = Directory.GetFiles(explorer.Path);
        Assert.Equal(75, expected.Count(path => path.EndsWith(".cbook")));
        Assert.Equal(expected.Order(), explorer.ViewModel.ChildrenView.Cast<ISystemItem>().Select(item => item.FullPath).Order());
        Assert.Equal(expected.Order(), explorer.Root.Children.Select(item => item.FullPath).Order());
    }

    [WpfFact]
    public async Task ClosingDuringProtectedCopy_CancelsOnlyThatCommandAndSkipsTheResultDialog()
    {
        using var explorer = new ExplorerFixture();
        await explorer.LoadAsync();
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        explorer.ProtectedCopyAction = async (_, _, token) =>
        {
            started.TrySetResult(token);
            await Task.Delay(Timeout.Infinite, token);
            return new FileOperationBatchResult([], 0, 0, false, false);
        };
        var copy = Assert.IsAssignableFrom<IAsyncCommand>(explorer.ViewModel.CreateProtectedCopyCommand);
        var item = explorer.Root.Children[0];
        Task pending = copy.ExecuteAsync(item);
        var operation = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(copy.CanExecute(item));
        explorer.ViewModel.Closed.Execute(null);
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(operation.IsCancellationRequested);
        Assert.False(explorer.Progress.Cancellation.IsCancellationRequested);
        Assert.False(copy.CanExecute(item));
        Assert.False(explorer.MessageRaised.Task.IsCompleted);
    }

    [WpfFact]
    public async Task ProtectedCopy_LocalFolderIsEnabledAndPromptsForDestination()
    {
        using var explorer = new ExplorerFixture();
        var folder = new DirectoryItem(new WpfDispatcherService(Dispatcher.CurrentDispatcher),
            Stub<IDirectoryMonitoringService>(), Stub<ISystemItemCreateService>(), new SystemItemSortService())
        {
            FullPath = explorer.Path, Name = "source",
            Capabilities = StorageProviderCapabilities.Encrypt
        };
        var called = new TaskCompletionSource<(IReadOnlyList<ISystemItem> Items, string Destination)>();
        explorer.ProtectedCopyAction = (items, destination, _) =>
        {
            called.SetResult((items, destination));
            return Task.FromResult(new FileOperationBatchResult([], 0, 0, false, false));
        };
        explorer.PickedDirectory = System.IO.Path.Combine(explorer.Path, "copies");

        Assert.True(explorer.ViewModel.CreateProtectedCopyCommand.CanExecute(new[] { folder }));
        Assert.False(explorer.ViewModel.CreateProtectedCopyCommand.CanExecute(new[] { explorer.Root }));
        await Assert.IsAssignableFrom<IAsyncCommand>(explorer.ViewModel.CreateProtectedCopyCommand)
            .ExecuteAsync(new[] { folder });
        var request = await called.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await explorer.Progress.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Same(folder, Assert.Single(request.Items));
        Assert.Equal(explorer.PickedDirectory, request.Destination);
        Assert.Equal(1, explorer.FolderPickCount);
        Assert.Null(explorer.Progress.Error);

        folder.FullPath = WpdLocatorCodec.Encode("phone", "/Download").ToString();
        Assert.False(explorer.ViewModel.CreateProtectedCopyCommand.CanExecute(new[] { folder }));
    }

    private sealed class ExplorerFixture: IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CryptoBook.Tests", Guid.NewGuid().ToString("N"));
        public FileExplorerModel Model { get; }
        public MediaCatalogSelection? Catalog { get; private set; }
        public FileExplorerViewModel ViewModel { get; }
        public DriveItem Root { get; }
        public ProgressStub Progress { get; } = new();
        public RecycleStub Recycle { get; }
        public FlatViewStub FlatView { get; }
        public Func<IReadOnlyList<ISystemItem>, CancellationToken, Task<FileOperationBatchResult>>? EncryptAction { get; set; }
        public Func<IReadOnlyList<ISystemItem>, string, CancellationToken, Task<FileOperationBatchResult>>? ProtectedCopyAction { get; set; }
        public string? PickedDirectory { get; set; }
        public int FolderPickCount { get; private set; }
        public ClipboardData Clipboard { get; set; } = new();
        public TaskCompletionSource<(string Title, string Message)> MessageRaised { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly IFileManagerService files;

        public ExplorerFixture(IFileOperationCoordinator? coordinatorOverride = null)
        {
            Directory.CreateDirectory(Path);
            for(int index = 0; index < 200; index++)
                File.WriteAllText(System.IO.Path.Combine(Path, $"file-{index:D4}.txt"), "test");
            var dispatcher = new WpfDispatcherService(Dispatcher.CurrentDispatcher);
            Root = new DriveItem(dispatcher, Stub<IDirectoryMonitoringService>(),
                Stub<ISystemItemCreateService>(), new SystemItemSortService())
            {
                FullPath = Path, RootDirectory = Path, IsLoaded = true,
                Capabilities = StorageProviderCapabilities.Read | StorageProviderCapabilities.Write |
                    StorageProviderCapabilities.Delete | StorageProviderCapabilities.Encrypt
            };
            files = Stub<IFileManagerService>((method, _) => method.Name == "BrowseAsync"
                ? Task.FromResult(ReadFiles()) : null);
            FlatView = new FlatViewStub(ReadFiles);
            Recycle = new RecycleStub(Progress.Cancellation, FlatView);
            var storage = new StorageFacade([new LocalStorageProvider()]);
            var coordinator = coordinatorOverride ?? new FileOperationCoordinator(files, Progress,
                Stub<IFileConflictResolver>(), storage, recycleBin: Recycle);
            var drives = new ReadOnlyObservableCollection<IDriveItem>(new ObservableCollection<IDriveItem> { Root });
            var driveManager = Stub<IDriveManagerService>((method, _) => method.Name == "get_WritableDrives" ? drives : null);
            var clipboard = Stub<IFileClipboardService>((method, _) => method.Name == "GetData" ? Clipboard : null);
            var keys = Stub<IKeyProvider>((method, _) => method.Name == "get_HasKey" ? true : null);
            var folders = Stub<IFolderPickerService>((method, _) =>
            {
                if(method.Name != "PickFolderAsync") return null;
                FolderPickCount++;
                return Task.FromResult(PickedDirectory);
            });
            var fileSecurity = Stub<IFileSecurityService>((method, args) => method.Name switch
            {
                "EncryptAsync" when args![0] is IReadOnlyList<ISystemItem> items =>
                    EncryptAction!(items, (CancellationToken)args[^1]!),
                "CreateProtectedCopiesAsync" => ProtectedCopyAction!(
                    (IReadOnlyList<ISystemItem>)args![0]!, (string)args[1]!, (CancellationToken)args[^1]!),
                _ => null
            });
            var messages = Stub<IMessageService>((method, args) =>
            {
                if(method.Name == "ShowMessage")
                {
                    MessageRaised.TrySetResult(((string)args![0]!, (string)args[1]!));
                    return Task.FromResult(Guid.NewGuid());
                }
                return method.Name == "ShowConfirmation" ? true : null;
            });
            var windows = Stub<IWindowManager>();
            var document = Stub<IDocumentSession>();
            var factory = Stub<ISystemItemCreateService>();
            var local = new LocalFileSystemFacade();
            var display = new StoragePathDisplayService(storage);
            var selection = new ExplorerSelectionService(storage);
            var refresh = new ExplorerRefreshService(files, storage, coordinator);
            var archives = new ExplorerArchiveService(storage, Progress, windows, messages);
            Model = new FileExplorerModel(driveManager, selection, archives, windows);
            var view = new ExplorerViewSynchronizationService(Model, refresh, storage, windows,
                Stub<IViewRenderSynchronizationService>());
            var navigation = new ExplorerNavigationService(driveManager, storage, local, display, refresh,
                archives, factory, document, messages, Model, view);
            var workspace = Stub<IWorkspaceFileOpenService>((method, args) =>
            {
                if(method.Name != nameof(IWorkspaceFileOpenService.OpenAsync)) return null;
                Catalog = (MediaCatalogSelection?)args![1];
                return Task.FromResult(WorkspaceFileOpenResult.Cancel());
            });
            var open = new ExplorerItemOpenService(navigation, archives, workspace, Stub<IFileLauncherService>(), messages);
            ((IExplorerNavigationHost)Model).ShowDirectory(Root, Path, Path, null);

            var dialogs = new ExplorerFileSecurityDialogs(windows, folders, Stub<ITextInputService>(), messages, storage, local, display);
            var security = new ExplorerFileSecurityService(view, refresh, dialogs, fileSecurity,
                Stub<IDecryptionExportService>(), keys, Progress, messages, storage, local, files);
            var links = new ExplorerDocumentLinkService(document, Stub<IPinnedDocumentService>(),
                Stub<IRecentDocumentService>(), storage, view, messages);
            var operations = new ExplorerFileOperationService(view, refresh, navigation, links, coordinator,
                storage, clipboard, Stub<ITextClipboardService>(), folders, messages);
            var edit = new ExplorerItemEditService(view, archives, links, refresh, files, storage, local, factory, windows, messages);
            ViewModel = new FileExplorerViewModel(Model,
                Stub<IFavoriteDirectoriesViewModel>(), Stub<IFilePreviewViewModel>(), FlatView,
                messages, Stub<IFilePropertiesService>(), windows, new WindowContext(new Dictionary<string, object?>()),
                storage, selection, navigation, security, operations, edit, open, view);
        }

        private List<ISystemItem> ReadFiles() => Directory.GetFiles(Path).Select(path => (ISystemItem)new FileItem
        {
            Name = System.IO.Path.GetFileName(path), FullPath = path, Parent = Root,
            Extension = ".txt", Capabilities = Root.Capabilities | StorageProviderCapabilities.OpenExternally
        }).ToList();

        public async Task LoadAsync()
        {
            await Root.AddChildAsync(ReadFiles(), item => item.FullPath);
            ViewModel.IsFlatViewEnabled = true;
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Assert.Equal(200, ViewModel.ChildrenView.Cast<ISystemItem>().Count());
        }

        public void Dispose()
        {
            FlatView.ReleaseScan.TrySetResult();
            ViewModel.Closed.Execute(null);
            Progress.Cancellation.Dispose();
            Directory.Delete(Path, recursive: true);
        }
    }

    private sealed class FlatViewStub(Func<List<ISystemItem>> readFiles): IFileExplorerFlatViewService
    {
        public event EventHandler? FilesChanged;
        public bool GateNextScan { get; set; }
        public TaskCompletionSource ScanStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseScan { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<FileExplorerFlatScanResult> ScanAsync(string rootPath, bool includeHidden, CancellationToken cancellationToken = default)
        {
            if(GateNextScan)
            {
                GateNextScan = false;
                ScanStarted.TrySetResult();
                await ReleaseScan.Task.WaitAsync(cancellationToken);
            }
            return new(readFiles().OfType<IFileItem>().ToArray(), 0);
        }
        public void NotifyChanged() => FilesChanged?.Invoke(this, EventArgs.Empty);
        public void StartMonitoring(string rootPath) { }
        public void StopMonitoring() { }
        public void Dispose() { }
    }

    private sealed class RecycleStub(CancellationTokenSource cancellation, FlatViewStub flatView): IRecycleBinService
    {
        public int CancelAfter { get; set; } = int.MaxValue;
        private int count;
        public Task<FileOperationResult> RecycleAsync(string path, CancellationToken cancellationToken = default)
        {
            File.Delete(path);
            flatView.NotifyChanged();
            if(++count == CancelAfter)
                cancellation.Cancel();
            return Task.FromResult(FileOperationResult.Ok());
        }
    }

    private sealed class ProgressStub: IProgressDialogService, IProgressReporter
    {
        public CancellationTokenSource Cancellation { get; } = new();
        public bool Active { get; private set; }
        public Exception? Error { get; private set; }
        public List<string?> Messages { get; } = [];
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<T> RunAsync<T>(string operationName, Func<IProgressReporter, CancellationToken, Task<T>> operation)
        {
            Active = true;
            try { return await operation(this, Cancellation.Token); }
            catch(Exception exception) { Error = exception; throw; }
            finally { Active = false; Completed.TrySetResult(); }
        }
        public void Report(double? value, string? currentInfo = null) => Messages.Add(currentInfo);
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?>? handler = null) where T: class
    {
        T proxy = DispatchProxy.Create<T, PassiveProxy>();
        ((PassiveProxy)(object)proxy).Handler = handler;
        return proxy;
    }

    public class PassiveProxy: DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?>? Handler { get; set; }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            object? handled = Handler?.Invoke(targetMethod!, args);
            if(handled is not null)
                return handled;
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
}

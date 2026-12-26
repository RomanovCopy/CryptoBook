using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Services;
using CryptoBook.Views;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace CryptoBook.Models
{
    public class FileExplorerModel: ViewModelBase, IFileExplorerModel, IExplorerNavigationHost, IExplorerOperationHost
    {
        public event Func<Task>? ViewRefreshRequested;
        private readonly ExplorerNavigationService _navigation;
        private readonly StoragePathDisplayService _display;
        private readonly IFileManagerService _fileManagerService;
        private readonly ExplorerRefreshService _refresh;
        private readonly IStorageFacade _storage;
        private readonly ILocalFileSystemFacade _localFiles;
        private readonly IWindowManager _windowManager;
        private readonly IFileClipboardService _fileClipboardService;
        private readonly IFolderPickerService _folderPickerService;
        private readonly IMessageService _messageService;
        private readonly ISystemItemCreateService _systemItemCreateService;
        private readonly IViewRenderSynchronizationService _viewRenderSynchronizationService;
        private readonly IFileOperationCoordinator _fileOperationCoordinator;
        private readonly IWorkspaceFileOpenService _fileOpenService;
        private readonly IFileLauncherService _fileLauncherService;
        private readonly IDocumentSession _documentSession;
        private readonly IPinnedDocumentService _pinnedDocumentService;
        private readonly IRecentDocumentService? _recentDocumentService;
        private readonly ExplorerArchiveService _archives;
        public IReadOnlyList<IContainerSystemItem> ArchiveDirectories => _archives.Directories;
        private bool _closed;
        private bool _hasPendingRecovery;
        private bool _isRestoringFiles;

        private CancellationTokenSource _cancellationTokenSource = new();

        public double WindowWidth { get => _windowWidth; set => SetProperty(ref _windowWidth, value); }
        private double _windowWidth;
        public double WindowHeight { get => _windowHeight; set => SetProperty(ref _windowHeight, value); }
        private double _windowHeight;
        public double WindowTop { get => _windowTop; set => SetProperty(ref _windowTop, value); }
        private double _windowTop;
        public double WindowLeft { get => _windowLeft; set => SetProperty(ref _windowLeft, value); }
        private double _windowLeft;
        public WindowState WindowState { get => _windowState; set => SetProperty(ref _windowState, value); }
        private WindowState _windowState;
        public double LeftColumnPercent { get => _leftColumnPercent; set => SetProperty(ref _leftColumnPercent, value); }
        private double _leftColumnPercent;
        public double RightColumnPercent { get => _rightColumnPercent; set => SetProperty(ref _rightColumnPercent, value); }
        private double _rightColumnPercent;
        public Guid WindowId { get => _windowId; private set => SetProperty(ref _windowId, value); }
        private Guid _windowId;
        public bool IsHiddenFilesVisible { get => _isHiddenFilesVisible; set => SetProperty(ref _isHiddenFilesVisible, value); }
        private bool _isHiddenFilesVisible;
        public bool IsFlatViewEnabled
        {
            get => _isFlatViewEnabled;
            set => SetProperty(ref _isFlatViewEnabled, value);
        }
        private bool _isFlatViewEnabled;
        public ISystemItem? SelectedItem { get => _selectedItem; set => SetProperty(ref _selectedItem, value); }
        private ISystemItem? _selectedItem;
        public ISystemItem? SelectedListItem { get => _selectedListItem; set => SetProperty(ref _selectedListItem, value); }
        private ISystemItem? _selectedListItem;
        private readonly ExplorerSelectionService _selection;
        public IReadOnlyList<ISystemItem> SelectedItemsSnapshot
        {
            get => _selection.Items;
            set
            {
                if(_selection.SetItems(value))
                    OnPropertyChanged();
            }
        }
        public IReadOnlyList<string> FlatFilePathsSnapshot
        {
            get => _flatFilePathsSnapshot;
            set => _flatFilePathsSnapshot = value?.ToArray() ?? Array.Empty<string>();
        }
        private IReadOnlyList<string> _flatFilePathsSnapshot =
            Array.Empty<string>();
        public string CurrentPath { get => _currentPath; private set => SetProperty(ref _currentPath, value); }
        private string _currentPath = string.Empty;
        public string CurrentDisplayPath => _display.FormatPath(CurrentPath);
        public string AddressText { get => _addressText; set => SetProperty(ref _addressText, value); }
        private string _addressText = string.Empty;
        public bool IsCurrentDirectoryUnavailable
        {
            get => _isCurrentDirectoryUnavailable;
            private set
            {
                if(SetProperty(ref _isCurrentDirectoryUnavailable, value))
                    System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            }
        }
        private bool _isCurrentDirectoryUnavailable;
        public FileExplorerNavigationErrorKind? LastNavigationError
        {
            get => _lastNavigationError;
            private set => SetProperty(ref _lastNavigationError, value);
        }
        private FileExplorerNavigationErrorKind? _lastNavigationError;
        public string NavigationErrorMessage
        {
            get => _navigationErrorMessage;
            private set => SetProperty(ref _navigationErrorMessage, value);
        }
        private string _navigationErrorMessage = string.Empty;
        public ReadOnlyObservableCollection<IDriveItem> GetDrives => _navigation.Drives;
        private string _lastItemName;


        public FileExplorerModel(
            IFileManagerService? fileManagerService,
            ExplorerNavigationService navigation,
            StoragePathDisplayService display,
            ExplorerSelectionService selection,
            ExplorerRefreshService refresh,
            ExplorerArchiveService archives,
            IWindowManager? windowManager,
            IFileClipboardService fileClipboardService,
            IFolderPickerService folderPickerService,
            IMessageService messageService,
            ISystemItemCreateService systemItemCreateService,
            IViewRenderSynchronizationService viewRenderSynchronizationService,
            IFileOperationCoordinator fileOperationCoordinator,
            IWorkspaceFileOpenService fileOpenService,
            IFileLauncherService fileLauncherService,
            IDocumentSession documentSession,
            IPinnedDocumentService pinnedDocumentService,
            IRecentDocumentService? recentDocumentService = null,
            IStorageFacade? storageFacade = null,
            ILocalFileSystemFacade? localFileSystem = null)
        {
            WindowId = Guid.NewGuid();
            _selection = selection ?? throw new ArgumentNullException(nameof(selection));
            _refresh = refresh ?? throw new ArgumentNullException(nameof(refresh));
            _archives = archives ?? throw new ArgumentNullException(nameof(archives));
            _fileManagerService = fileManagerService ?? throw new ArgumentNullException(nameof(fileManagerService));
            _storage = storageFacade ?? new StorageFacade([new LocalStorageProvider()]);
            _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
            _display = display ?? throw new ArgumentNullException(nameof(display));
            _localFiles = localFileSystem ?? new LocalFileSystemFacade();
            _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
            _messageService = messageService ?? throw new ArgumentNullException(nameof(messageService));
            _fileClipboardService = fileClipboardService ?? throw new ArgumentNullException(nameof(fileClipboardService));
            _folderPickerService = folderPickerService ?? throw new ArgumentNullException(nameof(folderPickerService));
            _systemItemCreateService = systemItemCreateService ?? throw new ArgumentNullException(nameof(systemItemCreateService));
            _viewRenderSynchronizationService = viewRenderSynchronizationService ?? throw new ArgumentNullException(nameof(viewRenderSynchronizationService));
            _fileOperationCoordinator = fileOperationCoordinator ?? throw new ArgumentNullException(nameof(fileOperationCoordinator));
            _fileOpenService = fileOpenService ?? throw new ArgumentNullException(nameof(fileOpenService));
            _fileLauncherService = fileLauncherService ?? throw new ArgumentNullException(nameof(fileLauncherService));
            _documentSession = documentSession ?? throw new ArgumentNullException(nameof(documentSession));
            _pinnedDocumentService = pinnedDocumentService ?? throw new ArgumentNullException(nameof(pinnedDocumentService));
            _recentDocumentService = recentDocumentService;
            _navigation.Attach(this);
        }

        public Task RefreshDrivesAsync(CancellationToken cancellationToken = default) =>
            _navigation.RefreshDrivesAsync(cancellationToken);

        public Task RestoreLastDirectoryAsync(CancellationToken cancellationToken = default) =>
            _navigation.RestoreLastDirectoryAsync(cancellationToken);

        public Task<bool> NavigateAsync(string path, FileExplorerNavigationMode mode, CancellationToken cancellationToken = default) =>
            _navigation.NavigateAsync(path, mode, cancellationToken);

        public Task<bool> OpenArchiveAsync(string path, CancellationToken cancellationToken = default) =>
            _navigation.OpenArchiveAsync(path, cancellationToken);

        public Task RefreshAsync(IContainerSystemItem container, CancellationToken cancellationToken = default) =>
            _navigation.RefreshAsync(container, cancellationToken);

        void IExplorerNavigationHost.ShowDirectory(IContainerSystemItem directory, string path, string address, ISystemItem? selectedFile)
        {
            if(ArchiveStorageProvider.IsArchive(directory.Location))
                IsFlatViewEnabled = false;
            if(SelectedItem is IContainerSystemItem previous && !ReferenceEquals(previous, directory))
                previous.IsSelected = false;

            SelectedItem = directory;
            SelectedListItem = null;
            SelectedItemsSnapshot = [];
            CurrentPath = path;
            _hasPendingRecovery = false;
            AddressText = address;
            SetNavigationError(null, string.Empty, false);
            directory.IsSelected = true;
            directory.IsExpanded = true;
            SelectedListItem = selectedFile;
        }

        void IExplorerNavigationHost.SetNavigationError(FileExplorerNavigationErrorKind? kind, string message, bool unavailable) =>
            SetNavigationError(kind, message, unavailable);

        private void SetNavigationError(FileExplorerNavigationErrorKind? kind, string message, bool unavailable)
        {
            LastNavigationError = kind;
            NavigationErrorMessage = message;
            IsCurrentDirectoryUnavailable = unavailable;
            if(unavailable)
            {
                SelectedListItem = null;
                SelectedItemsSnapshot = [];
            }
        }

        void IExplorerNavigationHost.NotifyArchiveDirectoriesChanged() => OnPropertyChanged(nameof(ArchiveDirectories));

        Task IExplorerNavigationHost.RefreshRecoveryAvailabilityAsync(CancellationToken token) =>
            RefreshRecoveryAvailabilityAsync(token);

        public bool CanExecute_PasteCommand(object? obj)
        {
            if(!IsCurrentDirectoryUnavailable &&
               !string.IsNullOrEmpty(CurrentPath) &&
               SelectedItem is ISystemItem target &&
               FileExplorerSelectionPolicy.Supports(target, StorageProviderCapabilities.Write))
            {
                return _fileClipboardService.GetData().SourcePaths.Count > 0;
            }
            return false;
        }
        public bool CanExecute_SortedCommand(object? obj)
        {
            return !IsCurrentDirectoryUnavailable &&
            obj is string name && !string.IsNullOrWhiteSpace(name) &&
            SelectedItem is IContainerSystemItem item && item.Children.Count > 1;
        }
        public bool CanExecute_CreateFileCommand(object? obj)
        {
            return !IsCurrentDirectoryUnavailable &&
                SelectedItem is IContainerSystemItem container &&
                !ArchiveStorageProvider.IsArchive(container.Location) &&
                FileExplorerSelectionPolicy.Supports(container, StorageProviderCapabilities.Write);
        }
        public bool CanExecute_CreateDirectoryCommand(object? obj)
        {
            return !IsCurrentDirectoryUnavailable &&
                SelectedItem is IContainerSystemItem container &&
                FileExplorerSelectionPolicy.Supports(container, StorageProviderCapabilities.CreateContainer);
        }
        public bool CanExecute_RenameCommand(object? obj)
        {
            return obj is not null;
        }
        public bool CanExecute_DropCommand(object? obj)
        {
            if(obj is not FileDropRequest request ||
               request.SourcePaths.Count == 0 ||
               string.IsNullOrWhiteSpace(request.DestinationDirectory))
            {
                return false;
            }

            try
            {
                foreach(string sourcePath in request.SourcePaths)
                {
                    StorageLocation source = _storage.Resolve(sourcePath);
                    StorageLocation destination = _storage.Resolve(
                        request.DestinationDirectory);
                    if(_storage.AreEquivalent(source, destination) ||
                       _storage.IsDescendant(source, destination))
                        return false;
                }

                return true;
            }
            catch
            {
                return false;
            }
        }
        public bool CanExecute_CancelRenameCommand(object? obj)
        {
            return obj is ISystemItem item && item.IsEditing;
        }
        public bool CanExecute_ListViewSelectionChangedCommand(object? obj)
        {
            return obj is not null;
        }
        public bool CanExecute_WindowSizeChanged(object? obj)
        {
            return true;
        }


        public async void Execute_OpenCommand(object? obj)
        {
            ISystemItem? item = _selection.GetSingleItem(obj);
            if(item is null)
                return;

            await OpenSelectionAsync(item);
        }

        public async void Execute_OpenWithCommand(object? obj)
        {
            if(IsCurrentDirectoryUnavailable ||
                _selection.GetOpenWithFile(obj) is not { } file)
                return;

            try
            {
                WorkspaceFileOpenResult result = await _fileOpenService
                    .OpenWithAsync(
                        file.FullPath,
                        _cancellationTokenSource.Token);
                if(result.Cancelled || result.Success)
                    return;

                await _messageService.ShowMessage(
                    LocalizationManager.GetString("Explorer.FileOpenError"),
                    result.Error);
            }
            catch(OperationCanceledException)
            {
            }
            catch(Exception ex)
            {
                await _messageService.ShowMessage(
                    LocalizationManager.GetString("Explorer.FileOpenError"),
                    LocalizationManager.Format(
                        "Explorer.FileOpenFailed",
                        file.Name,
                        Environment.NewLine,
                        ex.Message));
            }
        }

        public async Task OpenFolderWithAsync(string path, string verb)
        {
            if(_closed || IsCurrentDirectoryUnavailable)
                return;

            LaunchResult result = _fileLauncherService.OpenFolderWith(path, verb);
            if(!result.Success)
            {
                await _messageService.ShowMessage(
                    LocalizationManager.GetString("Explorer.FileOpenError"),
                    result.Error);
            }
        }

        public async void Execute_RevealInExplorerCommand(object? obj)
        {
            ISystemItem? item = _selection.GetSingleItem(obj);
            if(item is null)
                return;

            LaunchResult result = _fileLauncherService.RevealInExplorer(item.FullPath);
            if(!result.Success)
            {
                await _messageService.ShowMessage(
                    LocalizationManager.GetString("Explorer.FileOpenError"),
                    result.Error);
            }
        }

        public async void Execute_CopyPathCommand(object? obj)
        {
            IReadOnlyList<ISystemItem> items = _selection.Resolve(obj).TopLevel;
            if(items.Count == 0)
                return;

            try
            {
                System.Windows.Clipboard.SetText(string.Join(
                    Environment.NewLine,
                    items.Select(item => item.FullPath)));
            }
            catch(Exception ex)
            {
                await _messageService.ShowMessage(
                    LocalizationManager.GetString("Explorer.CopyPathError"),
                    ex.Message);
            }
        }

        public void Execute_CutCommand(object? obj)
        {
            var selection = _selection.Resolve(obj);
            if(!IsCurrentDirectoryUnavailable && selection.CanCut)
                _fileClipboardService.SetOperationItems(selection.OperationItems, ClipboardOperationKind.Move);
        }

        public void Execute_CopyCommand(object? obj)
        {
            var selection = _selection.Resolve(obj);
            if(!IsCurrentDirectoryUnavailable && selection.CanCopy)
                _fileClipboardService.SetOperationItems(selection.OperationItems, ClipboardOperationKind.Copy);
        }
        public async void Execute_PasteCommand(object? obj)
        {
            ClipboardData clipboard = _fileClipboardService.GetData();
            if(!string.IsNullOrEmpty(CurrentPath) && !clipboard.IsEmpty)
            {
                try
                {
                    string destinationDirectory = CurrentPath;
                    FileTransferKind operation = clipboard.Operation == ClipboardOperationKind.Copy
                        ? FileTransferKind.Copy
                        : FileTransferKind.Move;
                    FileOperationBatchResult result = await _fileOperationCoordinator.TransferAsync(
                        clipboard.SourcePaths,
                        destinationDirectory,
                        operation,
                        synchronizeViewAsync: () => RefreshOperationContainersAsync(
                            clipboard.SourcePaths, destinationDirectory));
                    if(result.Failure is not null)
                    {
                        await _messageService.ShowMessage(
                            LocalizationManager.GetString(
                                operation == FileTransferKind.Copy
                                    ? "Explorer.CopyError"
                                    : "Explorer.MoveError"),
                            result.Failure.ErrorMessage);
                    }

                    if(operation == FileTransferKind.Move && result.Success)
                        _fileClipboardService.Clear();
                }
                catch(OperationCanceledException)
                {
                }
                catch(Exception ex)
                {
                    _ = await _messageService.ShowMessage(
                        LocalizationManager.GetString(clipboard.Operation == ClipboardOperationKind.Copy
                            ? "Explorer.CopyError" : "Explorer.MoveError"),
                        ex.Message);
                }
            } else
            {
                throw new ArgumentException("Invalid argument for PasteCommand", nameof(obj));
            }
        }
        public async void Execute_DeleteCommand(object? obj)
        {
            var selection = _selection.Resolve(obj);
            if(IsCurrentDirectoryUnavailable || !selection.CanDelete) return;
            var items = selection.OperationItems;

            string? warningKey = FileExplorerSelectionPolicy.GetDeletionWarningKey(items);
            if(warningKey is not null)
            {
                Guid confirmationId = await _messageService.ShowMessage(
                    LocalizationManager.GetString(warningKey == "Archive.DeleteWarning"
                        ? "Archive.DeleteTitle" : "Explorer.PermanentDeleteTitle"),
                    LocalizationManager.GetString(warningKey),
                    true);
                if(!_messageService.ShowConfirmation(confirmationId))
                    return;
            }

            try
            {
                FileOperationBatchResult result = await _fileOperationCoordinator.DeleteAsync(
                    items.Select(item => item.FullPath),
                    synchronizeViewAsync: () => RefreshOperationContainersAsync(
                        items.Select(item => item.FullPath), null),
                    prepareLocalDeletionAsync: _navigation.ReleaseForDeletionAsync);
                if(result.Failure is not null)
                {
                    await _messageService.ShowMessage(
                        LocalizationManager.GetString("Explorer.DeleteError"),
                        result.Failure.ErrorMessage);
                }
                else if(result.Canceled && result.HasPartialChanges)
                {
                    await _messageService.ShowMessage(
                        LocalizationManager.GetString("Explorer.DeleteCanceledTitle"),
                        LocalizationManager.GetString(items.All(item => ArchiveStorageProvider.IsArchive(item.Location))
                            ? "Archive.DeleteCanceledPartial"
                            : items.All(item => item.Location.IsLocal) && result.PermanentlyDeletedCount == 0
                                ? "Explorer.RecycleCanceledPartial" : "Explorer.DeleteCanceledPartial"));
                }

            }
            catch(OperationCanceledException)
            {
            }
            catch(Exception ex)
            {
                await _messageService.ShowMessage(
                    LocalizationManager.GetString("Explorer.DeleteError"),
                    ex.Message);
            }
        }
        public bool CanExecute_RestoreFilesCommand(object? obj) =>
            _hasPendingRecovery && !_isRestoringFiles && !IsCurrentDirectoryUnavailable && !string.IsNullOrWhiteSpace(CurrentPath) &&
            _storage.Resolve(CurrentPath).IsLocal;

        public async void Execute_RestoreFilesCommand(object? obj)
        {
            if(!CanExecute_RestoreFilesCommand(obj)) return;
            string directory = CurrentPath;
            _isRestoringFiles = true;
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            try
            {
                Guid id = await _messageService.ShowMessage(
                    LocalizationManager.GetString("Explorer.RestoreFiles"),
                    LocalizationManager.GetString("Explorer.RestoreFilesConfirmation"), true);
                if(!_messageService.ShowConfirmation(id)) return;
                FileOperationBatchResult result = await _fileOperationCoordinator.RestoreAsync(directory);
                if(_documentSession.FilePath is { } current && result.RestoredPaths.TryGetValue(current, out string? target))
                    _documentSession.Rename(target);
                await _pinnedDocumentService.UpdatePathsAsync(result.RestoredPaths);
                if(_recentDocumentService is not null)
                    await _recentDocumentService.UpdatePathsAsync(result.RestoredPaths);
                await RefreshOperationContainersAsync([directory], directory);
                await _messageService.ShowMessage(LocalizationManager.GetString("Explorer.RestoreFiles"),
                    result.Failure?.ErrorMessage ?? LocalizationManager.GetString("Explorer.RestoreFilesDone"));
            }
            catch(Exception e)
            {
                await _messageService.ShowMessage(LocalizationManager.GetString("Explorer.RestoreFiles"), e.Message);
            }
            finally
            {
                _isRestoringFiles = false;
                await RefreshRecoveryAvailabilityAsync(CancellationToken.None);
            }
        }

        private async Task RefreshRecoveryAvailabilityAsync(CancellationToken token)
        {
            string directory = CurrentPath;
            bool available = false;
            try
            {
                if(!string.IsNullOrWhiteSpace(directory) && !IsCurrentDirectoryUnavailable &&
                    _storage.Resolve(directory).IsLocal)
                    available = await _fileOperationCoordinator.HasRecoveryAsync(directory, token);
            }
            catch(OperationCanceledException) { return; }
            catch(Exception e) { Debug.WriteLine(e); }
            if(_closed || token.IsCancellationRequested || !_storage.PathsEqual(directory, CurrentPath)) return;
            _hasPendingRecovery = available;
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
        public async void Execute_SortedCommand(object? obj)
        {
            if(obj is string name && !string.IsNullOrWhiteSpace(name) && SelectedItem is IContainerSystemItem container)
            {
                if(Enum.TryParse<SystemItemSortType>(name, ignoreCase: true, out SystemItemSortType result))
                {
                    var fileOperationResult = await container.SortingAsync(result);
                    if(fileOperationResult.Success)
                        return;
                    _ = await _messageService.ShowMessage(
                        LocalizationManager.GetString("Explorer.SortError"),
                        fileOperationResult.ErrorMessage);
                } else
                {
                    Console.WriteLine("Не удалось распознать");
                    _ = await _messageService.ShowMessage(
                        LocalizationManager.GetString("Explorer.SortError"),
                        LocalizationManager.GetString(
                            "Explorer.UnknownSortColumn"));
                }
            }
        }
        public void Execute_CreateFileCommand(object? obj)
        {
            var id = _windowManager.CreateWindow<NewFileDialog>();
            _windowManager.ShowWindow(id);
            Execute_SortedCommand("Name");
        }
        public async void Execute_CreateDirectoryCommand(object? obj)
        {
            if(SelectedItem is not IContainerSystemItem container)
                return;

            var dialogId = _windowManager.CreateWindow<DirectoryNameDialog>();
            _windowManager.ShowWindowDialog(dialogId);

            string? directoryName = _windowManager.GetResult<string?>(dialogId)?.Trim();
            if(directoryName is null)
                return;

            if(!TryValidateDirectoryName(directoryName, out string validationError))
            {
                _ = await _messageService.ShowMessage(
                    LocalizationManager.GetString(
                        "Explorer.CreateDirectoryError"),
                    validationError);
                return;
            }

            StorageLocation directoryLocation = _storage.GetChild(
                _storage.Resolve(container.FullPath),
                directoryName);
            string directoryPath = _storage.Format(directoryLocation);
            if(await _storage.GetMetadataAsync(directoryLocation) is not null)
            {
                _ = await _messageService.ShowMessage(
                    LocalizationManager.GetString(
                        "Explorer.CreateDirectoryError"),
                    LocalizationManager.Format(
                        "Explorer.ItemAlreadyExists",
                        directoryName));
                return;
            }

            FileOperationResult? result = ArchiveStorageProvider.IsArchive(directoryLocation) && _archives.IsAvailable
                ? await _archives.CreateDirectoryAsync(directoryLocation, _cancellationTokenSource.Token)
                : await _fileManagerService.CreateDirectoryAsync(container.FullPath, directoryName, CancellationToken.None);
            if(result is null) return;

            if(!result.Success)
            {
                _ = await _messageService.ShowMessage(
                    LocalizationManager.GetString(
                        "Explorer.CreateDirectoryError"),
                    result.ErrorMessage);
                return;
            }

            // После успешного создания на диске добавляем представление в текущий контейнер.
            StorageItemMetadata metadata = await _storage.GetMetadataAsync(
                directoryLocation) ?? new StorageItemMetadata(
                    directoryLocation,
                    directoryName,
                    StorageItemKind.Container,
                    Capabilities: _storage.GetCapabilities(directoryLocation));
            var directoryItem = _systemItemCreateService.CreateDirectory(metadata, container);
            await container.AddChildAsync([directoryItem], _refresh.ItemComparisonKey, CancellationToken.None);
            await container.SortingAsync( SystemItemSortType.Name, 0, CancellationToken.None);
        }
        public async void Execute_RenameClickCommand(object? obj)
        {
            if(_selection.GetSingleItem(obj) is ISystemItem systemItem &&
               systemItem is not IDriveItem)
            {
                if(!IsFlatViewEnabled &&
                   systemItem.Parent is IContainerSystemItem parent &&
                   !ReferenceEquals(SelectedItem, parent))
                {
                    bool navigated = await NavigateAsync(
                        parent.FullPath,
                        FileExplorerNavigationMode.Standard);
                    if(!navigated)
                        return;

                    SelectedListItem = systemItem;
                    SelectedItemsSnapshot = [systemItem];
                }

                systemItem.IsEditing = true;
                _lastItemName = systemItem.Name;
            }
        }
        public async void Execute_RenameCommand(object? obj)
        {
            if(obj is ISystemItem systemItem)
            {
                if(!systemItem.IsEditing)
                    return;
                if(string.IsNullOrWhiteSpace(systemItem.Name))
                {
                    systemItem.Name = _lastItemName;
                    return;
                }
                //выполняем переименование
                string oldPath = systemItem.FullPath;
                string newName = systemItem is IFileItem fileToRename
                    ? FileNameValidation.RenameFile(systemItem.Name, fileToRename.Extension)
                    : systemItem.Name;
                if(FileNameValidation.Validate(newName) is { } nameError)
                {
                    await _messageService.ShowMessage(LocalizationManager.GetString("Explorer.RenameError"), nameError);
                    systemItem.Name = _lastItemName;
                    return;
                }
                StorageLocation? directory = _storage.GetParent(
                    _storage.Resolve(oldPath));
                string? newPath = directory is null
                    ? null
                    : _storage.Format(_storage.GetChild(
                        directory.Value,
                        newName));
                var res = ArchiveStorageProvider.IsArchive(systemItem.Location) && _archives.IsAvailable
                    ? await _archives.RenameAsync(systemItem.Location, newName, _cancellationTokenSource.Token)
                    : await _fileManagerService.RenameAsync(oldPath, newName, CancellationToken.None);
                if(res is null)
                {
                    systemItem.Name = _lastItemName;
                    systemItem.IsEditing = false;
                    return;
                }
                if(res.Success)
                {
                    if(!string.IsNullOrWhiteSpace(newPath))
                        systemItem.FullPath = newPath;
                    if(systemItem is IFileItem renamedFile)
                    {
                        renamedFile.Name = _localFiles.GetNameWithoutExtension(newName);
                        renamedFile.Extension = _localFiles.GetExtension(newName);
                    }

                    if(res.Success && !string.IsNullOrWhiteSpace(newPath))
                        await SynchronizeRenamedDocumentAsync(oldPath, newPath);
                }
                if(!res.Success)
                {
                    _ = await _messageService.ShowMessage(
                        LocalizationManager.GetString(
                            "Explorer.RenameError"),
                        res.ErrorMessage);
                    systemItem.Name = _lastItemName;
                }
                systemItem.IsEditing = false;
            } else
            {
                throw new ArgumentException("Invalid argument for RenameCommand", nameof(obj));
            }
        }

        private async Task SynchronizeRenamedDocumentAsync(
            string oldPath,
            string newPath)
        {
            if(_storage.PathsEqual(_documentSession.FilePath, oldPath))
                _documentSession.Rename(newPath);

            try
            {
                await _pinnedDocumentService.UpdatePathAsync(
                    oldPath,
                    newPath,
                    CancellationToken.None);
                if(_recentDocumentService is not null)
                {
                    await _recentDocumentService.UpdatePathAsync(
                        oldPath,
                        newPath,
                        CancellationToken.None);
                }
            }
            catch(Exception exception)
            {
                Debug.WriteLine(exception);
                _ = await _messageService.ShowMessage(
                    LocalizationManager.GetString("Explorer.RenameError"),
                    LocalizationManager.GetString(
                        "DocumentLinks.RenameSyncFailed"));
            }
        }

        public async void Execute_MoveCommand(object? obj)
        {
            var selection = _selection.Resolve(obj);
            if(IsCurrentDirectoryUnavailable || !selection.CanMove)
                return;
            var items = selection.OperationItems;

            try
            {
                string? destinationDirectory = await _folderPickerService.PickFolderAsync(
                    items[0].Parent?.FullPath ?? _storage.GetParent(
                        items[0].Location)?.ToString(),
                    CancellationToken.None);
                if(string.IsNullOrWhiteSpace(destinationDirectory))
                    return;

                FileOperationBatchResult result = await _fileOperationCoordinator.TransferAsync(
                    items.Select(item => item.FullPath),
                    destinationDirectory,
                    FileTransferKind.Move,
                    synchronizeViewAsync: () => RefreshOperationContainersAsync(
                        items.Select(item => item.FullPath), destinationDirectory));
                if(result.Failure is not null)
                {
                    await _messageService.ShowMessage(
                        LocalizationManager.GetString("Explorer.MoveError"),
                        result.Failure.ErrorMessage);
                }

            } catch(OperationCanceledException)
            {
            } catch(Exception ex)
            {
                await _messageService.ShowMessage(
                    LocalizationManager.GetString("Explorer.MoveError"),
                    ex.Message);
            }
        }
        public async void Execute_CancelRenameCommand(object? obj)
        {
            var id = await _messageService.ShowMessage(
                LocalizationManager.GetString("Explorer.CancelOperation"),
                LocalizationManager.Format(
                    "Explorer.RenameCanceledConfirmation",
                    Environment.NewLine),
                true);
            if(obj is ISystemItem systemItem && _messageService.ShowConfirmation(id))
            {
                systemItem.Name = _lastItemName;
                systemItem.IsEditing = false;
            }
        }
        public async void Execute_ListViewItemDoubleClickCommand(object? obj)
        {
            ISystemItem? item = _selection.GetSingleItem(obj);
            if(item is not null)
                await OpenSelectionAsync(item);
        }

        private async Task OpenSelectionAsync(ISystemItem item)
        {
            try
            {
                switch(item)
                {
                    case IFileItem archive when _archives.IsAvailable &&
                        ArchivePathPolicy.IsSupportedArchive(archive.Name + archive.Extension):
                        await OpenArchiveAsync(archive.FullPath, _cancellationTokenSource.Token);
                        break;
                    case IContainerSystemItem container when FileExplorerSelectionPolicy.Supports(
                        container,
                        StorageProviderCapabilities.Browse):
                        await NavigateAsync(
                            container.FullPath,
                            FileExplorerNavigationMode.Standard);
                        break;
                    case IFileItem file when !file.IsEditing && ExplorerSelectionService.CanOpenFile(file):
                        await OpenFileAsync(file, _cancellationTokenSource.Token);
                        break;
                }
            }
            catch(OperationCanceledException)
            {
            }
            catch(Exception ex)
            {
                await _messageService.ShowMessage(
                    LocalizationManager.GetString("Explorer.FileOpenError"),
                    LocalizationManager.Format(
                        "Explorer.FileOpenFailed",
                        item.Name,
                        Environment.NewLine,
                        ex.Message));
            }
        }

        private async Task OpenFileAsync(IFileItem file, CancellationToken cancellationToken)
        {
            MediaCatalogSelection? mediaCatalog = IsFlatViewEnabled
                ? new MediaCatalogSelection(
                    file.FullPath,
                    FlatFilePathsSnapshot)
                : DeviceMediaService.CaptureFolder(file);
            WorkspaceFileOpenResult result = await _fileOpenService.OpenAsync(
                file.FullPath,
                mediaCatalog,
                cancellationToken);
            if(result.Cancelled)
                return;
            if(!result.Success)
            {
                _ = await _messageService.ShowMessage(
                    LocalizationManager.GetString("Explorer.FileOpenError"),
                    result.Error ?? LocalizationManager.Format(
                        "Explorer.OpenFileDefaultFailed",
                        file.Name));
                return;
            }

            if(!ArchiveStorageProvider.IsArchive(file.Location)) _windowManager.CloseWindow(WindowId);
        }
        public void Execute_ListViewSelectionChangedCommand(object? obj)
        {
        }
        public void Execute_WindowSizeChanged(object? obj)
        {
            OnPropertyChanged([nameof(LeftColumnPercent), nameof(RightColumnPercent)]);
        }
        public bool CanExecute_Close(object? obj)
        {
            return _windowManager.IsWindowOpen(WindowId);
        }
        public void Execute_Close(object? obj)
        {
            _navigation.Dispose();
            _cancellationTokenSource.Cancel();
            _windowManager.CloseWindow(WindowId);
        }
        public bool CanExecute_Loaded(object? obj)
        {
            return true;
        }
        public void Execute_Loaded(object? obj)
        {
            double savedHeight = Properties.Settings.Default.WindowHeight_FileExplorer;
            double savedWidth = Properties.Settings.Default.WindowWidth_FileExplorer;
            if(WindowLayoutDefaults.IsLegacyExplorerSize(savedWidth, savedHeight))
            {
                Rect placement = WindowLayoutDefaults.CreateExplorer(SystemParameters.WorkArea);
                WindowHeight = placement.Height;
                WindowWidth = placement.Width;
                WindowLeft = placement.Left;
                WindowTop = placement.Top;
            }
            else
            {
                WindowHeight = savedHeight;
                WindowWidth = savedWidth;
                WindowLeft = Properties.Settings.Default.WindowLeft_FileExplorer;
                WindowTop = Properties.Settings.Default.WindowTop_FileExplorer;
            }
            WindowState = Properties.Settings.Default.WindowState_FileExplorer;
            RightColumnPercent = Properties.Settings.Default.RightColumnPercent_FileExplorer;
            LeftColumnPercent = Properties.Settings.Default.LeftColumnPercent_FileExplorer;
            IsHiddenFilesVisible = Properties.Settings.Default.IsHiddenFilesVisible_FileExplorer;
        }
        public bool CanExecute_Closing(object? obj)
        {
            return true;
        }
        public void Execute_Closing(object? obj)
        {
            Properties.Settings.Default.WindowHeight_FileExplorer = WindowHeight;
            Properties.Settings.Default.WindowLeft_FileExplorer = WindowLeft;
            Properties.Settings.Default.WindowTop_FileExplorer = WindowTop;
            Properties.Settings.Default.WindowWidth_FileExplorer = WindowWidth;
            Properties.Settings.Default.WindowState_FileExplorer = WindowState;
            Properties.Settings.Default.RightColumnPercent_FileExplorer = RightColumnPercent;
            Properties.Settings.Default.LeftColumnPercent_FileExplorer = LeftColumnPercent;
            Properties.Settings.Default.IsHiddenFilesVisible_FileExplorer = IsHiddenFilesVisible;
            Properties.Settings.Default.Save();
        }
        public bool CanExecute_Closed(object? obj)
        {
            return true;
        }
        public void Execute_Closed(object? obj)
        {
            if(_closed) return;
            _closed = true;
            _navigation.Dispose();
            _selection.Dispose();
            _cancellationTokenSource.Cancel();
            _archives.Dispose();
            _cancellationTokenSource.Dispose();
        }

        private bool TryValidateDirectoryName(string name, out string error)
        {
            error = string.Empty;

            if(string.IsNullOrWhiteSpace(name))
            {
                error = LocalizationManager.GetString(
                    "Explorer.DirectoryNameEmpty");
                return false;
            }

            if(name is "." or ".." ||
               name.EndsWith(' ') ||
               name.EndsWith('.') ||
               !_localFiles.IsValidFileName(name))
            {
                error = LocalizationManager.GetString(
                    "Explorer.DirectoryNameInvalid");
                return false;
            }

            string baseName = name.Split('.')[0];
            string[] reservedNames =
            [
                "CON", "PRN", "AUX", "NUL",
                "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
            ];

            if(reservedNames.Contains(baseName, StringComparer.OrdinalIgnoreCase))
            {
                error = LocalizationManager.Format(
                    "Explorer.DirectoryNameReserved",
                    name);
                return false;
            }

            return true;
        }

        Task IExplorerNavigationHost.WaitForRenderAsync(CancellationToken token) => WaitForFileExplorerRenderAsync(token);

        private async Task WaitForFileExplorerRenderAsync(CancellationToken token)
        {
            Window? explorerWindow = _windowManager.FindHostWindow(WindowId)?.Window;
            if(explorerWindow is not { IsLoaded: true, IsVisible: true })
                return;

            await _viewRenderSynchronizationService.WaitForRenderAsync(
                explorerWindow,
                token);
        }

        bool IExplorerOperationHost.IsClosed => _closed;
        public IEnumerable<IContainerSystemItem> ExplorerRoots => GetDrives.Concat(ArchiveDirectories);

        private Task RefreshOperationContainersAsync(
            IEnumerable<string> sourcePaths,
            string? destinationDirectory) =>
            RefreshAffectedContainersAsync(
                _refresh.FindOperationContainers(ExplorerRoots, sourcePaths, destinationDirectory));

        public async Task RefreshAffectedContainersAsync(IReadOnlyList<IContainerSystemItem> containers)
        {
            if(_closed) return;
            // Отмена операции оставляет частичный результат. Обновление прерывает только закрытие окна.
            CancellationToken token = _cancellationTokenSource.Token;
            try
            {
                foreach(var container in containers)
                    await _refresh.RefreshAsync(container, IsHiddenFilesVisible, token);

                if(containers.Any(container => _storage.PathsEqual(container.FullPath, CurrentPath)))
                    await RefreshRecoveryAvailabilityAsync(token);

                if(ViewRefreshRequested is { } handlers)
                {
                    foreach(Func<Task> refresh in handlers.GetInvocationList())
                        await refresh();
                }
                token.ThrowIfCancellationRequested();
                await WaitForFileExplorerRenderAsync(token);
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested)
            {
            }
        }

        public async void Execute_DropCommand(object? obj)
        {
            if(obj is not FileDropRequest request)
                return;

            try
            {
                FileOperationBatchResult result = await _fileOperationCoordinator.TransferAsync(
                    request.SourcePaths,
                    request.DestinationDirectory,
                    request.Operation,
                    synchronizeViewAsync: () => RefreshOperationContainersAsync(
                        request.SourcePaths, request.DestinationDirectory));
                if(result.Failure is not null)
                {
                    await _messageService.ShowMessage(
                        LocalizationManager.GetString(
                            request.Operation == FileTransferKind.Copy
                                ? "Explorer.CopyError"
                                : "Explorer.MoveError"),
                        result.Failure.ErrorMessage);
                }

            }
            catch(OperationCanceledException)
            {
            }
            catch(Exception ex)
            {
                await _messageService.ShowMessage(
                    LocalizationManager.GetString("Explorer.FileOperationError"),
                    ex.Message);
            }
        }
    }
}

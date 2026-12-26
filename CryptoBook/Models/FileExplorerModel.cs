using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Properties;
using CryptoBook.Security;
using CryptoBook.Services;
using CryptoBook.Views;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace CryptoBook.Models
{
    public class FileExplorerModel: ViewModelBase, IFileExplorerModel, IExplorerNavigationHost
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
        private readonly ITextInputService _textInputService;
        private readonly IMessageService _messageService;
        private readonly IKeyProvider _keyProvider;
        private readonly IFileSecurityService _fileSecurityService;
        private readonly IDecryptionExportService _decryptionExportService;
        private readonly ISystemItemCreateService _systemItemCreateService;
        private readonly IProgressDialogService _progressDialogService;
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
            IKeyProvider keyProvider,
            IFileSecurityService fileSecurityService,
            IDecryptionExportService decryptionExportService,
            ISystemItemCreateService systemItemCreateService,
            IProgressDialogService progressDialogService,
            IViewRenderSynchronizationService viewRenderSynchronizationService,
            IFileOperationCoordinator fileOperationCoordinator,
            IWorkspaceFileOpenService fileOpenService,
            IFileLauncherService fileLauncherService,
            IDocumentSession documentSession,
            IPinnedDocumentService pinnedDocumentService,
            IRecentDocumentService? recentDocumentService = null,
            IStorageFacade? storageFacade = null,
            ILocalFileSystemFacade? localFileSystem = null,
            ITextInputService? textInputService = null)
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
            _textInputService = textInputService ?? new TextInputService(_windowManager);
            _messageService = messageService ?? throw new ArgumentNullException(nameof(messageService));
            _fileClipboardService = fileClipboardService ?? throw new ArgumentNullException(nameof(fileClipboardService));
            _folderPickerService = folderPickerService ?? throw new ArgumentNullException(nameof(folderPickerService));
            _keyProvider = keyProvider ?? throw new ArgumentNullException(nameof(keyProvider));
            _fileSecurityService = fileSecurityService ?? throw new ArgumentNullException(nameof(fileSecurityService));
            _decryptionExportService = decryptionExportService ?? throw new ArgumentNullException(nameof(decryptionExportService));
            _systemItemCreateService = systemItemCreateService ?? throw new ArgumentNullException(nameof(systemItemCreateService));
            _progressDialogService = progressDialogService ?? throw new ArgumentNullException(nameof(progressDialogService));
            _viewRenderSynchronizationService = viewRenderSynchronizationService ?? throw new ArgumentNullException(nameof(viewRenderSynchronizationService));
            _fileOperationCoordinator = fileOperationCoordinator ?? throw new ArgumentNullException(nameof(fileOperationCoordinator));
            _fileOpenService = fileOpenService ?? throw new ArgumentNullException(nameof(fileOpenService));
            _fileLauncherService = fileLauncherService ?? throw new ArgumentNullException(nameof(fileLauncherService));
            _documentSession = documentSession ?? throw new ArgumentNullException(nameof(documentSession));
            _pinnedDocumentService = pinnedDocumentService ?? throw new ArgumentNullException(nameof(pinnedDocumentService));
            _recentDocumentService = recentDocumentService;
            CleanupOrphanedDecryptionDirectories(
                GetDecryptionTemporaryRoot());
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
        public bool CanExecute_EncryptingKeyCommand(object? obj)
        {
            return true;
        }
        public bool CanExecute_DecryptCommand(object? obj) =>
            !IsCurrentDirectoryUnavailable && _keyProvider.HasKey && _selection.Resolve(obj).CanDecrypt;
        public bool CanExecute_CreateProtectedCopyCommand(object? obj) =>
            !IsCurrentDirectoryUnavailable && _keyProvider.HasKey && _selection.Resolve(obj).CanCreateProtectedCopy;
        public bool CanExecute_EncryptCommand(object? obj) =>
            !IsCurrentDirectoryUnavailable && _keyProvider.HasKey && _selection.Resolve(obj).CanEncrypt;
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
        public void Execute_EncryptingKeyCommand(object? obj)
        {
            var id = _windowManager.CreateWindow<KeyInputWindow>();
            _windowManager.ShowWindowDialog(id);
        }
        public async void Execute_CreateProtectedCopyCommand(object? obj)
        {
            var selection = _selection.Resolve(obj);
            if(IsCurrentDirectoryUnavailable || !_keyProvider.HasKey || !selection.CanCreateProtectedCopy)
                return;
            var items = selection.OperationItems;

            string errorTitle = LocalizationManager.GetString(
                "Explorer.EncryptionError");
            try
            {
                string? initialDirectory = _storage.GetParent(items[0].Location)
                    is StorageLocation parent ? _storage.Format(parent) : null;
                string? destinationDirectory = items.Count == 1 && items[0] is IFileItem
                    ? initialDirectory
                    : await _folderPickerService.PickFolderAsync(
                        initialDirectory,
                        CancellationToken.None);
                if(string.IsNullOrWhiteSpace(destinationDirectory))
                    return;

                FileOperationBatchResult result =
                    await RunAndRefreshAsync(
                        LocalizationManager.GetString(
                            "Explorer.CreatingProtectedCopies"),
                        (progress, token) => _fileSecurityService.CreateProtectedCopiesAsync(
                            items, destinationDirectory, progress, token),
                        () => RefreshOperationContainersAsync(
                            items.Select(item => item.FullPath), destinationDirectory));

                if(result.Canceled)
                    return;

                string message = LocalizationManager.Format(
                    "Explorer.ProtectedCopiesResult",
                    result.CompletedCount,
                    result.SkippedCount,
                    Environment.NewLine,
                    _display.FormatPath(destinationDirectory));
                if(!result.Success)
                {
                    string failures = string.Join(
                        Environment.NewLine + Environment.NewLine,
                        result.Results
                            .Where(item => !item.Success)
                            .Select(item => item.ErrorMessage));
                    message += Environment.NewLine + Environment.NewLine +
                        LocalizationManager.Format(
                            "Explorer.BatchOperationFailed",
                            Environment.NewLine,
                            failures);
                }

                await _messageService.ShowMessage(
                    result.Success
                        ? LocalizationManager.GetString(
                            "Explorer.ProtectedCopiesResultTitle")
                        : errorTitle,
                    message);
            }
            catch(OperationCanceledException)
            {
                // Отмена пользователем является штатным завершением операции.
            }
            catch(Exception ex)
            {
                await _messageService.ShowMessage(errorTitle, ex.Message);
            }
        }
        public async void Execute_EncryptCommand(object? obj)
        {
            await ExecuteFileSecurityCommandAsync(obj, decrypt: false);

        }
        public async void Execute_DecryptCommand(object? obj)
        {
            await ExecuteFileSecurityCommandAsync(obj, decrypt: true);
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

        private string? GetNewFilePath(string sourcePath)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                InitialDirectory = _localFiles.GetParent(sourcePath),
                FileName = _localFiles.GetNameWithoutExtension(sourcePath) +
                    "_" + LocalizationManager.GetString(
                        "Explorer.EncryptedSuffix"),
                DefaultExt = ".cbook",
                AddExtension = true,
                Filter = LocalizationManager.GetString(
                    "Explorer.CryptoBookFilesFilter"),
                FilterIndex = 1,
                OverwritePrompt = true,
                CheckPathExists = true,
                ValidateNames = true,
                Title = LocalizationManager.GetString(
                    "Explorer.SaveEncryptedTitle")
            };

            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        private async Task ExecuteFileSecurityCommandAsync(object? obj, bool decrypt)
        {
            string errorTitle = LocalizationManager.GetString(
                decrypt
                    ? "Explorer.DecryptionError"
                    : "Explorer.EncryptionError");

            try
            {
                var selection = _selection.Resolve(obj);
                if(selection.ContainsDrive)
                {
                    await _messageService.ShowMessage(
                        errorTitle,
                        LocalizationManager.GetString(
                            "Explorer.WholeDriveNotAllowed"));
                    return;
                }

                IReadOnlyList<ISystemItem> items = selection.OperationItems;
                if(items.Count == 0)
                    return;

                foreach(ISystemItem systemItem in items)
                {
                    if(systemItem is not IFileItem && systemItem is not IDirectoryItem)
                        return;

                    string sourcePath = systemItem.FullPath;
                    if(string.IsNullOrWhiteSpace(sourcePath) ||
                       (systemItem.Location.IsLocal
                           ? !_localFiles.Exists(sourcePath)
                           : await _storage.GetMetadataAsync(systemItem.Location) is null))
                    {
                        await _messageService.ShowMessage(
                            errorTitle,
                            LocalizationManager.GetString(
                                "Explorer.ItemDoesNotExist"));
                        return;
                    }
                }

                if(items.Count > 1)
                {
                    if(decrypt)
                    {
                        await ExecuteBatchDecryptionAsync(items, errorTitle);
                        return;
                    }

                    // Пакетная операция заменяет элементы на месте: единый Save As
                    // не может однозначно задать назначения для разных источников.
                    if(!await ConfirmBatchSourceReplacementAsync(items.Count, decrypt: false))
                        return;

                    FileOperationBatchResult batchResult = await RunAndRefreshAsync(
                        LocalizationManager.GetString(
                            decrypt
                                ? "Explorer.Decryption"
                                : "Explorer.Encryption"),
                        (progress, token) => _fileSecurityService.EncryptAsync(
                            items, progress, token),
                        () => RefreshFileSecurityItemsAsync(items));

                    if(batchResult.Canceled)
                        return;

                    if(!batchResult.Success)
                    {
                        string failures = string.Join(
                            Environment.NewLine + Environment.NewLine,
                            batchResult.Results
                                .Where(result => !result.Success)
                                .Select(result => result.ErrorMessage));
                        await _messageService.ShowMessage(
                            errorTitle,
                            LocalizationManager.Format(
                                "Explorer.BatchOperationFailed",
                                Environment.NewLine,
                                failures));
                        return;
                    }

                    return;
                }

                ISystemItem item = items[0];
                string itemPath = item.FullPath;
                if(decrypt && item is IFileItem &&
                   (IsCryptoBookContainer(item) || !item.Location.IsLocal))
                {
                    await ExecuteSingleFileDecryptionAsync(
                        item,
                        itemPath);
                    return;
                }

                (EncryptionTargetMode mode, string? targetPath) =
                    ResolveFileSecurityTarget(item, itemPath, decrypt);

                if(mode == EncryptionTargetMode.Cancels ||
                   string.IsNullOrWhiteSpace(targetPath))
                {
                    return;
                }

                if(!decrypt && !item.Location.IsLocal && mode == EncryptionTargetMode.SaveAs)
                {
                    targetPath = await GetNewEncryptedFilePathAsync(item);
                    if(string.IsNullOrWhiteSpace(targetPath))
                        return;
                }

                if(decrypt && mode == EncryptionTargetMode.SaveAs)
                {
                    await ExecuteDecryptionCopyAsync(item, itemPath, errorTitle);
                    return;
                }

                if(mode == EncryptionTargetMode.ReplaceSource &&
                   !await ConfirmSourceReplacementAsync(item, itemPath, decrypt))
                {
                    return;
                }

                FileOperationResult result = await RunAndRefreshAsync(
                    LocalizationManager.GetString(
                        decrypt
                            ? "Explorer.Decryption"
                            : "Explorer.Encryption"),
                    (progress, token) => decrypt
                            ? _fileSecurityService.DecryptAsync(
                                item,
                                targetPath,
                                mode,
                                progress,
                                token)
                            : _fileSecurityService.EncryptAsync(
                                item,
                                targetPath,
                                mode,
                                progress,
                                token),
                    () => RefreshFileSecurityItemsAsync([item], targetPath));

                if(!result.Success)
                {
                    await _messageService.ShowMessage(errorTitle, result.ErrorMessage);
                    return;
                }

            } catch(OperationCanceledException)
            {
                // Отмена пользователем является штатным завершением операции.
            } catch(Exception ex)
            {
                await _messageService.ShowMessage(errorTitle, ex.Message);
            }
        }

        private async Task ExecuteDecryptionCopyAsync(
            ISystemItem item,
            string sourcePath,
            string errorTitle)
        {
            if(item is IDirectoryItem)
            {
                string? destinationDirectory = await _folderPickerService
                    .PickFolderAsync(
                        _localFiles.GetParent(sourcePath),
                        CancellationToken.None);
                if(string.IsNullOrWhiteSpace(destinationDirectory))
                    return;

                FileOperationBatchResult directoryResult =
                    await RunAndRefreshAsync(
                        LocalizationManager.GetString(
                            "Explorer.Decryption"),
                        (progress, token) =>
                            _fileSecurityService.DecryptAsync(
                                [item],
                                destinationDirectory,
                                progress,
                                token),
                        () => RefreshFileSecurityItemsAsync([item], destinationDirectory: destinationDirectory));
                if(!directoryResult.Success)
                {
                    string failures = string.Join(
                        Environment.NewLine + Environment.NewLine,
                        directoryResult.Results
                            .Where(result => !result.Success)
                            .Select(result => result.ErrorMessage));
                    await _messageService.ShowMessage(
                        errorTitle,
                        LocalizationManager.Format(
                            "Explorer.BatchOperationFailed",
                            Environment.NewLine,
                            failures));
                }

                await ShowDecryptionSummaryAsync(directoryResult);
                return;
            }

            string temporaryDirectory = _localFiles.Combine(
                GetDecryptionTemporaryRoot(),
                $"{Environment.ProcessId}-{Guid.NewGuid():N}");
            _localFiles.EnsureDirectory(temporaryDirectory);

            try
            {
                FileOperationResult result =
                    await _progressDialogService.RunAsync(
                        LocalizationManager.GetString(
                            "Explorer.Decryption"),
                        (progress, token) =>
                            _fileSecurityService.DecryptAsync(
                                item,
                                _localFiles.Combine(
                                    temporaryDirectory,
                                    "payload"),
                                EncryptionTargetMode.SaveAs,
                                progress,
                                token));

                if(!result.Success ||
                   string.IsNullOrWhiteSpace(result.AffectedPath) ||
                   !_localFiles.FileExists(result.AffectedPath))
                {
                    await _messageService.ShowMessage(
                        errorTitle,
                        result.ErrorMessage ??
                            LocalizationManager.GetString(
                                "Security.DecryptionResultUnknown"));
                    return;
                }

                string? destinationPath = await GetNewDecryptedFilePathAsync(
                    sourcePath,
                    _localFiles.GetExtension(result.AffectedPath));
                if(string.IsNullOrWhiteSpace(destinationPath))
                    return;

                await RunAndRefreshAsync(
                    LocalizationManager.GetString(
                        "Explorer.SavingDecryptedCopy"),
                    async (progress, token) =>
                    {
                        await PublishDecryptedCopyAsync(
                            result.AffectedPath,
                            destinationPath,
                            progress,
                            token);
                        return true;
                    },
                    () => RefreshFileSecurityItemsAsync([item], destinationPath));
            }
            finally
            {
                TryDeleteDecryptionDirectory(temporaryDirectory);
            }
        }

        private async Task ExecuteSingleFileDecryptionAsync(
            ISystemItem item,
            string sourcePath)
        {
            await using PreparedDecryption prepared =
                await _progressDialogService.RunAsync(
                    LocalizationManager.GetString("Explorer.Decryption"),
                    (progress, token) => _decryptionExportService.PrepareAsync(
                        sourcePath,
                        progress,
                        token));

            IReadOnlyList<DecryptionOutputFormat> availableFormats =
                _decryptionExportService.GetAvailableFormats(
                    prepared.OriginalExtension);
            var context = new ReadOnlyDictionary<string, object?>(
                new Dictionary<string, object?>
                {
                    ["sourcePath"] = _display.FormatPath(sourcePath),
                    ["canReplaceSource"] = FileExplorerSelectionPolicy.Supports(item, StorageProviderCapabilities.Write) &&
                        FileExplorerSelectionPolicy.Supports(item, StorageProviderCapabilities.Delete),
                    ["originalExtension"] = prepared.OriginalExtension,
                    ["availableFormats"] = availableFormats,
                    ["defaultFormat"] = _decryptionExportService
                        .GetDefaultFormat(prepared.OriginalExtension)
                });
            Guid windowId = _windowManager.CreateWindow<
                DecryptionOptionsWindow>(context);
            _windowManager.ShowWindowDialog(windowId);
            DecryptionOptions? options =
                _windowManager.GetResult<DecryptionOptions>(windowId);
            if(options is null)
                return;

            if(options.TargetMode == EncryptionTargetMode.ReplaceSource)
            {
                if(!await ConfirmSourceReplacementAsync(
                    item,
                    sourcePath,
                    decrypt: true))
                {
                    return;
                }

                if(options.OutputFormat ==
                       DecryptionOutputFormat.PlainText &&
                   !await ConfirmPlainTextSourceReplacementAsync(sourcePath))
                {
                    return;
                }
            }

            string extension = _decryptionExportService.GetOutputExtension(
                prepared.OriginalExtension,
                options.OutputFormat);
            string? destinationPath = options.TargetMode switch
            {
                EncryptionTargetMode.SaveAs =>
                    await GetNewDecryptedFilePathAsync(
                        sourcePath,
                        extension,
                        item.Location.IsLocal ? null : item.Name),
                EncryptionTargetMode.ReplaceSource => _storage.Format(_storage.GetChild(
                    _storage.GetParent(item.Location) ??
                        throw new IOException(
                            LocalizationManager.Format(
                                "Security.SourceDirectoryUnknown",
                                sourcePath)),
                    (item.Location.IsLocal
                        ? _localFiles.GetNameWithoutExtension(sourcePath)
                        : item.Name) + extension)),
                _ => null
            };
            if(string.IsNullOrWhiteSpace(destinationPath))
                return;

            await RunAndRefreshAsync(
                LocalizationManager.GetString(
                    "Explorer.SavingDecryptedCopy"),
                (progress, token) => _decryptionExportService.PublishAsync(
                    prepared,
                    options,
                    destinationPath,
                    progress,
                    token),
                () => RefreshFileSecurityItemsAsync([item], destinationPath));
        }

        private async Task<bool> ConfirmPlainTextSourceReplacementAsync(
            string sourcePath)
        {
            Guid messageId = await _messageService.ShowMessage(
                LocalizationManager.GetString(
                    "DecryptionOptions.PlainTextReplaceTitle"),
                LocalizationManager.Format(
                    "DecryptionOptions.PlainTextReplaceConfirmation",
                    Environment.NewLine,
                    sourcePath),
                true);
            return _messageService.ShowConfirmation(messageId);
        }

        private bool IsCryptoBookContainer(ISystemItem item)
        {
            string extension = item.Location.IsLocal
                ? _localFiles.GetExtension(item.FullPath)
                : (item as IFileItem)?.Extension ?? string.Empty;
            return extension.Equals(
                ".cbook",
                StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(
                ".cbox",
                StringComparison.OrdinalIgnoreCase);
        }

        private string GetDecryptionTemporaryRoot() =>
            _localFiles.TemporaryPath("CryptoBook", "Decrypt");

        private void CleanupOrphanedDecryptionDirectories(
            string temporaryRoot)
        {
            foreach(string directory in _localFiles.EnumerateDirectories(temporaryRoot))
            {
                string name = _localFiles.GetName(directory);
                int separator = name.IndexOf('-');
                if(separator <= 0 ||
                   !int.TryParse(
                       name.AsSpan(0, separator),
                       out int processId) ||
                   IsProcessRunning(processId))
                {
                    continue;
                }

                TryDeleteDecryptionDirectory(directory);
            }
        }

        private static bool IsProcessRunning(int processId)
        {
            try
            {
                using Process process = Process.GetProcessById(processId);
                return !process.HasExited;
            }
            catch(ArgumentException)
            {
                return false;
            }
        }

        private void TryDeleteDecryptionDirectory(string path) =>
            _localFiles.DeleteDirectoryIfExists(path);

        private async Task PublishDecryptedCopyAsync(
            string sourcePath,
            string destinationPath,
            IProgressReporter? progress,
            CancellationToken cancellationToken)
        {
            StorageLocation destination = _storage.Resolve(destinationPath);
            if(!destination.IsLocal)
            {
                if(await _storage.GetMetadataAsync(destination, cancellationToken) is not null)
                    destination = await _storage.CreateUniqueLocationAsync(
                        destination,
                        isContainer: false,
                        cancellationToken);
                FileOperationResult result = await _fileManagerService.MoveAsync(
                    sourcePath,
                    _storage.Format(destination),
                    progress,
                    cancellationToken);
                if(!result.Success)
                    throw new IOException(result.ErrorMessage);
                return;
            }

            await _localFiles.CopyFileAtomicallyAsync(
                sourcePath,
                destination.OpaqueId,
                progress,
                cancellationToken);
        }

        private async Task ExecuteBatchDecryptionAsync(
            IReadOnlyList<ISystemItem> items,
            string errorTitle)
        {
            ISystemItem firstItem = items[0];
            (EncryptionTargetMode mode, _) = ResolveFileSecurityTarget(
                firstItem,
                firstItem.FullPath,
                decrypt: true);
            if(mode == EncryptionTargetMode.Cancels)
                return;

            string? destinationDirectory = null;
            if(mode == EncryptionTargetMode.ReplaceSource)
            {
                if(!await ConfirmBatchSourceReplacementAsync(
                    items.Count,
                    decrypt: true))
                {
                    return;
                }
            }
            else
            {
                destinationDirectory = await _folderPickerService
                    .PickFolderAsync(
                        _storage.GetParent(firstItem.Location) is StorageLocation parent
                            ? _storage.Format(parent) : null,
                        CancellationToken.None);
                if(string.IsNullOrWhiteSpace(destinationDirectory))
                    return;
            }

            FileOperationBatchResult batchResult =
                await RunAndRefreshAsync(
                    LocalizationManager.GetString("Explorer.Decryption"),
                    (progress, token) => destinationDirectory is null
                                ? _fileSecurityService.DecryptAsync(
                                    items,
                                    progress,
                                    token)
                                : _fileSecurityService.DecryptAsync(
                                    items,
                                    destinationDirectory,
                                    progress,
                                    token),
                    () => RefreshFileSecurityItemsAsync(items, destinationDirectory: destinationDirectory));

            if(batchResult.Canceled)
                return;

            if(!batchResult.Success)
            {
                string failures = string.Join(
                    Environment.NewLine + Environment.NewLine,
                    batchResult.Results
                        .Where(result => !result.Success)
                        .Select(result => result.ErrorMessage));
                await _messageService.ShowMessage(
                    errorTitle,
                    LocalizationManager.Format(
                        "Explorer.BatchOperationFailed",
                        Environment.NewLine,
                        failures));
            }

            await ShowDecryptionSummaryAsync(batchResult);
        }

        private Task<Guid> ShowDecryptionSummaryAsync(
            FileOperationBatchResult result) =>
            _messageService.ShowMessage(
                LocalizationManager.GetString(
                    "Explorer.DecryptionResultTitle"),
                LocalizationManager.Format(
                    "Explorer.DecryptionBatchResult",
                    result.Results.Sum(item => item.ProcessedFileCount),
                    result.SkippedCount));

        private async Task<bool> ConfirmBatchSourceReplacementAsync(
            int itemCount,
            bool decrypt)
        {
            string replacement = LocalizationManager.GetString(
                decrypt
                    ? "Explorer.DecryptedCopiesAdjective"
                    : "Explorer.EncryptedCopiesAdjective");
            string warning = LocalizationManager.Format(
                "Explorer.OverwriteBatchPrompt",
                itemCount,
                replacement);
            if(!decrypt)
            {
                warning += Environment.NewLine +
                    Environment.NewLine +
                    LocalizationManager.GetString(
                        "Explorer.EncryptionWarning");
            }

            Guid messageId = await _messageService.ShowMessage(
                LocalizationManager.GetString("Explorer.OverwriteTitle"),
                warning,
                true);
            return _messageService.ShowConfirmation(messageId);
        }

        private Task<T> RunAndRefreshAsync<T>(
            string operationName,
            Func<IProgressReporter, CancellationToken, Task<T>> operation,
            Func<Task> synchronizeViewAsync) =>
            _progressDialogService.RunAsync(operationName, async (progress, token) =>
            {
                try
                {
                    return await operation(progress, token);
                }
                finally
                {
                    progress.Report(null, LocalizationManager.GetString(
                        "Explorer.RefreshingAfterOperation"));
                    await synchronizeViewAsync();
                }
            });

        private async Task RefreshFileSecurityItemsAsync(
            IEnumerable<ISystemItem> items,
            string? targetPath = null,
            string? destinationDirectory = null)
        {
            try
            {
                var containers = _refresh.FindFileSecurityContainers(
                    ExplorerRoots, items, targetPath, destinationDirectory);
                await RefreshAffectedContainersAsync(containers);
            }
            catch(Exception ex)
            {
                await _messageService.ShowMessage(
                    LocalizationManager.GetString(
                        "Explorer.RefreshError"),
                    LocalizationManager.Format(
                        "Explorer.RefreshAfterOperationFailed",
                        Environment.NewLine,
                        ex.Message));
            }
        }

        private (EncryptionTargetMode Mode, string? TargetPath) ResolveFileSecurityTarget( ISystemItem systemItem, string sourcePath, bool decrypt)
        {
            // Шифрование каталога по-прежнему выполняется только на месте.
            if(systemItem is IDirectoryItem && !decrypt)
                return (EncryptionTargetMode.ReplaceSource, sourcePath);

            var context = new ReadOnlyDictionary<string, object?>(
                new Dictionary<string, object?>
                {
                    ["path"] = systemItem,
                    ["decrypt"] = decrypt
                });

            Guid windowId = _windowManager.CreateWindow<EncryptionModeWindow>(context);
            _windowManager.ShowWindowDialog(windowId);

            EncryptionTargetMode mode =
                _windowManager.GetResult<EncryptionTargetMode>(windowId);
            if(mode == EncryptionTargetMode.Cancels)
                return (mode, null);

            string? targetPath = mode switch
            {
                EncryptionTargetMode.ReplaceSource => sourcePath,
                EncryptionTargetMode.SaveAs when decrypt => sourcePath,
                EncryptionTargetMode.SaveAs => systemItem.Location.IsLocal
                    ? GetNewFilePath(sourcePath)
                    : sourcePath,
                _ => null
            };

            if(!decrypt && !string.IsNullOrWhiteSpace(targetPath))
            {
                Settings.Default.EncryptionTargetMode = mode;
                Settings.Default.Save();
            }

            return (mode, targetPath);
        }

        private async Task<bool> ConfirmSourceReplacementAsync( ISystemItem systemItem, string sourcePath, bool decrypt)
        {
            bool isDirectory = systemItem is IDirectoryItem;
            string replacement = LocalizationManager.GetString(
                decrypt
                    ? isDirectory
                        ? "Explorer.DecryptedCopiesAdjective"
                        : "Explorer.DecryptedAdjective"
                    : isDirectory
                        ? "Explorer.EncryptedCopiesAdjective"
                        : "Explorer.EncryptedAdjective");
            string warning = LocalizationManager.Format(
                    isDirectory
                        ? "Explorer.OverwriteDirectoryPrompt"
                        : "Explorer.OverwriteFilePrompt",
                    replacement) +
                Environment.NewLine +
                Environment.NewLine +
                _display.FormatPath(sourcePath);
            if(!decrypt)
            {
                warning += Environment.NewLine +
                    Environment.NewLine +
                    LocalizationManager.GetString(
                        "Explorer.EncryptionWarning");
            }

            Guid messageId = await _messageService.ShowMessage(
                LocalizationManager.GetString("Explorer.OverwriteTitle"),
                warning,
                true);
            return _messageService.ShowConfirmation(messageId);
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

        private IEnumerable<IContainerSystemItem> ExplorerRoots => GetDrives.Concat(ArchiveDirectories);

        private Task RefreshOperationContainersAsync(
            IEnumerable<string> sourcePaths,
            string? destinationDirectory) =>
            RefreshAffectedContainersAsync(
                _refresh.FindOperationContainers(ExplorerRoots, sourcePaths, destinationDirectory));

        private async Task RefreshAffectedContainersAsync(IReadOnlyList<IContainerSystemItem> containers)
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

        private async Task<string?> GetNewEncryptedFilePathAsync(ISystemItem item)
        {
            string? directory = await _folderPickerService.PickFolderAsync(
                _storage.GetParent(item.Location) is StorageLocation parent
                    ? _storage.Format(parent) : null,
                CancellationToken.None);
            if(string.IsNullOrWhiteSpace(directory))
                return null;
            string suggestedName = item.Name + "_" +
                LocalizationManager.GetString("Explorer.EncryptedSuffix") + ".cbook";
            while(true)
            {
                string? name = _textInputService.Request(
                    LocalizationManager.GetString("Explorer.SaveEncryptedTitle"),
                    LocalizationManager.GetString("File.Name"), suggestedName,
                    LocalizationManager.GetString("Common.Save"));
                if(name is null)
                    return null;
                if(TryValidateDirectoryName(name, out _))
                    return _storage.Format(_storage.GetChild(_storage.Resolve(directory),
                        _localFiles.ChangeExtension(name, ".cbook")));
                await _messageService.ShowMessage(
                    LocalizationManager.GetString("Explorer.SaveEncryptedTitle"),
                    LocalizationManager.GetString("Explorer.FileNameInvalid"));
                suggestedName = name;
            }
        }

        private async Task<string?> GetNewDecryptedFilePathAsync(
            string sourcePath,
            string extension,
            string? suggestedBaseName = null)
        {
            extension = string.IsNullOrWhiteSpace(extension)
                ? string.Empty
                : extension.StartsWith('.') ? extension : $".{extension}";
            string? directory = await _folderPickerService.PickFolderAsync(
                _storage.GetParent(_storage.Resolve(sourcePath)) is StorageLocation parent
                    ? _storage.Format(parent)
                    : null,
                CancellationToken.None);
            if(string.IsNullOrWhiteSpace(directory))
                return null;

            string suggestedName = (suggestedBaseName ??
                _localFiles.GetNameWithoutExtension(sourcePath)) +
                "_" + LocalizationManager.GetString("Explorer.DecryptedSuffix") +
                extension;
            while(true)
            {
                string? name = _textInputService.Request(
                    LocalizationManager.GetString("Explorer.SaveDecryptedTitle"),
                    LocalizationManager.GetString("File.Name"),
                    suggestedName,
                    LocalizationManager.GetString("Common.Save"));
                if(name is null)
                    return null;

                if(!TryValidateDirectoryName(name, out _))
                {
                    await _messageService.ShowMessage(
                        LocalizationManager.GetString("Explorer.SaveDecryptedTitle"),
                        LocalizationManager.GetString("Explorer.FileNameInvalid"));
                    suggestedName = name;
                    continue;
                }

                return _storage.Format(_storage.GetChild(
                    _storage.Resolve(directory),
                    _localFiles.ChangeExtension(name, extension)));
            }
        }

    }
}

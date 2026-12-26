using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Services;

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
        private readonly ExplorerRefreshService _refresh;
        private readonly IStorageFacade _storage;
        private readonly IWindowManager _windowManager;
        private readonly IMessageService _messageService;
        private readonly IViewRenderSynchronizationService _viewRenderSynchronizationService;
        private readonly IWorkspaceFileOpenService _fileOpenService;
        private readonly IFileLauncherService _fileLauncherService;
        private readonly ExplorerArchiveService _archives;
        public IReadOnlyList<IContainerSystemItem> ArchiveDirectories => _archives.Directories;
        private bool _closed;
        private bool _hasPendingRecovery;
        public bool HasPendingRecovery { get => _hasPendingRecovery; private set => SetProperty(ref _hasPendingRecovery, value); }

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

        public FileExplorerModel(
            ExplorerNavigationService navigation,
            StoragePathDisplayService display,
            ExplorerSelectionService selection,
            ExplorerRefreshService refresh,
            ExplorerArchiveService archives,
            IWindowManager? windowManager,
            IMessageService messageService,
            IViewRenderSynchronizationService viewRenderSynchronizationService,
            IWorkspaceFileOpenService fileOpenService,
            IFileLauncherService fileLauncherService,
            IStorageFacade storageFacade)
        {
            WindowId = Guid.NewGuid();
            _selection = selection ?? throw new ArgumentNullException(nameof(selection));
            _refresh = refresh ?? throw new ArgumentNullException(nameof(refresh));
            _archives = archives ?? throw new ArgumentNullException(nameof(archives));
            _storage = storageFacade ?? throw new ArgumentNullException(nameof(storageFacade));
            _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
            _display = display ?? throw new ArgumentNullException(nameof(display));
            _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
            _messageService = messageService ?? throw new ArgumentNullException(nameof(messageService));
            _viewRenderSynchronizationService = viewRenderSynchronizationService ?? throw new ArgumentNullException(nameof(viewRenderSynchronizationService));
            _fileOpenService = fileOpenService ?? throw new ArgumentNullException(nameof(fileOpenService));
            _fileLauncherService = fileLauncherService ?? throw new ArgumentNullException(nameof(fileLauncherService));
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
            HasPendingRecovery = false;
            CurrentPath = path;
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

        public bool CanExecute_SortedCommand(object? obj)
        {
            return !IsCurrentDirectoryUnavailable &&
            obj is string name && !string.IsNullOrWhiteSpace(name) &&
            SelectedItem is IContainerSystemItem item && item.Children.Count > 1;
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

        private async Task RefreshRecoveryAvailabilityAsync(CancellationToken token)
        {
            string directory = CurrentPath;
            bool available = false;
            try
            {
                available = !IsCurrentDirectoryUnavailable && await _refresh.HasPendingRecoveryAsync(directory, token);
            }
            catch(OperationCanceledException) { return; }
            catch(Exception e) { Debug.WriteLine(e); }
            if(_closed || token.IsCancellationRequested || !_storage.PathsEqual(directory, CurrentPath)) return;
            HasPendingRecovery = available;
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

        public async Task RefreshAffectedContainersAsync(IReadOnlyList<IContainerSystemItem> containers)
        {
            if(_closed) return;
            // Отмена операции оставляет частичный результат. Обновление прерывает только закрытие окна.
            CancellationToken token = _cancellationTokenSource.Token;
            try
            {
                try
                {
                    foreach(var container in containers)
                        await _refresh.RefreshAsync(container, IsHiddenFilesVisible, token);
                }
                finally
                {
                    // The journal may have changed even if a directory failed to reload.
                    if(!token.IsCancellationRequested && containers.Any(container => _storage.PathsEqual(container.FullPath, CurrentPath)))
                        await RefreshRecoveryAvailabilityAsync(token);
                }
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
    }
}

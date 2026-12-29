using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Services;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace CryptoBook.ViewModels
{
    public class FileExplorerViewModel: ViewModelBase, IFileExplorerViewModel, IDisposable
    {
        public const int FilterDebounceMilliseconds = 200;
        public const int FlatViewRefreshDebounceMilliseconds = 500;

        private readonly IFileExplorerModel _fileExplorerModel;
        private readonly ExplorerSelectionService _selection;
        private readonly ExplorerNavigationService _navigation;
        private readonly ExplorerViewSynchronizationService _view;
        private readonly ExplorerFileSecurityService _security;
        private readonly ExplorerFileOperationService _operations;
        private readonly ExplorerItemEditService _edit;
        private readonly ExplorerItemOpenService _open;
        private readonly List<AsyncRelayCommand> _fileCommands = [];
        private readonly List<AsyncRelayCommand> _navigationCommands = [];
        private readonly IMessageService _messageService;
        private readonly IWindowManager _windowManager;
        private readonly IFilePropertiesService _filePropertiesService;
        private readonly IFileExplorerFlatViewService _flatViewService;
        private readonly IStorageFacade _storage;
        private readonly FileExplorerMode _mode;
        private readonly string? _initialDirectory;
        private readonly Action<MediaCatalogSelection>? _fileSelectionHandler;
        private ISystemItem? _previewSelection;
        private readonly ObservableCollection<ISystemItem> _emptyChildren = [];
        // Drive nodes are shared. Each explorer needs its own filter and current row.
        private readonly CollectionViewSource _childrenSource = new();
        private readonly RangeObservableCollection<IFileItem> _flatFiles = [];
        private readonly DispatcherTimer _filterDebounceTimer;
        private readonly DispatcherTimer _flatViewRefreshTimer;
        private readonly Dispatcher _dispatcher;
        private readonly FlatViewRefreshCoordinator _flatViewRefreshCoordinator =
            new();
        private CancellationTokenSource? _flatViewCancellationSource;
        private bool _isClosed;
        private int _flatViewFileCount;
        private int _flatViewSkippedDirectoryCount;
        private bool _flatViewHasResult;
        private int _flatViewChangeQueued;

        public double WindowWidth { get =>_fileExplorerModel.WindowWidth; set => _fileExplorerModel.WindowWidth=value; }
        public double WindowHeight { get => _fileExplorerModel.WindowHeight; set => _fileExplorerModel.WindowHeight=value; }
        public double WindowTop { get => _fileExplorerModel.WindowTop; set => _fileExplorerModel.WindowTop=value; }
        public double WindowLeft { get => _fileExplorerModel.WindowLeft; set => _fileExplorerModel.WindowLeft=value; }
        public WindowState WindowState { get => _fileExplorerModel.WindowState; set => _fileExplorerModel.WindowState=value; }


        public double LeftColumnPercent { get => _fileExplorerModel.LeftColumnPercent; set => _fileExplorerModel.LeftColumnPercent=value; }
        public double RightColumnPercent { get => _fileExplorerModel.RightColumnPercent; set => _fileExplorerModel.RightColumnPercent = value; }

        public bool IsHiddenFilesVisible { get => _fileExplorerModel.IsHiddenFilesVisible; set => _fileExplorerModel.IsHiddenFilesVisible=value; }
        public bool IsFlatViewEnabled
        {
            get => _fileExplorerModel.IsFlatViewEnabled;
            set
            {
                if(!CanUseFlatView && value)
                    return;
                _fileExplorerModel.IsFlatViewEnabled = value;
            }
        }
        public bool CanUseFlatView => _mode != FileExplorerMode.SelectFolder &&
            (!StorageLocation.TryParse(CurrentPath, out var location) || !ArchiveStorageProvider.IsArchive(location));
        public bool IsArchiveView => StorageLocation.TryParse(CurrentPath, out var location) && ArchiveStorageProvider.IsArchive(location);
        public IReadOnlyList<IContainerSystemItem> ArchiveDirectories => _fileExplorerModel.ArchiveDirectories;
        public bool IsFlatViewLoading
        {
            get => _isFlatViewLoading;
            private set
            {
                if(SetProperty(ref _isFlatViewLoading, value))
                    _cancelFlatViewScanCommand?.RaiseCanExecuteChanged();
            }
        }
        private bool _isFlatViewLoading;
        public string FlatViewStatus
        {
            get => _flatViewStatus;
            private set => SetProperty(ref _flatViewStatus, value);
        }
        private string _flatViewStatus = string.Empty;
        public ISystemItem? SelectedItem { get => _fileExplorerModel.SelectedItem; set => _fileExplorerModel.SelectedItem=value; }
        public ISystemItem? SelectedListItem { get => _fileExplorerModel.SelectedListItem; set => _fileExplorerModel.SelectedListItem=value; }
        public IReadOnlyList<ISystemItem> SelectedItemsSnapshot { get => _fileExplorerModel.SelectedItemsSnapshot; set => _fileExplorerModel.SelectedItemsSnapshot=value; }
        public ReadOnlyObservableCollection<IDriveItem> GetDrives => _fileExplorerModel.GetDrives;
        public ExplorerTreeState Tree => _navigation.Tree;
        public string CurrentPath => _fileExplorerModel.CurrentPath;
        public string CurrentDisplayPath => _fileExplorerModel.CurrentDisplayPath;
        public string AddressText { get => _fileExplorerModel.AddressText; set => _fileExplorerModel.AddressText=value; }
        public bool IsCurrentDirectoryUnavailable =>
            _fileExplorerModel.IsCurrentDirectoryUnavailable;
        public FileExplorerNavigationErrorKind? LastNavigationError =>
            _fileExplorerModel.LastNavigationError;
        public string NavigationErrorMessage =>
            _fileExplorerModel.NavigationErrorMessage;
        public string ExplorerTitle => LocalizationManager.GetString(_mode switch
        {
            FileExplorerMode.SelectFile => "File.PickerTitle",
            FileExplorerMode.SelectFolder => "File.NewFolderPickerDescription",
            _ => "Explorer.WindowTitle"
        }) + (IsArchiveView ? " — " + ArchivePathPolicy.Text(SelectedItem?.Capabilities.HasFlag(StorageProviderCapabilities.Write) == true ? "Editable" : "ReadOnly") : "");
        public string PickerActionText => LocalizationManager.GetString(
            _mode == FileExplorerMode.SelectFolder
                ? "Explorer.Picker.SelectFolder"
                : "Explorer.Picker.SelectFile");
        public bool IsPickerMode => _mode != FileExplorerMode.Manage;
        public string PickerSelectionPath => ResolvePickerSelection() ?? string.Empty;
        public string PickerSelectionDisplayPath =>
            ResolvePickerSelectionItem()?.DisplayPath ??
            (IsPickerMode
                ? CurrentDisplayPath
                : string.Empty);
        public string PickerPathLabel => LocalizationManager.GetString(
            ResolvePickerSelectionItem() is null
                ? "Explorer.Current"
                : "Explorer.Selected");
        public string? Result { get; private set; }
        public bool HasResult => Result is not null;
        public string FilterText
        {
            get => _filterText;
            set
            {
                if(!SetProperty(ref _filterText, value))
                    return;

                _filterDebounceTimer.Stop();
                _filterDebounceTimer.Start();
            }
        }
        private string _filterText = string.Empty;
        public ICollectionView ChildrenView
        {
            get => _childrenView;
            private set => SetProperty(ref _childrenView, value);
        }
        private ICollectionView _childrenView = null!;
        public Guid WindowId => _fileExplorerModel.WindowId;
        public IFavoriteDirectoriesViewModel Favorites { get; }
        public IFilePreviewViewModel Preview { get; }



        public FileExplorerViewModel(
            IFileExplorerModel fileExplorerModel,
            IFavoriteDirectoriesViewModel favorites,
            IFilePreviewViewModel preview,
            IFileExplorerFlatViewService flatViewService,
            IMessageService messageService,
            IFilePropertiesService filePropertiesService,
            IWindowManager windowManager,
            IWindowContext windowContext,
            IStorageFacade storage,
            ExplorerSelectionService selection,
            ExplorerNavigationService navigation,
            ExplorerFileSecurityService security,
            ExplorerFileOperationService operations,
            ExplorerItemEditService edit,
            ExplorerItemOpenService open,
            ExplorerViewSynchronizationService view)
        {
            _fileExplorerModel = fileExplorerModel ?? throw new ArgumentNullException(nameof(fileExplorerModel));
            _selection = selection ?? throw new ArgumentNullException(nameof(selection));
            _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
            _view = view ?? throw new ArgumentNullException(nameof(view));
            _security = security ?? throw new ArgumentNullException(nameof(security));
            _operations = operations ?? throw new ArgumentNullException(nameof(operations));
            _edit = edit ?? throw new ArgumentNullException(nameof(edit));
            _open = open ?? throw new ArgumentNullException(nameof(open));
            Favorites = favorites ?? throw new ArgumentNullException(nameof(favorites));
            Preview = preview ?? throw new ArgumentNullException(nameof(preview));
            _flatViewService = flatViewService ??
                throw new ArgumentNullException(nameof(flatViewService));
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _messageService = messageService ?? throw new ArgumentNullException(nameof(messageService));
            _filePropertiesService = filePropertiesService ??
                throw new ArgumentNullException(nameof(filePropertiesService));
            _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
            ArgumentNullException.ThrowIfNull(windowContext);
            _mode = windowContext.TryGet<FileExplorerMode>(
                FileExplorerService.ModeContextKey,
                out FileExplorerMode mode)
                ? mode
                : FileExplorerMode.Manage;
            _initialDirectory = windowContext.TryGet<string>(
                FileExplorerService.InitialDirectoryContextKey,
                out string initialDirectory)
                ? initialDirectory
                : null;
            _fileSelectionHandler = windowContext.TryGet<Action<MediaCatalogSelection>>(
                FileExplorerService.FileSelectionHandlerContextKey,
                out Action<MediaCatalogSelection> fileSelectionHandler)
                ? fileSelectionHandler
                : null;
            _dispatcher = Dispatcher.CurrentDispatcher;
            _filterDebounceTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(FilterDebounceMilliseconds),
                DispatcherPriority.Background,
                FilterDebounceTimer_Tick,
                _dispatcher);
            _flatViewRefreshTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(FlatViewRefreshDebounceMilliseconds),
                DispatcherPriority.Background,
                FlatViewRefreshTimer_Tick,
                _dispatcher);
            _fileExplorerModel.PropertyChanged += FileExplorerModel_PropertyChanged;
            _selection.AvailabilityChanged += RefreshSelectionCommands;
            CommandManager.RequerySuggested += RequerySharedCommands;
            _navigation.AvailabilityChanged += RefreshNavigationCommands;
            _view.ViewRefreshRequested += SynchronizeViewAfterOperationAsync;
            _flatViewService.FilesChanged += FlatViewService_FilesChanged;
            Favorites.OpenRequested += Favorites_OpenRequested;
            LocalizationManager.CultureChanged += OnCultureChanged;
            ObserveSortItems();
            RebuildChildrenView();
        }

        private void RefreshSelectionCommands()
        {
            CommandManager.InvalidateRequerySuggested();
            RefreshSecurityCommands();
            RefreshFileCommands();
        }

        private void FileExplorerModel_PropertyChanged(
            object? sender,
            PropertyChangedEventArgs e)
        {
            if(_isClosed) return;
            OnPropertyChanged(e.PropertyName);
            if(e.PropertyName == nameof(SelectedItem))
                ObserveSortItems();
            if(e.PropertyName == nameof(AddressText))
                _applyAddressCommand?.RaiseCanExecuteChanged();
            if(e.PropertyName == nameof(IsCurrentDirectoryUnavailable))
                _retryNavigationCommand?.RaiseCanExecuteChanged();
            if(e.PropertyName is nameof(SelectedItemsSnapshot) or nameof(IsCurrentDirectoryUnavailable))
                RefreshSelectionCommands();
            if(e.PropertyName is nameof(SelectedItem) or nameof(CurrentPath) or nameof(IsCurrentDirectoryUnavailable))
            {
                _refreshCommand?.RaiseCanExecuteChanged();
                _pasteCommand?.RaiseCanExecuteChanged();
                _createDirectoryCommand?.RaiseCanExecuteChanged();
                _createFileCommand?.RaiseCanExecuteChanged();
            }
            if(e.PropertyName == nameof(IFileExplorerModel.HasPendingRecovery))
                _restoreFilesCommand?.RaiseCanExecuteChanged();
            if(e.PropertyName is nameof(SelectedItem) or nameof(IsCurrentDirectoryUnavailable))
                RebuildChildrenView();
            if(e.PropertyName == nameof(IsCurrentDirectoryUnavailable) && IsCurrentDirectoryUnavailable)
            {
                DeactivateFlatView();
                _previewSelection = null;
                Preview.Clear();
            }
            if(e.PropertyName == nameof(IsFlatViewEnabled))
            {
                OnPropertyChanged(nameof(CanUseFlatView));
                RebuildChildrenView();
                SelectedListItem = null;
                SelectedItemsSnapshot = Array.Empty<ISystemItem>();
                if(IsFlatViewEnabled)
                    _ = RefreshFlatViewAsync();
                else
                    DeactivateFlatView();
            }
            else if(e.PropertyName is nameof(CurrentPath) or
                nameof(IsHiddenFilesVisible))
            {
                if(IsFlatViewEnabled)
                    _ = RefreshFlatViewAsync();
            }
            if(e.PropertyName is nameof(SelectedItem) or
                nameof(SelectedListItem) or
                nameof(SelectedItemsSnapshot) or
                nameof(CurrentPath) or
                nameof(IsCurrentDirectoryUnavailable))
            {
                if(e.PropertyName == nameof(CurrentPath))
                {
                    _openCommand?.RaiseCanExecuteChanged();
                    OnPropertyChanged(nameof(CanUseFlatView));
                    OnPropertyChanged(nameof(IsArchiveView));
                    OnPropertyChanged(nameof(ExplorerTitle));
                }
                OnPropertyChanged(nameof(PickerSelectionPath));
                OnPropertyChanged(nameof(PickerSelectionDisplayPath));
                OnPropertyChanged(nameof(PickerPathLabel));
                _confirmSelectionCommand?.RaiseCanExecuteChanged();
                _batchRenameCommand?.RaiseCanExecuteChanged();
            }
        }

        private void RebuildChildrenView()
        {
            if(_childrenView is not null)
                _childrenView.Filter = null;

            object source = IsCurrentDirectoryUnavailable
                ? _emptyChildren
                : IsFlatViewEnabled
                    ? _flatFiles
                    : SelectedItem is IContainerSystemItem container
                        ? container.Children
                        : _emptyChildren;
            _childrenSource.Source = source;
            ICollectionView view = _childrenSource.View;
            view.Filter = item =>
                item is ISystemItem systemItem &&
                FileExplorerItemFilter.Matches(
                    systemItem,
                    FilterText,
                    IsFlatViewEnabled ? CurrentPath : null);
            ChildrenView = view;
        }

        private void FilterDebounceTimer_Tick(object? sender, EventArgs e)
        {
            _filterDebounceTimer.Stop();
            ChildrenView.Refresh();
        }

        private void FlatViewService_FilesChanged(object? sender, EventArgs e)
        {
            if(_isClosed || Interlocked.Exchange(ref _flatViewChangeQueued, 1) != 0)
                return;

            try
            {
                _dispatcher.BeginInvoke(new Action(() =>
                {
                    Interlocked.Exchange(ref _flatViewChangeQueued, 0);
                    if(!IsFlatViewEnabled || _isClosed)
                        return;

                    if(_flatViewRefreshCoordinator.RequestRefresh(
                        IsFlatViewLoading))
                    {
                        ScheduleFlatViewRefresh();
                    }
                }));
            }
            catch(InvalidOperationException)
            {
                Interlocked.Exchange(ref _flatViewChangeQueued, 0);
            }
        }

        private async Task SynchronizeViewAfterOperationAsync()
        {
            _filterDebounceTimer.Stop();
            ChildrenView.Refresh();
            // Прогресс ожидает сам скан и применение результата. Уведомления,
            // пришедшие во время скана, объединяются в следующий проход.
            do
            {
                _flatViewRefreshTimer.Stop();
                await RefreshFlatViewAsync(throwOnError: true);
            }
            while(_flatViewRefreshTimer.IsEnabled && !_isClosed && IsFlatViewEnabled);
        }

        private async void FlatViewRefreshTimer_Tick(object? sender, EventArgs e)
        {
            _flatViewRefreshTimer.Stop();
            await RefreshFlatViewAsync();
        }

        private void ScheduleFlatViewRefresh()
        {
            _flatViewRefreshTimer.Stop();
            _flatViewRefreshTimer.Start();
        }

        private async Task RefreshFlatViewAsync(bool throwOnError = false)
        {
            if(_isClosed ||
               !IsFlatViewEnabled ||
               IsCurrentDirectoryUnavailable ||
               string.IsNullOrWhiteSpace(CurrentPath))
            {
                return;
            }

            string rootPath = CurrentPath;
            _flatViewRefreshTimer.Stop();
            _flatViewRefreshCoordinator.Reset();
            var nextCancellation = new CancellationTokenSource();
            CancellationTokenSource? previousCancellation =
                _flatViewCancellationSource;
            _flatViewCancellationSource = nextCancellation;
            previousCancellation?.Cancel();

            IsFlatViewLoading = true;
            FlatViewStatus = LocalizationManager.GetString(
                "Explorer.FlatView.Scanning");
            bool resultApplied = false;

            try
            {
                _flatViewService.StartMonitoring(rootPath);
                FileExplorerFlatScanResult result =
                    await _flatViewService.ScanAsync(
                        rootPath,
                        IsHiddenFilesVisible,
                        nextCancellation.Token);
                nextCancellation.Token.ThrowIfCancellationRequested();
                if(!IsFlatViewEnabled ||
                   !_storage.PathsEqual(rootPath, CurrentPath) ||
                   !ReferenceEquals(
                       _flatViewCancellationSource,
                       nextCancellation))
                {
                    return;
                }

                SelectedListItem = null;
                SelectedItemsSnapshot = Array.Empty<ISystemItem>();
                _previewSelection = null;
                Preview.Clear();
                _flatFiles.ReplaceAll(result.Files);
                _flatViewFileCount = result.Files.Count;
                _flatViewSkippedDirectoryCount =
                    result.SkippedDirectoryCount;
                _flatViewHasResult = true;
                resultApplied = true;
                UpdateFlatViewStatus();
            }
            catch(OperationCanceledException)
            {
                if(IsFlatViewEnabled &&
                   ReferenceEquals(
                       _flatViewCancellationSource,
                       nextCancellation))
                {
                    FlatViewStatus = LocalizationManager.GetString(
                        "Explorer.FlatView.Canceled");
                }
            }
            catch(Exception exception)
            {
                if(ReferenceEquals(
                    _flatViewCancellationSource,
                    nextCancellation))
                {
                    FlatViewStatus = LocalizationManager.Format(
                        "Explorer.FlatView.Error",
                        exception.Message);
                }
                if(throwOnError)
                    throw;
            }
            finally
            {
                if(ReferenceEquals(
                    _flatViewCancellationSource,
                    nextCancellation))
                {
                    _flatViewCancellationSource = null;
                    IsFlatViewLoading = false;
                    if(_flatViewRefreshCoordinator.CompleteScan(
                        resultApplied) &&
                       IsFlatViewEnabled &&
                       !_isClosed)
                    {
                        ScheduleFlatViewRefresh();
                    }
                }

                nextCancellation.Dispose();
            }
        }

        private void DeactivateFlatView()
        {
            _flatViewRefreshTimer.Stop();
            _flatViewRefreshCoordinator.Reset();
            CancellationTokenSource? cancellation =
                _flatViewCancellationSource;
            _flatViewCancellationSource = null;
            cancellation?.Cancel();
            _flatViewService.StopMonitoring();
            _flatFiles.ReplaceAll(Array.Empty<IFileItem>());
            _flatViewHasResult = false;
            IsFlatViewLoading = false;
            FlatViewStatus = string.Empty;
        }

        private void UpdateFlatViewStatus()
        {
            if(!_flatViewHasResult)
                return;

            FlatViewStatus = LocalizationManager.Format(
                "Explorer.FlatView.Result",
                _flatViewFileCount,
                _flatViewSkippedDirectoryCount);
        }

        private async void Favorites_OpenRequested(
            object? sender,
            FavoriteDirectoryOpenRequestedEventArgs e)
        {
            try
            {
                await _navigation.NavigateAsync(
                    e.Path,
                    FileExplorerNavigationMode.Standard);
            }
            catch(Exception exception) { ReportNavigationError(exception); }
        }


        public ICommand BackCommand => _backCommand ??= NavigationCommand(_navigation.GoBackAsync, () => _navigation.CanGoBack);
        private AsyncRelayCommand? _backCommand;

        public ICommand ForwardCommand => _forwardCommand ??= NavigationCommand(_navigation.GoForwardAsync, () => _navigation.CanGoForward);
        private AsyncRelayCommand? _forwardCommand;

        public ICommand UpCommand => _upCommand ??= NavigationCommand(_navigation.GoUpAsync, () => _navigation.CanGoUp);
        private AsyncRelayCommand? _upCommand;

        public ICommand ApplyAddressCommand => _applyAddressCommand ??= NavigationCommand(
            token => _navigation.ApplyAddressAsync(AddressText, token), () => !string.IsNullOrWhiteSpace(AddressText));
        private AsyncRelayCommand? _applyAddressCommand;

        public ICommand CancelAddressCommand => _cancelAddressCommand ??= new RelayCommand(
            _ => AddressText = CurrentDisplayPath, _ => !_isClosed);
        private RelayCommand? _cancelAddressCommand;

        public ICommand RetryNavigationCommand => _retryNavigationCommand ??= NavigationCommand(
            _navigation.RetryAsync, () => IsCurrentDirectoryUnavailable && !string.IsNullOrWhiteSpace(CurrentPath));
        private AsyncRelayCommand? _retryNavigationCommand;

        public ICommand CurrentDocumentCommand => _currentDocumentCommand ??= NavigationCommand(
            _navigation.GoToDocumentAsync, () => _navigation.CanGoToDocument);
        private AsyncRelayCommand? _currentDocumentCommand;

        private AsyncRelayCommand NavigationCommand(Func<CancellationToken, Task> execute, Func<bool> canExecute)
        {
            var command = new AsyncRelayCommand((_, token) => execute(token), _ => !_isClosed && canExecute());
            command.ExecutionFailed += (_, exception) => ReportNavigationError(exception);
            _navigationCommands.Add(command);
            return command;
        }

        private void ReportNavigationError(Exception exception)
        {
            if(!_isClosed && exception is not OperationCanceledException)
                _ = _messageService.ShowMessage(LocalizationManager.GetString("Explorer.OpenDirectoryError"), exception.Message);
        }

        private void RefreshNavigationCommands()
        {
            foreach(var command in _navigationCommands)
                command.RaiseCanExecuteChanged();
            CommandManager.InvalidateRequerySuggested();
        }

        // The default button, context menu and double-click share one in-flight operation.
        public ICommand OpenCommand => _openCommand ??= FileCommand(
            ExecuteOpenAsync, CanExecuteOpen, "Explorer.FileOpenError");
        private AsyncRelayCommand? _openCommand;
        public ICommand ListViewItemDoubleClickCommand => OpenCommand;

        private bool CanExecuteOpen(object? parameter)
        {
            if(!IsPickerMode) return _selection.CanOpen(parameter);
            return _selection.GetSingleItem(parameter) switch
            {
                IContainerSystemItem { IsEditing: false } folder =>
                    FileExplorerSelectionPolicy.Supports(folder, StorageProviderCapabilities.Browse),
                IFileItem { IsEditing: false } => _mode == FileExplorerMode.SelectFile && !IsArchiveView,
                _ => false
            };
        }

        private async Task ExecuteOpenAsync(object? parameter, CancellationToken token)
        {
            if(_selection.GetSingleItem(parameter) is not { } item) return;
            if(IsPickerMode && item is IFileItem file)
            {
                ConfirmSelection(file);
                return;
            }

            bool closeExplorer = await _open.OpenAsync(item, IsFlatViewEnabled ? _flatFiles : null, token);
            if(closeExplorer && !_isClosed && !token.IsCancellationRequested)
                _windowManager.CloseWindow(WindowId);
        }

        public ICommand OpenMarkdownCopyCommand => _openMarkdownCopyCommand ??= FileCommand(
            async (parameter, token) =>
            {
                if(_selection.GetMarkdownFile(parameter) is { } file &&
                   await _open.OpenMarkdownCopyAsync(file, token) && !_isClosed && !token.IsCancellationRequested)
                    _windowManager.CloseWindow(WindowId);
            },
            parameter => !IsPickerMode && _selection.GetMarkdownFile(parameter) is not null, "Explorer.FileOpenError");
        private AsyncRelayCommand? _openMarkdownCopyCommand;

        public ICommand OpenWithCommand => _openWithCommand ??= FileCommand(
            (parameter, token) => _selection.GetOpenWithFile(parameter) is { } file
                ? _open.OpenWithAsync(file, token) : Task.CompletedTask,
            parameter => _selection.GetOpenWithFile(parameter) is not null, "Explorer.FileOpenError");
        private AsyncRelayCommand? _openWithCommand;

        public sealed record FolderOpenWithMenuItem(string Name, ICommand? Command)
        {
            public bool IsEnabled => Command is not null;
        }

        private IReadOnlyList<FolderOpenWithMenuItem> _folderOpenWithItems = [];
        public IReadOnlyList<FolderOpenWithMenuItem> FolderOpenWithItems
        {
            get => _folderOpenWithItems;
            private set
            {
                foreach(var item in _folderOpenWithItems)
                    (item.Command as IAsyncCommand)?.Cancel();
                SetProperty(ref _folderOpenWithItems, value);
            }
        }

        private RelayCommand? _prepareFolderOpenWithCommand;
        public ICommand PrepareFolderOpenWithCommand => _prepareFolderOpenWithCommand ??=
            new RelayCommand(selection => FolderOpenWithItems = CreateFolderOpenWithItems(selection), _ => !_isClosed);

        private IReadOnlyList<FolderOpenWithMenuItem> CreateFolderOpenWithItems(object? selection)
        {
            string? path = _isClosed || IsCurrentDirectoryUnavailable ? null : _selection.GetFolderOpenWithPath(selection);
            if(path is null)
                return [];

            IReadOnlyList<WindowsFolderApplications.Entry> entries;
            try
            {
                entries = WindowsFolderApplications.GetRegistered();
            }
            catch(Exception exception) when(exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return [];
            }

            if(entries.Count == 0)
                return [new(LocalizationManager.GetString("Explorer.FolderOpenWithNoApplications"), null)];

            return entries.Select(entry => new FolderOpenWithMenuItem(
                entry.Name,
                ReportedCommand((_, token) => _open.OpenFolderWithAsync(path, entry.Verb, token),
                    _ => !IsCurrentDirectoryUnavailable, "Explorer.FileOpenError"))).ToArray();
        }

        public ICommand RevealInExplorerCommand => _revealInExplorerCommand ??= FileCommand(
            (parameter, token) => _selection.GetSingleItem(parameter) is { } item
                ? _open.RevealAsync(item, token) : Task.CompletedTask,
            parameter => _selection.GetSingleItem(parameter) is { Location.IsLocal: true }, "Explorer.FileOpenError");
        private AsyncRelayCommand? _revealInExplorerCommand;

        public ICommand PropertiesCommand => _propertiesCommand ??= FileCommand(
            ExecutePropertiesAsync, parameter => _selection.GetSingleItem(parameter) is { } item &&
                !ArchiveStorageProvider.IsArchive(item.Location), "Explorer.PropertiesError");
        private AsyncRelayCommand? _propertiesCommand;

        public ICommand DetailedPropertiesCommand => _detailedPropertiesCommand ??=
            new RelayCommand(ExecuteDetailedProperties, CanExecuteProperties);
        private RelayCommand? _detailedPropertiesCommand;

        private void ExecuteDetailedProperties(object? parameter)
        {
            if(_selection.GetSingleItem(parameter) is not { } item)
                return;
            Guid id = _windowManager.CreateWindow<CryptoBook.Views.FileDetailsWindow>(
                new Dictionary<string, object?>
                {
                    [FileDetailsViewModel.TargetContextKey] = FileDetailsTarget.FromItem(item)
                });
            _windowManager.ShowWindow(id);
        }

        private bool CanExecuteProperties(object? parameter) =>
            !IsCurrentDirectoryUnavailable &&
            _selection.GetSingleItem(parameter) is not null;

        private async Task ExecutePropertiesAsync(object? parameter, CancellationToken token)
        {
            if(_selection.GetSingleItem(parameter) is not { } item)
                return;

            LaunchResult result = _filePropertiesService.Show(item.FullPath);
            if(!result.Success && !token.IsCancellationRequested)
            {
                await _messageService.ShowMessage(
                    LocalizationManager.GetString("Explorer.PropertiesError"),
                    result.Error ?? item.Name);
            }
        }

        private FileExplorerSelection AvailableSelection(object? parameter) =>
            IsCurrentDirectoryUnavailable ? FileExplorerSelection.Empty : _selection.Resolve(parameter);

        public ICommand CopyPathCommand => _copyPathCommand ??= FileCommand(
            (parameter, _) => _operations.CopyPathsAsync(_selection.Resolve(parameter).TopLevel),
            parameter => _selection.Resolve(parameter).CanCopyPath, "Explorer.CopyPathError");
        private AsyncRelayCommand? _copyPathCommand;

        public ICommand CutCommand => _cutCommand ??= new RelayCommand(
            parameter => SetClipboard(parameter, ClipboardOperationKind.Move),
            parameter => AvailableSelection(parameter).CanCut);
        private RelayCommand? _cutCommand;

        public ICommand CopyCommand => _copyCommand ??= new RelayCommand(
            parameter => SetClipboard(parameter, ClipboardOperationKind.Copy),
            parameter => AvailableSelection(parameter).CanCopy);
        private RelayCommand? _copyCommand;

        private void SetClipboard(object? parameter, ClipboardOperationKind operation)
        {
            _operations.SetClipboard(AvailableSelection(parameter), operation);
            _pasteCommand?.RaiseCanExecuteChanged();
            CommandManager.InvalidateRequerySuggested();
        }

        public ICommand PasteCommand => _pasteCommand ??= FileCommand(
            (_, token) => _operations.PasteAsync(CurrentPath, token),
            _ => _operations.CanPaste(SelectedItem, CurrentPath));
        private AsyncRelayCommand? _pasteCommand;

        public ICommand DeleteCommand => _deleteCommand ??= FileCommand(
            (parameter, token) => _operations.DeleteAsync(_selection.Resolve(parameter).OperationItems, token),
            parameter => _selection.Resolve(parameter).CanDelete, "Explorer.DeleteError");
        private AsyncRelayCommand? _deleteCommand;

        public ICommand RestoreFilesCommand => _restoreFilesCommand ??= FileCommand(
            (_, token) => _operations.RestoreAsync(CurrentPath, token),
            _ => _fileExplorerModel.HasPendingRecovery, "Explorer.RestoreFiles");
        private AsyncRelayCommand? _restoreFilesCommand;

        public ICommand SortedCommand => _sortedCommand ??= FileCommand(
            SortAsync, parameter => parameter is string name && !string.IsNullOrWhiteSpace(name) &&
                SelectedItem is IContainerSystemItem { Children.Count: > 1 }, "Explorer.SortError");
        private AsyncRelayCommand? _sortedCommand;
        private INotifyPropertyChanged? _sortItems;

        private void ObserveSortItems()
        {
            if(_sortItems is not null) _sortItems.PropertyChanged -= SortItemsChanged;
            _sortItems = (SelectedItem as IContainerSystemItem)?.Children;
            if(_sortItems is not null) _sortItems.PropertyChanged += SortItemsChanged;
            _sortedCommand?.RaiseCanExecuteChanged();
        }

        private void SortItemsChanged(object? sender, PropertyChangedEventArgs args)
        {
            if(args.PropertyName == nameof(ICollection<ISystemItem>.Count)) _sortedCommand?.RaiseCanExecuteChanged();
        }

        private async Task SortAsync(object? parameter, CancellationToken token)
        {
            if(SelectedItem is not IContainerSystemItem container) return;
            if(!Enum.TryParse(parameter as string, ignoreCase: true, out SystemItemSortType column) || !Enum.IsDefined(column))
            {
                await _messageService.ShowMessage(LocalizationManager.GetString("Explorer.SortError"),
                    LocalizationManager.GetString("Explorer.UnknownSortColumn"));
                return;
            }

            var result = await container.SortingAsync(column, ct: token);
            if(!result.Success && !token.IsCancellationRequested)
                await _messageService.ShowMessage(LocalizationManager.GetString("Explorer.SortError"),
                    result.ErrorMessage ?? LocalizationManager.GetString("Explorer.UnknownSortColumn"));
        }

        public ICommand CreateFileCommand => _createFileCommand ??= new RelayCommand(_ =>
        {
            if(!CanCreateFile()) return;
            _edit.ShowNewFileDialog();
            SortedCommand.Execute("Name");
        }, _ => CanCreateFile());
        private RelayCommand? _createFileCommand;

        private bool CanCreateFile() => !_isClosed && !IsCurrentDirectoryUnavailable &&
            ExplorerItemEditService.CanCreateFile(SelectedItem);

        public ICommand CreateDirectoryCommand => _createDirectoryCommand ??= FileCommand(
            (_, token) => _edit.CreateDirectoryAsync((IContainerSystemItem)SelectedItem!, token),
            _ => ExplorerItemEditService.CanCreateDirectory(SelectedItem), "Explorer.CreateDirectoryError");
        private AsyncRelayCommand? _createDirectoryCommand;

        public ICommand RenameClickCommand => _renameClickCommand ??= FileCommand(
            BeginRenameAsync, parameter => !RenameBusy && _selection.CanRename(parameter), "Explorer.RenameError");
        private AsyncRelayCommand? _renameClickCommand;

        private bool RenameBusy => _renameFileCommand?.IsRunning == true || _cancelRenameCommand?.IsRunning == true;

        private async Task BeginRenameAsync(object? parameter, CancellationToken token)
        {
            if(_selection.GetSingleItem(parameter) is not { } item) return;
            if(!IsFlatViewEnabled && item.Parent is IContainerSystemItem parent && !ReferenceEquals(SelectedItem, parent))
            {
                if(!await _navigation.NavigateAsync(parent.FullPath, FileExplorerNavigationMode.Standard, token))
                    return;

                token.ThrowIfCancellationRequested();
                SelectedListItem = item;
                SelectedItemsSnapshot = [item];
            }
            _edit.BeginRename(item);
        }

        public ICommand BatchRenameCommand => _batchRenameCommand ??= new RelayCommand(
            ExecuteBatchRename, CanBatchRename);
        private RelayCommand? _batchRenameCommand;

        public ICommand CreateArchiveCommand => _createArchiveCommand ??= new RelayCommand(
            parameter => OpenArchiveOperation(parameter, ArchiveAction.Create), CanCreateArchive);
        private RelayCommand? _createArchiveCommand;
        public ICommand OpenArchiveCommand => _openArchiveCommand ??= FileCommand(
            (parameter, token) => _selection.GetSingleItem(parameter ?? SelectedItemsSnapshot) is { } item
                ? _navigation.OpenArchiveAsync(item.FullPath, token) : Task.CompletedTask,
            parameter => !IsPickerMode && _selection.CanOpenArchive(parameter ?? SelectedItemsSnapshot),
            "Explorer.FileOpenError");
        private AsyncRelayCommand? _openArchiveCommand;
        public ICommand ExtractArchiveCommand => _extractArchiveCommand ??= new RelayCommand(
            parameter => OpenArchiveOperation(parameter, ArchiveAction.Extract), CanReadArchive);
        private RelayCommand? _extractArchiveCommand;
        public ICommand TestArchiveCommand => _testArchiveCommand ??= new RelayCommand(
            parameter => OpenArchiveOperation(parameter, ArchiveAction.Test), CanReadArchive);
        private RelayCommand? _testArchiveCommand;

        private bool CanCreateArchive(object? parameter) =>
            AvailableSelection(parameter ?? SelectedItemsSnapshot).CanCreateArchive;

        private bool CanReadArchive(object? parameter) =>
            AvailableSelection(parameter ?? SelectedItemsSnapshot).CanReadArchive;

        private void OpenArchiveOperation(object? parameter, ArchiveAction action)
        {
            var selection = AvailableSelection(parameter ?? SelectedItemsSnapshot);
            if(action == ArchiveAction.Create ? !selection.CanCreateArchive : !selection.CanReadArchive) return;
            string[] paths = selection.OperationItems.Select(item => item.FullPath).ToArray();
            Guid dialog = _windowManager.CreateWindow<Views.ArchiveOperationWindow>(
                new Dictionary<string, object?>
                {
                    [ArchiveOperationViewModel.SourcesContextKey] = paths,
                    [ArchiveOperationViewModel.ActionContextKey] = action
                });
            _windowManager.ShowWindowDialog(dialog);
            RefreshCommand.Execute(SelectedItem);
        }

        private bool CanBatchRename(object? parameter) =>
            AvailableSelection(parameter ?? SelectedItemsSnapshot).CanBatchRename;

        private void ExecuteBatchRename(object? parameter)
        {
            var selection = AvailableSelection(parameter ?? SelectedItemsSnapshot);
            if(!selection.CanBatchRename) return;
            var selectedKeys = selection.OperationItems
                .Select(item => _storage.GetComparisonKey(item.Location)).ToHashSet(StringComparer.Ordinal);
            // The displayed order defines the counter, independently of selection order.
            string[] paths = ChildrenView.OfType<IFileItem>()
                .Where(item => selectedKeys.Contains(_storage.GetComparisonKey(item.Location)))
                .Select(item => item.FullPath).ToArray();
            if(paths.Length < 2) return;
            Guid dialog = _windowManager.CreateWindow<Views.BatchRenameWindow>(
                new Dictionary<string, object?> { [BatchRenameViewModel.FilesContextKey] = paths });
            _windowManager.ShowWindowDialog(dialog);
            _previewSelection = null;
            Preview.Clear();
            SelectedListItem = null;
            SelectedItemsSnapshot = Array.Empty<ISystemItem>();
            RefreshCommand.Execute(SelectedItem);
        }


        public ICommand RenameCommand => _renameFileCommand ??= FileCommand(
            (parameter, token) => _edit.RenameAsync((ISystemItem)parameter!, token),
            parameter => !RenameBusy && _edit.IsEditing(parameter) &&
                FileExplorerSelectionPolicy.Supports((ISystemItem)parameter!, StorageProviderCapabilities.Rename),
            "Explorer.RenameError");
        private AsyncRelayCommand? _renameFileCommand;

        public ICommand CancelRenameCommand => _cancelRenameCommand ??= FileCommand(
            (parameter, token) => _edit.CancelRenameAsync((ISystemItem)parameter!, token),
            parameter => !RenameBusy && _edit.IsEditing(parameter), "Explorer.RenameError");
        private AsyncRelayCommand? _cancelRenameCommand;

        public ICommand MoveCommand => _moveCommand ??= FileCommand(
            (parameter, token) => _operations.MoveAsync(_selection.Resolve(parameter).OperationItems, token),
            parameter => _selection.Resolve(parameter).CanMove, "Explorer.MoveError");
        private AsyncRelayCommand? _moveCommand;

        public ICommand DropCommand => _dropCommand ??= FileCommand(
            (parameter, token) => _operations.DropAsync((FileDropRequest)parameter!, token), _operations.CanDrop);
        private AsyncRelayCommand? _dropCommand;

        private AsyncRelayCommand FileCommand(Func<object?, CancellationToken, Task> execute,
            Func<object?, bool> canExecute, string errorKey = "Explorer.FileOperationError")
        {
            var command = ReportedCommand(execute,
                parameter => !IsCurrentDirectoryUnavailable && canExecute(parameter), errorKey);
            _fileCommands.Add(command);
            return command;
        }

        private void RefreshFileCommands()
        {
            foreach(var command in _fileCommands)
                command.RaiseCanExecuteChanged();
            foreach(var item in FolderOpenWithItems)
                (item.Command as IRaiseCanExecuteChanged)?.RaiseCanExecuteChanged();
        }
        public ICommand RefreshCommand => _refreshCommand ??= CreateRefreshCommand();
        private AsyncRelayCommand? _refreshCommand;

        private AsyncRelayCommand CreateRefreshCommand()
        {
            var command = new AsyncRelayCommand(ExecuteRefreshAsync,
                parameter => !_isClosed &&
                    (parameter is IContainerSystemItem || !string.IsNullOrWhiteSpace(CurrentPath)));
            command.ExecutionFailed += (_, exception) =>
            {
                if(!_isClosed && exception is not OperationCanceledException)
                    _ = _messageService.ShowMessage(LocalizationManager.GetString("Explorer.RefreshError"), exception.Message);
            };
            return command;
        }

        public ICommand CancelFlatViewScanCommand =>
            _cancelFlatViewScanCommand ??= new RelayCommand(
                _ => CancelFlatViewScan(),
                _ => IsFlatViewLoading);
        RelayCommand? _cancelFlatViewScanCommand;

        private void CancelFlatViewScan()
        {
            _flatViewRefreshTimer.Stop();
            _flatViewRefreshCoordinator.Reset();
            _flatViewCancellationSource?.Cancel();
        }

        private async Task ExecuteRefreshAsync(object? parameter, CancellationToken token)
        {
            if(IsCurrentDirectoryUnavailable)
            {
                if(!string.IsNullOrWhiteSpace(CurrentPath))
                    await _navigation.NavigateAsync(CurrentPath, FileExplorerNavigationMode.Standard, token);
            }
            else if((parameter as IContainerSystemItem ?? SelectedItem as IContainerSystemItem) is { } container)
            {
                await _navigation.RefreshAsync(container, token);
            }

            if(!token.IsCancellationRequested && IsFlatViewEnabled)
                await RefreshFlatViewAsync();
        }

        public ICommand CollapseAllCommand => _collapseAllCommand ??= NavigationCommand(CollapseAllAsync, () => true);
        private AsyncRelayCommand? _collapseAllCommand;
        private bool _isCollapsingTree;

        private async Task CollapseAllAsync(CancellationToken token)
        {
            var root = SelectedItem as IContainerSystemItem;
            while(root?.Parent is IContainerSystemItem parent)
                root = parent;

            _isCollapsingTree = true;
            try
            {
                // Navigation selects the root and updates the file list. Wait
                // for it before collapsing, since navigation expands its target.
                if(root is not null && !ReferenceEquals(root, SelectedItem))
                    await _navigation.NavigateAsync(
                        root.FullPath, FileExplorerNavigationMode.Standard, token);

                token.ThrowIfCancellationRequested();
                Tree.CollapseAll();
            }
            finally
            {
                _isCollapsingTree = false;
            }
        }

        // Every selection must reach the navigation queue, including clicks during an earlier load.
        public ICommand TreeViewItemSelectedCommand => _treeViewItemSelectedCommand ??= new RelayCommand(
            parameter => _ = SelectTreeItemAsync(parameter),
            parameter => !_isClosed && !_isCollapsingTree && parameter is IContainerSystemItem);
        private RelayCommand? _treeViewItemSelectedCommand;

        private async Task SelectTreeItemAsync(object? parameter)
        {
            if(_isClosed || _isCollapsingTree || parameter is not IContainerSystemItem container) return;
            try { await _navigation.SelectTreeItemAsync(container); }
            catch(Exception exception) { ReportNavigationError(exception); }
        }

        // FilePreviewViewModel cancels the previous request. A busy command would lose the last selection.
        public ICommand ListViewSelectionChangedCommand => _listViewSelectionChangedCommand ??= new RelayCommand(
            parameter => _ = SelectPreviewAsync(parameter as ISystemItem), _ => !_isClosed);
        private RelayCommand? _listViewSelectionChangedCommand;

        private async Task SelectPreviewAsync(ISystemItem? item)
        {
            if(_isClosed || IsCurrentDirectoryUnavailable) return;
            _previewSelection = item;
            try { await Preview.SelectAsync(item); }
            catch(OperationCanceledException) { }
            catch(Exception exception)
            {
                if(!_isClosed && ReferenceEquals(item, _previewSelection))
                    await _messageService.ShowMessage(LocalizationManager.GetString("Explorer.FileOpenError"), exception.Message);
            }
        }

        public ICommand WindowSizeChangedCommand => _windowSizeChangedCommand ??= new RelayCommand(
            _ => OnPropertyChanged(nameof(LeftColumnPercent), nameof(RightColumnPercent)), _ => !_isClosed);
        private RelayCommand? _windowSizeChangedCommand;

        public ICommand Loaded => _loadedCommand ??= ReportedCommand(ExecuteLoadedAsync,
            _fileExplorerModel.CanExecute_Loaded, "Favorites.ErrorTitle");
        private AsyncRelayCommand? _loadedCommand;

        private async Task ExecuteLoadedAsync(object? parameter, CancellationToken token)
        {
            try
            {
                _fileExplorerModel.Execute_Loaded(parameter);
                await _navigation.RefreshDrivesAsync(token);
                if(_isClosed || token.IsCancellationRequested) return;
                if(!await _navigation.NavigateToInitialDirectoryAsync(_initialDirectory, token) && !_isClosed)
                    await _navigation.RestoreLastDirectoryAsync(token);
                if(!_isClosed && !token.IsCancellationRequested)
                    await Favorites.InitializeAsync(token);
            }
            catch(OperationCanceledException) when(_isClosed || token.IsCancellationRequested) { }
            catch(Exception ex)
            {
                if(!_isClosed)
                    await _messageService.ShowMessage(
                        LocalizationManager.GetString("Favorites.ErrorTitle"),
                        LocalizationManager.Format("Favorites.RefreshFailed", Environment.NewLine, ex.Message));
            }
        }

        public ICommand Close => _closeCommand ??= new RelayCommand(_fileExplorerModel.Execute_Close, _fileExplorerModel.CanExecute_Close);
        RelayCommand _closeCommand;

        public ICommand Closing => _closingCommand ??= new RelayCommand(_fileExplorerModel.Execute_Closing, _fileExplorerModel.CanExecute_Closing);
        RelayCommand _closingCommand;

        public ICommand Closed => _closedCommand ??= new RelayCommand(ExecuteClosed, _fileExplorerModel.CanExecute_Closed);
        RelayCommand _closedCommand;

        public void Dispose() => ExecuteClosed(null);

        private void ExecuteClosed(object? parameter)
        {
            if(_isClosed) return;
            _isClosed = true;
            CommandManager.RequerySuggested -= RequerySharedCommands;
            foreach(var command in _fileCommands)
                command.Cancel();
            foreach(var item in FolderOpenWithItems)
                (item.Command as IAsyncCommand)?.Cancel();
            if(_sortItems is not null) _sortItems.PropertyChanged -= SortItemsChanged;
            _previewSelection = null;
            Preview.Clear();
            _edit.Dispose();
            RefreshFileCommands();
            _encryptingKeyCommand?.Cancel();
            _encryptCommand?.Cancel();
            _decryptCommand?.Cancel();
            _createProtectedCopyCommand?.Cancel();
            _encryptingKeyCommand?.RaiseCanExecuteChanged();
            RefreshSecurityCommands();
            _navigation.AvailabilityChanged -= RefreshNavigationCommands;
            _loadedCommand?.Cancel();
            foreach(var command in _navigationCommands)
                command.Cancel();
            RefreshNavigationCommands();
            _refreshCommand?.Cancel();
            _refreshCommand?.RaiseCanExecuteChanged();
            _filterDebounceTimer.Stop();
            _flatViewRefreshTimer.Stop();
            _flatViewRefreshCoordinator.Reset();
            CancellationTokenSource? cancellation =
                _flatViewCancellationSource;
            _flatViewCancellationSource = null;
            cancellation?.Cancel();
            _fileExplorerModel.PropertyChanged -= FileExplorerModel_PropertyChanged;
            _selection.AvailabilityChanged -= RefreshSelectionCommands;
            _view.ViewRefreshRequested -= SynchronizeViewAfterOperationAsync;
            _flatViewService.FilesChanged -= FlatViewService_FilesChanged;
            _flatViewService.StopMonitoring();
            Favorites.OpenRequested -= Favorites_OpenRequested;
            LocalizationManager.CultureChanged -= OnCultureChanged;
            if(_childrenView is not null)
                _childrenView.Filter = null;
            _childrenSource.Source = null;
            _fileExplorerModel.Execute_Closed(parameter);
        }

        public ICommand ConfirmSelectionCommand => _confirmSelectionCommand ??=
            new RelayCommand(_ => ConfirmSelection(), _ => CanConfirmSelection());
        RelayCommand? _confirmSelectionCommand;

        public ICommand CancelSelectionCommand => _cancelSelectionCommand ??=
            new RelayCommand(_ => { if(!_isClosed) _windowManager.CloseWindow(WindowId); }, _ => !_isClosed);
        RelayCommand? _cancelSelectionCommand;

        private bool CanConfirmSelection() =>
            !_isClosed && IsPickerMode && !IsCurrentDirectoryUnavailable && !IsArchiveView &&
            !string.IsNullOrWhiteSpace(ResolvePickerSelection());

        private void ConfirmSelection(IFileItem? file = null)
        {
            if(_isClosed || !IsPickerMode || IsCurrentDirectoryUnavailable || IsArchiveView) return;
            string? selection = file?.FullPath ?? ResolvePickerSelection();
            if(string.IsNullOrWhiteSpace(selection)) return;

            if(_fileSelectionHandler is not null)
            {
                file ??= SelectedListItem as IFileItem;
                if(file is not null)
                    _fileSelectionHandler(ExplorerItemOpenService.CaptureCatalog(file, IsFlatViewEnabled ? _flatFiles : null)
                        ?? new MediaCatalogSelection(selection, []));
                return;
            }

            Result = selection;
            _windowManager.CloseWindow(WindowId);
        }

        private string? ResolvePickerSelection()
        {
            ISystemItem? selectedItem = ResolvePickerSelectionItem();
            if(selectedItem is not null)
                return selectedItem.FullPath;
            if(_mode != FileExplorerMode.SelectFolder)
                return null;

            return string.IsNullOrWhiteSpace(CurrentPath) ? null : CurrentPath;
        }

        private ISystemItem? ResolvePickerSelectionItem() => _mode switch
        {
            FileExplorerMode.SelectFile => SelectedListItem as IFileItem,
            FileExplorerMode.SelectFolder => SelectedListItem as IContainerSystemItem,
            _ => null
        };

        private void OnCultureChanged(object? sender, EventArgs args)
        {
            OnPropertyChanged(nameof(ExplorerTitle));
            OnPropertyChanged(nameof(PickerActionText));
            OnPropertyChanged(nameof(PickerPathLabel));
            if(IsFlatViewLoading)
            {
                FlatViewStatus = LocalizationManager.GetString(
                    "Explorer.FlatView.Scanning");
            }
            else
            {
                UpdateFlatViewStatus();
            }
        }

        public ICommand EncryptingKeyCommand => _encryptingKeyCommand ??= ReportedCommand(async (_, token) =>
        {
            Guid id = _windowManager.CreateWindow<Views.KeyInputWindow>();
            _windowManager.ShowWindowDialog(id);
            token.ThrowIfCancellationRequested();
            RefreshSecurityCommands();
            CommandManager.InvalidateRequerySuggested();
            if(_previewSelection is not null)
                await Preview.SelectAsync(_previewSelection, token);
        }, _ => true, "Explorer.EncryptionError");
        private AsyncRelayCommand? _encryptingKeyCommand;

        public ICommand DecryptCommand => _decryptCommand ??= FileSecurityCommand(
            _security.DecryptAsync, selection => selection.CanDecrypt, "Explorer.DecryptionError", clearPreview: true);
        private AsyncRelayCommand? _decryptCommand;

        public ICommand CreateProtectedCopyCommand => _createProtectedCopyCommand ??= FileSecurityCommand(
            _security.CreateProtectedCopiesAsync, selection => selection.CanCreateProtectedCopy, "Explorer.EncryptionError");
        private AsyncRelayCommand? _createProtectedCopyCommand;

        public ICommand EncryptCommand => _encryptCommand ??= FileSecurityCommand(
            _security.EncryptAsync, selection => selection.CanEncrypt, "Explorer.EncryptionError", clearPreview: true);
        private AsyncRelayCommand? _encryptCommand;

        private AsyncRelayCommand FileSecurityCommand(
            Func<IReadOnlyList<ISystemItem>, CancellationToken, Task> execute,
            Func<FileExplorerSelection, bool> permitted, string errorKey, bool clearPreview = false) =>
            ReportedCommand((parameter, token) =>
            {
                var selection = _selection.Resolve(parameter);
                if(!permitted(selection))
                    return Task.CompletedTask;
                if(clearPreview)
                    ClearPreviewBeforeFileMutation();
                return execute(selection.OperationItems, token);
            }, parameter => _security.IsAvailable && permitted(_selection.Resolve(parameter)), errorKey);

        private AsyncRelayCommand ReportedCommand(
            Func<object?, CancellationToken, Task> execute, Func<object?, bool> canExecute, string errorKey)
        {
            Task ReportErrorAsync(Exception exception) => _isClosed || exception is OperationCanceledException
                ? Task.CompletedTask
                : _messageService.ShowMessage(LocalizationManager.GetString(errorKey), exception.Message);

            var command = new AsyncRelayCommand(async (parameter, token) =>
            {
                if(token.IsCancellationRequested) return;
                try { await execute(parameter, token); }
                catch(Exception exception)
                {
                    if(!token.IsCancellationRequested) await ReportErrorAsync(exception);
                }
            }, parameter => !_isClosed && canExecute(parameter));
            command.ExecutionFailed += (_, exception) => _ = ReportErrorAsync(exception);
            return command;
        }

        // The key and file clipboard can change in another explorer.
        private void RequerySharedCommands(object? sender, EventArgs args)
        {
            RefreshSecurityCommands();
            _pasteCommand?.RaiseCanExecuteChanged();
            _createDirectoryCommand?.RaiseCanExecuteChanged();
            _renameClickCommand?.RaiseCanExecuteChanged();
        }

        private void RefreshSecurityCommands()
        {
            _encryptCommand?.RaiseCanExecuteChanged();
            _decryptCommand?.RaiseCanExecuteChanged();
            _createProtectedCopyCommand?.RaiseCanExecuteChanged();
        }

        private void ClearPreviewBeforeFileMutation()
        {
            // Не оставляем устаревший preview для файла, который сейчас будет
            // атомарно заменён или удалён при расшифровке.
            _previewSelection = null;
            Preview.Clear();
        }
    }

    internal sealed class FlatViewRefreshCoordinator
    {
        private bool refreshPending;

        public bool RequestRefresh(bool scanInProgress)
        {
            if(!scanInProgress)
                return true;

            refreshPending = true;
            return false;
        }

        public bool CompleteScan(bool resultApplied)
        {
            bool shouldRefresh = resultApplied && refreshPending;
            refreshPending = false;
            return shouldRefresh;
        }

        public void Reset() => refreshPending = false;
    }
}

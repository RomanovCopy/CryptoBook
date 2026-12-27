using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Services;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;

namespace CryptoBook.Models
{
    public sealed class FileExplorerModel: ViewModelBase, IFileExplorerModel, IExplorerNavigationHost, IDisposable
    {
        private readonly IWindowManager _windowManager;
        private readonly ExplorerSelectionService _selection;
        private readonly ExplorerArchiveService _archives;
        private readonly CancellationTokenSource _lifetime = new();
        private bool _loaded;

        public FileExplorerModel(IDriveManagerService drives, ExplorerSelectionService selection,
            ExplorerArchiveService archives, IWindowManager windowManager)
        {
            ArgumentNullException.ThrowIfNull(drives);
            GetDrives = drives.WritableDrives;
            _selection = selection ?? throw new ArgumentNullException(nameof(selection));
            _archives = archives ?? throw new ArgumentNullException(nameof(archives));
            _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
            WindowClosed = _lifetime.Token;
        }

        public Guid WindowId { get; } = Guid.NewGuid();
        public CancellationToken WindowClosed { get; }
        public ReadOnlyObservableCollection<IDriveItem> GetDrives { get; }
        public IReadOnlyList<IContainerSystemItem> ArchiveDirectories => _archives.Directories;
        IEnumerable<IContainerSystemItem> IExplorerNavigationHost.ExplorerRoots => GetDrives.Concat(ArchiveDirectories);
        private bool _hasPendingRecovery;
        public bool HasPendingRecovery { get => _hasPendingRecovery; private set => SetProperty(ref _hasPendingRecovery, value); }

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
        public bool IsHiddenFilesVisible { get => _isHiddenFilesVisible; set => SetProperty(ref _isHiddenFilesVisible, value); }
        private bool _isHiddenFilesVisible;
        public bool IsFlatViewEnabled { get => _isFlatViewEnabled; set => SetProperty(ref _isFlatViewEnabled, value); }
        private bool _isFlatViewEnabled;
        public ISystemItem? SelectedItem { get => _selectedItem; set => SetProperty(ref _selectedItem, value); }
        private ISystemItem? _selectedItem;
        public ISystemItem? SelectedListItem { get => _selectedListItem; set => SetProperty(ref _selectedListItem, value); }
        private ISystemItem? _selectedListItem;
        public IReadOnlyList<ISystemItem> SelectedItemsSnapshot
        {
            get => _selection.Items;
            set
            {
                if(_selection.SetItems(value))
                    OnPropertyChanged();
            }
        }
        public string CurrentPath { get => _currentPath; private set => SetProperty(ref _currentPath, value); }
        private string _currentPath = string.Empty;
        public string CurrentDisplayPath { get => _currentDisplayPath; private set => SetProperty(ref _currentDisplayPath, value); }
        private string _currentDisplayPath = string.Empty;
        public string AddressText { get => _addressText; set => SetProperty(ref _addressText, value); }
        private string _addressText = string.Empty;
        public bool IsCurrentDirectoryUnavailable
        {
            get => _isCurrentDirectoryUnavailable;
            private set => SetProperty(ref _isCurrentDirectoryUnavailable, value);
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

        void IExplorerNavigationHost.ShowDirectory(IContainerSystemItem directory, string path, string address, ISystemItem? selectedFile)
        {
            if(ArchiveStorageProvider.IsArchive(directory.Location))
                IsFlatViewEnabled = false;

            SelectedItem = directory;
            SelectedListItem = null;
            SelectedItemsSnapshot = [];
            HasPendingRecovery = false;
            CurrentDisplayPath = address;
            CurrentPath = path;
            AddressText = address;
            SetNavigationError(null, string.Empty, false);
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
                HasPendingRecovery = false;
                SelectedListItem = null;
                SelectedItemsSnapshot = [];
            }
        }

        void IExplorerNavigationHost.NotifyArchiveDirectoriesChanged() => OnPropertyChanged(nameof(ArchiveDirectories));

        void IExplorerNavigationHost.SetRecoveryAvailability(bool available) => HasPendingRecovery = available;

        public bool CanExecute_Close(object? obj) => !WindowClosed.IsCancellationRequested && _windowManager.IsWindowOpen(WindowId);

        public void Execute_Close(object? obj)
        {
            // A Closing handler can still veto this request.
            if(!WindowClosed.IsCancellationRequested)
                _windowManager.CloseWindow(WindowId);
        }

        public bool CanExecute_Loaded(object? obj) => !_loaded && !WindowClosed.IsCancellationRequested;

        public void Execute_Loaded(object? obj)
        {
            if(!CanExecute_Loaded(obj)) return;
            var settings = Properties.Settings.Default;
            double width = settings.WindowWidth_FileExplorer;
            double height = settings.WindowHeight_FileExplorer;
            Rect bounds = WindowLayoutDefaults.IsLegacyExplorerSize(width, height)
                ? WindowLayoutDefaults.CreateExplorer(SystemParameters.WorkArea)
                : new Rect(settings.WindowLeft_FileExplorer, settings.WindowTop_FileExplorer, width, height);
            WindowHeight = bounds.Height;
            WindowWidth = bounds.Width;
            WindowLeft = bounds.Left;
            WindowTop = bounds.Top;
            WindowState = settings.WindowState_FileExplorer;
            RightColumnPercent = settings.RightColumnPercent_FileExplorer;
            LeftColumnPercent = settings.LeftColumnPercent_FileExplorer;
            IsHiddenFilesVisible = settings.IsHiddenFilesVisible_FileExplorer;
            _loaded = true;
        }

        public bool CanExecute_Closing(object? obj) => _loaded && !WindowClosed.IsCancellationRequested;

        public void Execute_Closing(object? obj)
        {
            if(!CanExecute_Closing(obj)) return;
            var settings = Properties.Settings.Default;
            settings.WindowHeight_FileExplorer = WindowHeight;
            settings.WindowLeft_FileExplorer = WindowLeft;
            settings.WindowTop_FileExplorer = WindowTop;
            settings.WindowWidth_FileExplorer = WindowWidth;
            settings.WindowState_FileExplorer = WindowState;
            settings.RightColumnPercent_FileExplorer = RightColumnPercent;
            settings.LeftColumnPercent_FileExplorer = LeftColumnPercent;
            settings.IsHiddenFilesVisible_FileExplorer = IsHiddenFilesVisible;
            settings.Save();
        }

        public bool CanExecute_Closed(object? obj) => !WindowClosed.IsCancellationRequested;
        public void Execute_Closed(object? obj) => Dispose();

        public void Dispose()
        {
            if(WindowClosed.IsCancellationRequested) return;
            _lifetime.Cancel();
            _selection.Dispose();
            _archives.Dispose();
            _lifetime.Dispose();
        }
    }
}

using CryptoBook.DTO;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace CryptoBook.Interfaces
{
    public interface IFileExplorerModel:IModel,IWindowWithId,IWindowOptions
    {
        event Func<Task>? ViewRefreshRequested;
        double LeftColumnPercent { get; set; }
        double RightColumnPercent { get; set; }
        bool IsHiddenFilesVisible { get; set; } 
        bool IsFlatViewEnabled { get; set; }
        string CurrentPath { get; }
        string CurrentDisplayPath { get; }
        string AddressText { get; set; }
        bool IsCurrentDirectoryUnavailable { get; }
        FileExplorerNavigationErrorKind? LastNavigationError { get; }
        string NavigationErrorMessage { get; }
        ISystemItem? SelectedItem { get; set; }
        ISystemItem? SelectedListItem { get; set; }
        IReadOnlyList<ISystemItem> SelectedItemsSnapshot { get; set; }
        IReadOnlyList<string> FlatFilePathsSnapshot { get; set; }
        ReadOnlyObservableCollection<IDriveItem>GetDrives { get; }
        IReadOnlyList<IContainerSystemItem> ArchiveDirectories => [];
        Task RefreshDrivesAsync(CancellationToken cancellationToken = default);
        Task RefreshAsync(IContainerSystemItem container, CancellationToken cancellationToken = default);
        Task<bool> NavigateAsync(
            string path,
            FileExplorerNavigationMode mode,
            CancellationToken cancellationToken = default);
        Task RestoreLastDirectoryAsync(
            CancellationToken cancellationToken = default);
        Task<bool> OpenArchiveAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(false);

        Task OpenFolderWithAsync(string path, string verb);
        bool HasPendingRecovery { get; }
        bool CanExecute_SortedCommand(object? obj);
        bool CanExecute_ListViewSelectionChangedCommand(object? obj);
        bool CanExecute_WindowSizeChanged(object? obj);


        void Execute_OpenCommand(object? obj);
        void Execute_OpenWithCommand(object? obj);
        void Execute_RevealInExplorerCommand(object? obj);
        void Execute_SortedCommand(object? obj);
        void Execute_ListViewItemDoubleClickCommand(object? obj);
        void Execute_ListViewSelectionChangedCommand(object? obj);
        void Execute_WindowSizeChanged(object? obj);
    }
}

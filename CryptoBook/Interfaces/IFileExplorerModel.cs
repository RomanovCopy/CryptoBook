using CryptoBook.DTO;

using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace CryptoBook.Interfaces
{
    public interface IFileExplorerModel: IModel, IWindowWithId, IWindowOptions
    {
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
        ReadOnlyObservableCollection<IDriveItem> GetDrives { get; }
        IReadOnlyList<IContainerSystemItem> ArchiveDirectories { get; }
        bool HasPendingRecovery { get; }
    }
}

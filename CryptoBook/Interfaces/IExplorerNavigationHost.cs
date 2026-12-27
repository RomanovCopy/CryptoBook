using CryptoBook.DTO;

namespace CryptoBook.Interfaces;

/// <summary>State of one explorer window, shared by navigation and view synchronization.</summary>
public interface IExplorerNavigationHost: IWindowWithId
{
    CancellationToken WindowClosed { get; }
    bool IsHiddenFilesVisible { get; }
    string CurrentPath { get; }
    ISystemItem? SelectedItem { get; }
    bool IsCurrentDirectoryUnavailable { get; }
    IEnumerable<IContainerSystemItem> ExplorerRoots { get; }
    void ShowDirectory(IContainerSystemItem directory, string path, string address, ISystemItem? selectedFile);
    void SetNavigationError(FileExplorerNavigationErrorKind? kind, string message, bool unavailable);
    void NotifyArchiveDirectoriesChanged();
    void SetRecoveryAvailability(bool available);
}

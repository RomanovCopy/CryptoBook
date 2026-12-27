namespace CryptoBook.Interfaces;

/// <summary>Window state and the refresh that must finish before an operation's progress dialog closes.</summary>
public interface IExplorerOperationHost
{
    bool IsClosed { get; }
    bool IsCurrentDirectoryUnavailable { get; }
    IEnumerable<IContainerSystemItem> ExplorerRoots { get; }
    Task RefreshAffectedContainersAsync(IReadOnlyList<IContainerSystemItem> containers);
}

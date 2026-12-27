using CryptoBook.Interfaces;

using System.Diagnostics;

namespace CryptoBook.Services;

/// <summary>Reconciles the explorer tree, recovery status and visible list before progress closes.</summary>
public sealed class ExplorerViewSynchronizationService(
    IExplorerNavigationHost host,
    ExplorerRefreshService refresh,
    IStorageFacade storage,
    IWindowManager windows,
    IViewRenderSynchronizationService rendering): IExplorerOperationHost
{
    internal event Func<Task>? ViewRefreshRequested;

    public bool IsClosed => host.WindowClosed.IsCancellationRequested;
    public bool IsCurrentDirectoryUnavailable => host.IsCurrentDirectoryUnavailable;
    public IEnumerable<IContainerSystemItem> ExplorerRoots => host.ExplorerRoots;

    internal async Task RefreshRecoveryAvailabilityAsync(CancellationToken token)
    {
        string directory = host.CurrentPath;
        bool available = false;
        try
        {
            available = !IsCurrentDirectoryUnavailable && await refresh.HasPendingRecoveryAsync(directory, token);
        }
        catch(OperationCanceledException) { return; }
        catch(Exception exception) { Debug.WriteLine(exception); }

        if(!IsClosed && !token.IsCancellationRequested && !IsCurrentDirectoryUnavailable &&
           storage.PathsEqual(directory, host.CurrentPath))
            host.SetRecoveryAvailability(available);
    }

    internal Task WaitForRenderAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return windows.FindHostWindow(host.WindowId)?.Window is { IsLoaded: true, IsVisible: true } window
            ? rendering.WaitForRenderAsync(window, token)
            : Task.CompletedTask;
    }

    public async Task RefreshAffectedContainersAsync(IReadOnlyList<IContainerSystemItem> containers)
    {
        // A cancelled operation can leave partial changes. Only closing this window stops reconciliation.
        if(IsClosed) return;
        CancellationToken token = host.WindowClosed;
        try
        {
            try
            {
                foreach(var container in containers)
                    await refresh.RefreshAsync(container, host.IsHiddenFilesVisible, token);
            }
            finally
            {
                // The journal can change even if reloading the directory failed.
                if(!IsClosed && containers.Any(container => storage.PathsEqual(container.FullPath, host.CurrentPath)))
                    await RefreshRecoveryAvailabilityAsync(token);
            }

            if(ViewRefreshRequested is { } handlers)
            {
                foreach(Func<Task> update in handlers.GetInvocationList())
                {
                    token.ThrowIfCancellationRequested();
                    await update();
                }
            }
            await WaitForRenderAsync(token);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
    }
}

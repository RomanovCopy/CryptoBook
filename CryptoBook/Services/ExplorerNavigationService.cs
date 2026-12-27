using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Models;

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;

namespace CryptoBook.Services;

/// <summary>Serializes navigation and observes the current directory for one explorer window.</summary>
public sealed class ExplorerNavigationService
{
    private readonly IDriveManagerService drives;
    private readonly IStorageFacade storage;
    private readonly ILocalFileSystemFacade localFiles;
    private readonly StoragePathDisplayService display;
    private readonly ExplorerRefreshService refresh;
    private readonly ExplorerArchiveService archives;
    private readonly ISystemItemCreateService items;
    private readonly IDocumentSession document;
    private readonly IMessageService messages;
    private readonly IExplorerNavigationHost _host;
    private readonly ExplorerViewSynchronizationService _view;
    private readonly FileExplorerNavigationHistory _history;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IDriveItem? _root;
    private IContainerSystemItem? _selecting;
    private int _pendingTreeSelections;
    private INotifyCollectionChanged? _siblings;
    private bool IsClosed => _host.WindowClosed.IsCancellationRequested;

    internal event Action? AvailabilityChanged;
    internal ExplorerTreeState Tree { get; }
    internal ReadOnlyObservableCollection<IDriveItem> Drives => drives.WritableDrives;
    internal bool CanGoBack => _history.CanGoBack;
    internal bool CanGoForward => _history.CanGoForward;
    internal bool CanGoUp => ParentOf(_host.CurrentPath) is not null;
    internal bool CanGoToDocument => ParentOf(document.FilePath) is not null;

    public ExplorerNavigationService(
        IDriveManagerService drives, IStorageFacade storage, ILocalFileSystemFacade localFiles,
        StoragePathDisplayService display, ExplorerRefreshService refresh, ExplorerArchiveService archives,
        ISystemItemCreateService items, IDocumentSession document, IMessageService messages,
        IExplorerNavigationHost host, ExplorerViewSynchronizationService view)
    {
        this.drives = drives;
        this.storage = storage;
        this.localFiles = localFiles;
        this.display = display;
        this.refresh = refresh;
        this.archives = archives;
        this.items = items;
        this.document = document;
        this.messages = messages;
        _host = host;
        _view = view;
        _history = new FileExplorerNavigationHistory(storage);
        Tree = new ExplorerTreeState(host.WindowClosed);
        ((INotifyCollectionChanged)Drives).CollectionChanged += DrivesChanged;
        document.PropertyChanged += DocumentChanged;
        host.WindowClosed.Register(Detach);
    }

    private void DocumentChanged(object? sender, PropertyChangedEventArgs args)
    {
        if(args.PropertyName is null or "" or nameof(IDocumentSession.FilePath))
            AvailabilityChanged?.Invoke();
    }

    internal async Task RefreshDrivesAsync(CancellationToken token)
    {
        if(IsClosed) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _host.WindowClosed);
        await drives.RefreshAsync(linked.Token);
    }

    internal Task<bool> NavigateAsync(string path, FileExplorerNavigationMode mode, CancellationToken token = default) =>
        RunAsync(ct => NavigateCoreAsync(path, mode, ct), token);

    internal Task<bool> OpenArchiveAsync(string path, CancellationToken token) =>
        RunAsync(ct => NavigateCoreAsync(path, FileExplorerNavigationMode.Standard, ct, openArchive: true),
            token, cancelReturnsFalse: true);

    internal Task GoBackAsync(CancellationToken token) =>
        RunAsync(ct => NavigateCoreAsync(_history.BackPath, FileExplorerNavigationMode.Back, ct), token);

    internal Task GoForwardAsync(CancellationToken token) =>
        RunAsync(ct => NavigateCoreAsync(_history.ForwardPath, FileExplorerNavigationMode.Forward, ct), token);

    internal Task GoUpAsync(CancellationToken token) =>
        RunAsync(ct => NavigateCoreAsync(ParentOf(_host.CurrentPath), FileExplorerNavigationMode.Standard, ct), token);

    internal Task RetryAsync(CancellationToken token) =>
        RunAsync(ct => NavigateCoreAsync(_host.CurrentPath, FileExplorerNavigationMode.Standard, ct), token);

    internal Task GoToDocumentAsync(CancellationToken token) => RunAsync(ct =>
    {
        string? file = document.FilePath;
        return NavigateCoreAsync(ParentOf(file), FileExplorerNavigationMode.Standard, ct, selectFile: file);
    }, token);

    private string? ParentOf(string? path)
    {
        if(IsClosed || !StorageLocation.TryParse(path, out var location) || archives.IsClosed(location))
            return null;
        try
        {
            return storage.GetParent(location) is { } parent ? storage.Format(parent) : null;
        }
        catch(Exception ex) when(ex is ArgumentException or FormatException or IOException or NotSupportedException)
        {
            // A document can outlive its storage provider or its archive session.
            return null;
        }
    }

    internal async Task SelectTreeItemAsync(IContainerSystemItem container)
    {
        // The virtualized tree can report the current node late, while an address or list
        // transition is loading. Do not enqueue it as a new request to go back.
        if(IsClosed || ReferenceEquals(container, _selecting) ||
           (_pendingTreeSelections == 0 && AlreadySelected())) return;

        // When the user selects A, B and A again in the tree, the last click must still run.
        _pendingTreeSelections++;
        try
        {
            await RunAsync(ct => AlreadySelected() ? Task.FromResult(false) :
                NavigateCoreAsync(container.FullPath, FileExplorerNavigationMode.Standard, ct), CancellationToken.None);
        }
        finally { _pendingTreeSelections--; }

        bool AlreadySelected() => IsRedundantTreeSelection(storage, container, _host.SelectedItem,
            _host.CurrentPath, _host.IsCurrentDirectoryUnavailable);
    }

    internal static bool IsRedundantTreeSelection(
        IStorageFacade storage, IContainerSystemItem candidate, ISystemItem? selectedItem,
        string currentPath, bool isCurrentDirectoryUnavailable) =>
        !isCurrentDirectoryUnavailable && ReferenceEquals(selectedItem, candidate) &&
        storage.PathsEqual(candidate.FullPath, currentPath);

    internal Task RestoreLastDirectoryAsync(CancellationToken token) => RunAsync(async ct =>
    {
        string saved = Properties.Settings.Default.LastDirectory_FileExplorer;
        if(!string.IsNullOrWhiteSpace(saved) && await NavigateCoreAsync(saved, FileExplorerNavigationMode.Restore, ct))
            return true;
        ct.ThrowIfCancellationRequested();
        return await NavigateCoreAsync(Drives.FirstOrDefault()?.FullPath, FileExplorerNavigationMode.Restore, ct);
    }, token);

    internal Task<bool> NavigateToInitialDirectoryAsync(string? path, CancellationToken token)
    {
        if(string.IsNullOrWhiteSpace(path)) return Task.FromResult(false);
        if(StorageLocation.TryParse(path, out var location) && location.IsLocal)
        {
            path = location.OpaqueId;
            if(localFiles.FileExists(path))
                path = localFiles.GetParent(path) ?? path;
        }
        return NavigateAsync(path, FileExplorerNavigationMode.Restore, token);
    }

    internal Task ApplyAddressAsync(string address, CancellationToken token) => RunAsync(async ct =>
    {
        string path;
        try
        {
            if(archives.IsAvailable && ArchiveStorageProvider.TrySplitDisplayPath(address, out string archive, out string relative))
            {
                // A failed inner path must not navigate to an intermediate archive root.
                string source = ResolveArchiveSource(archive);
                while(true)
                {
                    var root = await OpenArchiveRootAsync(source, ct);
                    if(root is null) return false;
                    string prefix = storage.FormatDisplayPath(root.Value);
                    if(!ArchiveStorageProvider.TrySplitDisplayPath(relative, out string nested, out string remainder))
                    {
                        path = storage.Format(storage.ResolveDisplayPath(root.Value, prefix + relative));
                        break;
                    }
                    source = storage.Format(storage.ResolveDisplayPath(root.Value, prefix + nested));
                    relative = remainder;
                }
            }
            else
                path = ResolveAddressPath(address);
        }
        catch(OperationCanceledException) { throw; }
        catch(Exception ex)
        {
            if(!IsClosed) await ShowNavigationErrorAsync(display.FormatMessage(address), ex.Message);
            return false;
        }
        return await NavigateCoreAsync(path, FileExplorerNavigationMode.Standard, ct);
    }, token);

    private string ResolveArchiveSource(string archive)
    {
        if(archive.Contains("://", StringComparison.Ordinal) || Path.IsPathFullyQualified(archive))
            return archive;

        // A displayed device path has no provider id. Use the originating drive, also inside nested archives.
        var item = _host.SelectedItem;
        while(item?.Parent is ISystemItem parent) item = parent;
        return item is { Location.IsLocal: false }
            ? storage.Format(storage.ResolveDisplayPath(item.Location, archive))
            : archive;
    }

    private string ResolveAddressPath(string address)
    {
        if(string.IsNullOrWhiteSpace(address) || string.IsNullOrWhiteSpace(_host.CurrentPath) ||
           address.Contains("://", StringComparison.Ordinal))
            return address;

        StorageLocation current = storage.Resolve(_host.CurrentPath);
        if(!ArchiveStorageProvider.IsArchive(current) &&
           (current.IsLocal || Path.IsPathFullyQualified(address) || address.StartsWith("\\\\", StringComparison.Ordinal)))
            return address;

        return storage.Format(storage.ResolveDisplayPath(current, address));
    }

    // Resolve the destination (including history and parent) only once earlier requests have finished.
    private async Task<bool> RunAsync(Func<CancellationToken, Task<bool>> navigate, CancellationToken token,
        bool cancelReturnsFalse = false)
    {
        if(IsClosed) return false;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _host.WindowClosed);
        try
        {
            await _gate.WaitAsync(linked.Token);
            try
            {
                linked.Token.ThrowIfCancellationRequested();
                return await navigate(linked.Token);
            }
            finally { _gate.Release(); }
        }
        catch(OperationCanceledException)
        {
            if(!IsClosed && !_host.IsCurrentDirectoryUnavailable)
                SetNavigationFailure(FileExplorerNavigationErrorKind.OperationCanceled, false);
            if(!cancelReturnsFalse && token.IsCancellationRequested)
                throw;
            return false;
        }
    }

    private async Task<bool> NavigateCoreAsync(string? path, FileExplorerNavigationMode mode,
        CancellationToken token, bool openArchive = false, string? selectFile = null)
    {
        if(path is null) return false;
        if(string.IsNullOrWhiteSpace(path))
        {
            await ShowNavigationErrorAsync(path, LocalizationManager.GetString("Explorer.DirectoryPathRequired"));
            return false;
        }

        try
        {
            if(openArchive || (archives.IsAvailable && StorageLocation.TryParse(path, out var source) &&
                source.IsLocal && ArchivePathPolicy.IsSupportedArchive(source.OpaqueId) && localFiles.FileExists(source.OpaqueId)))
            {
                var root = await OpenArchiveRootAsync(path, token);
                if(root is null) return false;
                path = storage.Format(root.Value);
            }

            var requested = storage.Resolve(path);
            var metadata = await storage.GetMetadataAsync(requested, token);
            token.ThrowIfCancellationRequested();
            string targetPath = storage.Format(metadata?.Location ?? requested);
            var container = await ResolveDirectoryContainerAsync(targetPath, token);
            // Revalidate a loaded directory; a cached snapshot may outlive its source.
            if(container.IsLoaded)
                await RefreshContainerAsync(container, token);
            else
                await refresh.EnsureLoadedAsync(container, _host.IsHiddenFilesVisible, token);

            token.ThrowIfCancellationRequested();
            string address = display.FormatPath(targetPath);
            string? persistent = ArchiveStorageProvider.IsArchive(requested) ? archives.PersistentDirectory(requested) : targetPath;
            var file = selectFile is null ? null : container.Children.FirstOrDefault(item =>
                storage.PathsEqual(item.FullPath, selectFile));

            _history.Commit(_host.CurrentPath, targetPath, mode);
            _selecting = container;
            try
            {
                _host.ShowDirectory(container, targetPath, address, file);
                if(!IsClosed) Tree.Select(container);
            }
            finally { _selecting = null; }
            if(IsClosed) return false;
            ObserveCurrentContainerAvailability(container);
            if(persistent is not null)
                Properties.Settings.Default.LastDirectory_FileExplorer = persistent;
            AvailabilityChanged?.Invoke();
            await _view.RefreshRecoveryAvailabilityAsync(token);
            return true;
        }
        catch(OperationCanceledException) { throw; }
        catch(Exception ex)
        {
            if(!IsClosed)
                await HandleNavigationFailureAsync(path, FileExplorerNavigationErrorClassifier.Classify(ex, path));
            return false;
        }
    }

    private async Task<IContainerSystemItem> ResolveDirectoryContainerAsync(
        string path,
        CancellationToken cancellationToken)
    {
        StorageLocation target = storage.Resolve(path);
        var ancestry = new Stack<StorageLocation>();
        StorageLocation rootLocation = target;
        StorageLocation? parent;
        while((parent = storage.GetParent(rootLocation)) is not null &&
            parent.Value.ProviderId == rootLocation.ProviderId &&
            !ExplorerArchiveService.CrossesSessionBoundary(rootLocation, parent.Value))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ancestry.Push(rootLocation);
            rootLocation = parent.Value;
        }

        IEnumerable<IContainerSystemItem> roots = ArchiveStorageProvider.IsArchive(target)
            ? archives.Directories : Drives;
        IContainerSystemItem root = roots
            .FirstOrDefault(item => storage.AreEquivalent(
                storage.Resolve(item.FullPath),
                rootLocation))
            ?? throw new DirectoryNotFoundException(
                LocalizationManager.Format(
                    "Explorer.RootPathNotFound",
                    display.FormatPath(path)));

        IContainerSystemItem current = root;
        while(ancestry.Count > 0)
        {
            StorageLocation childLocation = ancestry.Pop();
            await refresh.EnsureLoadedAsync(current, _host.IsHiddenFilesVisible, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            Tree.For(current).IsExpanded = true;
            IContainerSystemItem? existing = current.Children
                .OfType<IContainerSystemItem>()
                .FirstOrDefault(item => storage.AreEquivalent(
                    storage.Resolve(item.FullPath),
                    childLocation));

            if(existing is null)
            {
                // A directory may have been created while its physical parent
                // was inactive (for example, while browsing an archive).
                await RefreshContainerAsync(current, cancellationToken);
                existing = current.Children.OfType<IContainerSystemItem>().FirstOrDefault(item =>
                    storage.AreEquivalent(storage.Resolve(item.FullPath), childLocation));
                if(existing is null) throw new DirectoryNotFoundException(
                    storage.FormatDisplayPath(childLocation));
            }

            current = existing;
        }

        return current;
    }

    private Task<Guid> ShowNavigationErrorAsync(string address, string error) =>
        messages.ShowMessage(
            LocalizationManager.GetString(
                "Explorer.OpenDirectoryError"),
            LocalizationManager.Format(
                "Explorer.OpenDirectoryFailed",
                address,
                Environment.NewLine,
                error));

    private async Task<StorageLocation?> OpenArchiveRootAsync(string path, CancellationToken token)
    {
        StorageLocation? pending = null;
        try
        {
            var root = await archives.OpenAsync(_host.WindowId, path, token);
            if(root is null || archives.HasRoot(root.Value)) return root;

            pending = root;
            var metadata = await storage.GetMetadataAsync(root.Value, token) ?? throw new InvalidOperationException();
            var parentLocation = storage.GetParent(root.Value) ?? throw new InvalidOperationException();
            var parent = await ResolveDirectoryContainerAsync(storage.Format(parentLocation), token);
            token.ThrowIfCancellationRequested();
            var directory = items.CreateDirectory(metadata with { Kind = StorageItemKind.Container }, parent);
            Tree.For(parent).IsExpanded = true;
            archives.RegisterRoot(directory);
            pending = null;
            _host.NotifyArchiveDirectoriesChanged();
            return root;
        }
        catch(OperationCanceledException) { return null; }
        catch(Exception exception)
        {
            if(!IsClosed) await messages.ShowMessage(ArchivePathPolicy.Text("Open"), exception.Message);
            return null;
        }
        finally
        {
            if(pending is { } root) archives.ReleaseUnregisteredRoot(root);
        }
    }

    internal async Task ReleaseForDeletionAsync(IReadOnlyList<string> paths, CancellationToken token)
    {
        if(IsClosed) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _host.WindowClosed);
        await _gate.WaitAsync(linked.Token);
        try
        {
            await archives.ReleaseForDeletionAsync(paths, _host.CurrentPath, OnArchiveSessionsClosedAsync, linked.Token);
        }
        finally { _gate.Release(); }
    }

    private async Task OnArchiveSessionsClosedAsync(ClosedArchiveSessions sessions)
    {
        if(IsClosed) return;
        try
        {
            _host.NotifyArchiveDirectoriesChanged();
            if(!sessions.Contains(_host.CurrentPath)) return;
            // The session has already been released, even if the deletion itself was cancelled.
            bool navigated = await NavigateCoreAsync(sessions.FallbackDirectory,
                FileExplorerNavigationMode.Standard, _host.WindowClosed);
            if(!navigated && !IsClosed)
                SetNavigationFailure(FileExplorerNavigationErrorKind.DirectoryNotFound, true);
        }
        finally
        {
            _history.RemoveWhere(sessions.Contains, _host.CurrentPath);
            AvailabilityChanged?.Invoke();
        }
    }

    internal async Task RefreshAsync(IContainerSystemItem container, CancellationToken token)
    {
        if(IsClosed) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _host.WindowClosed);
        try
        {
            await RefreshContainerAsync(container, linked.Token);
            if(!IsClosed && storage.PathsEqual(container.FullPath, _host.CurrentPath))
            {
                _host.SetNavigationError(null, string.Empty, false);
                await _view.RefreshRecoveryAvailabilityAsync(linked.Token);
            }
        }
        catch(OperationCanceledException)
        {
            if(!IsClosed)
                SetNavigationFailure(FileExplorerNavigationErrorKind.OperationCanceled, false);
        }
        catch(Exception ex)
        {
            if(IsClosed) return;
            if(storage.PathsEqual(container.FullPath, _host.CurrentPath))
                await HandleNavigationFailureAsync(_host.CurrentPath,
                    FileExplorerNavigationErrorClassifier.Classify(ex, _host.CurrentPath));
            else
                await messages.ShowMessage(LocalizationManager.GetString("Explorer.RefreshError"), ex.Message);
        }
    }

    private async Task RefreshContainerAsync(IContainerSystemItem container, CancellationToken token)
    {
        await refresh.RefreshAsync(container, _host.IsHiddenFilesVisible, token);
        await _view.WaitForRenderAsync(token);
    }

    private async Task HandleNavigationFailureAsync(
        string path,
        FileExplorerNavigationErrorKind kind)
    {
        bool affectsCurrentDirectory =
            !string.IsNullOrWhiteSpace(_host.CurrentPath) &&
            storage.PathsEqual(path, _host.CurrentPath) &&
            kind != FileExplorerNavigationErrorKind.OperationCanceled;
        if(affectsCurrentDirectory || !_host.IsCurrentDirectoryUnavailable)
            SetNavigationFailure(kind, affectsCurrentDirectory);

        if(!affectsCurrentDirectory)
            await ShowNavigationErrorAsync(display.FormatPath(path), GetNavigationErrorMessage(kind));
    }

    private void SetNavigationFailure(FileExplorerNavigationErrorKind kind, bool unavailable) =>
        _host.SetNavigationError(kind, GetNavigationErrorMessage(kind), unavailable || _host.IsCurrentDirectoryUnavailable);

    private static string GetNavigationErrorMessage(
        FileExplorerNavigationErrorKind kind) =>
        LocalizationManager.GetString(
            kind switch
            {
                FileExplorerNavigationErrorKind.AccessDenied =>
                    "Explorer.Navigation.AccessDenied",
                FileExplorerNavigationErrorKind.DriveNotReady =>
                    "Explorer.Navigation.DriveNotReady",
                FileExplorerNavigationErrorKind.NetworkResourceUnavailable =>
                    "Explorer.Navigation.NetworkUnavailable",
                FileExplorerNavigationErrorKind.OperationCanceled =>
                    "Explorer.Navigation.OperationCanceled",
                _ => "Explorer.Navigation.DirectoryNotFound"
            });

    private void ObserveCurrentContainerAvailability(IContainerSystemItem container)
    {
        StopObservingContainer();
        ISystemItem root = container;
        while(root.Parent is ISystemItem ancestor)
            root = ancestor;
        _root = root as IDriveItem;
        if(_root is not null)
            _root.PropertyChanged += RootChanged;

        if(container.Parent is IContainerSystemItem parent)
        {
            _siblings = (INotifyCollectionChanged)parent.Children;
            _siblings.CollectionChanged += SiblingsChanged;
        }
        CheckCurrentRootAvailability();
    }

    private void StopObservingContainer()
    {
        if(_root is not null) _root.PropertyChanged -= RootChanged;
        if(_siblings is not null) _siblings.CollectionChanged -= SiblingsChanged;
        _root = null;
        _siblings = null;
    }

    private void DrivesChanged(object? sender, NotifyCollectionChangedEventArgs args) =>
        CheckCurrentRootAvailability();

    private void RootChanged(object? sender, PropertyChangedEventArgs args)
    {
        if(args.PropertyName is null or "" or nameof(ISystemItem.Capabilities) or nameof(ISystemItem.StatusText))
            CheckCurrentRootAvailability();
    }

    private void CheckCurrentRootAvailability()
    {
        if(IsClosed || _root is null || string.IsNullOrWhiteSpace(_host.CurrentPath)) return;
        if(!Drives.Contains(_root))
            SetNavigationFailure(FileExplorerNavigationErrorKind.DriveNotReady, true);
        else if(!_root.Location.IsLocal && !_root.Capabilities.HasFlag(StorageProviderCapabilities.Browse))
            SetNavigationFailure(string.Equals(_root.StatusText, "unauthorized", StringComparison.OrdinalIgnoreCase)
                ? FileExplorerNavigationErrorKind.AccessDenied : FileExplorerNavigationErrorKind.DriveNotReady, true);
    }

    private void SiblingsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if(IsClosed || _host.SelectedItem?.Parent is not IContainerSystemItem parent ||
           string.IsNullOrWhiteSpace(_host.CurrentPath)) return;

        var siblings = parent.Children.Concat(archives.Directories.Where(directory => ReferenceEquals(directory.Parent, parent)));
        if(!siblings.Any(item => storage.PathsEqual(item.FullPath, _host.CurrentPath)))
            SetNavigationFailure(FileExplorerNavigationErrorKind.DirectoryNotFound, true);
    }

    private void Detach()
    {
        ((INotifyCollectionChanged)Drives).CollectionChanged -= DrivesChanged;
        document.PropertyChanged -= DocumentChanged;
        StopObservingContainer();
        AvailabilityChanged = null;
        // An in-flight request can still release the semaphore after cancellation.
    }
}

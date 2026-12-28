using CryptoBook.DTO;
using CryptoBook.Interfaces;

using System.Diagnostics;
using System.IO;
using System.Security;

namespace CryptoBook.Services;

public sealed class FileExplorerFlatViewService:
    IFileExplorerFlatViewService
{
    private readonly IFileManagerService fileManagerService;
    private readonly IStorageFacade storage;
    private readonly object monitorGate = new();
    private FileSystemWatcher? watcher;
    private bool disposed;

    public event EventHandler? FilesChanged;

    public FileExplorerFlatViewService(IFileManagerService fileManagerService, IStorageFacade storage)
    {
        this.fileManagerService = fileManagerService ??
            throw new ArgumentNullException(nameof(fileManagerService));
        this.storage = storage ?? throw new ArgumentNullException(nameof(storage));
    }

    public Task<FileExplorerFlatScanResult> ScanAsync(
        string rootPath,
        bool includeHidden,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => ScanCoreAsync(rootPath, includeHidden, cancellationToken), cancellationToken);

    private async Task<FileExplorerFlatScanResult> ScanCoreAsync(
        string rootPath, bool includeHidden, CancellationToken cancellationToken)
    {
        if(string.IsNullOrWhiteSpace(rootPath))
            throw new ArgumentException("Root path is required.", nameof(rootPath));

        StorageLocation root = storage.Resolve(rootPath);
        var files = new List<IFileItem>();
        var pendingDirectories = new Stack<StorageLocation>();
        var visitedDirectories = new HashSet<string>(StringComparer.Ordinal);
        int skippedDirectoryCount = 0;

        pendingDirectories.Push(root);
        while(pendingDirectories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StorageLocation directory = pendingDirectories.Pop();
            if(!visitedDirectories.Add(storage.GetComparisonKey(directory)))
                continue;

            // A pending directory may have disappeared or become a junction since its parent was read.
            if(directory.IsLocal && directory != root && ShouldSkipDirectory(directory.OpaqueId))
            {
                skippedDirectoryCount++;
                continue;
            }

            List<ISystemItem> children;
            try
            {
                children = await fileManagerService.BrowseAsync(
                    storage.Format(directory),
                    null,
                    cancellationToken,
                    includeHidden);
            }
            catch(OperationCanceledException)
            {
                throw;
            }
            catch(Exception exception) when(
                !storage.AreEquivalent(directory, root) &&
                exception is IOException or UnauthorizedAccessException or
                    SecurityException)
            {
                skippedDirectoryCount++;
                continue;
            }

            foreach(ISystemItem child in children)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if(child is IFileItem file)
                    files.Add(file);
                else if(child is IContainerSystemItem)
                    pendingDirectories.Push(child.Location);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        long start = Stopwatch.GetTimestamp();
        IFileItem[] sortedFiles = files
            .OrderBy(
                file => string.Concat(file.Name, file.Extension),
                StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(
                file => file.FullPath,
                StringComparer.OrdinalIgnoreCase)
            .ToArray();
        ExplorerBrowseMetrics.Sort.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        cancellationToken.ThrowIfCancellationRequested();
        return new FileExplorerFlatScanResult(
            sortedFiles,
            skippedDirectoryCount);
    }

    public void StartMonitoring(string rootPath)
    {
        if(string.IsNullOrWhiteSpace(rootPath))
            return;

        StorageLocation root = storage.Resolve(rootPath);
        lock(monitorGate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if(watcher is not null && storage.PathsEqual(watcher.Path, rootPath))
            {
                return;
            }

            StopMonitoringCore();
            if(!root.IsLocal)
                return;

            string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root.OpaqueId));
            if(!Directory.Exists(normalizedRoot))
                return;

            FileSystemWatcher? nextWatcher = null;
            try
            {
                nextWatcher = new FileSystemWatcher(normalizedRoot)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName |
                        NotifyFilters.DirectoryName |
                        NotifyFilters.LastWrite |
                        NotifyFilters.Size |
                        NotifyFilters.Attributes,
                    EnableRaisingEvents = false
                };
                nextWatcher.Created += Watcher_Changed;
                nextWatcher.Deleted += Watcher_Changed;
                nextWatcher.Changed += Watcher_Changed;
                nextWatcher.Renamed += Watcher_Renamed;
                nextWatcher.Error += Watcher_Error;
                watcher = nextWatcher;
                nextWatcher.EnableRaisingEvents = true;
            }
            catch(Exception exception) when(
                exception is ArgumentException or IOException or
                UnauthorizedAccessException or PlatformNotSupportedException or
                SecurityException)
            {
                if(ReferenceEquals(watcher, nextWatcher))
                    watcher = null;
                nextWatcher?.Dispose();
            }
        }
    }

    public void StopMonitoring()
    {
        lock(monitorGate)
            StopMonitoringCore();
    }

    public void Dispose()
    {
        lock(monitorGate)
        {
            if(disposed)
                return;

            disposed = true;
            StopMonitoringCore();
        }
    }

    private void Watcher_Changed(object sender, FileSystemEventArgs e) =>
        NotifyFilesChanged(sender);

    private void Watcher_Renamed(object sender, RenamedEventArgs e) =>
        NotifyFilesChanged(sender);

    private void Watcher_Error(object sender, ErrorEventArgs e) =>
        NotifyFilesChanged(sender);

    private void NotifyFilesChanged(object sender)
    {
        lock(monitorGate)
        {
            if(disposed || !ReferenceEquals(watcher, sender))
                return;
        }

        FilesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StopMonitoringCore()
    {
        if(watcher is null)
            return;

        try
        {
            watcher.EnableRaisingEvents = false;
            watcher.Created -= Watcher_Changed;
            watcher.Deleted -= Watcher_Changed;
            watcher.Changed -= Watcher_Changed;
            watcher.Renamed -= Watcher_Renamed;
            watcher.Error -= Watcher_Error;
            watcher.Dispose();
        }
        finally
        {
            watcher = null;
        }
    }

    private static bool ShouldSkipDirectory(string path)
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch(UnauthorizedAccessException)
        {
            return true;
        }
        catch(IOException)
        {
            return true;
        }
        catch(SecurityException)
        {
            return true;
        }
        finally
        {
            ExplorerBrowseMetrics.Attributes.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
    }
}

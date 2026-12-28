using Autofac;

using CryptoBook.DTO;
using CryptoBook.Injections;
using CryptoBook.Interfaces;
using CryptoBook.Services;

using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;

using Xunit;

namespace CryptoBook.Tests;

public sealed class LocalBrowseTests
{
    [WpfFact]
    public Task SharedFolder_RefreshCannotBeOvertakenByAnOlderLoad() => WpfTestApplication.RunAsync(async app =>
    {
        using var root = new ArchiveTestDirectory();
        var old = new TaskCompletionSource<List<ISystemItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var manager = DispatchProxy.Create<IFileManagerService, FileExplorerProgressTests.PassiveProxy>();
        int reads = 0;
        var latest = new FileItem { FullPath = Path.Combine(root.Path, "new.txt") };
        ((FileExplorerProgressTests.PassiveProxy)manager).Handler = (method, _) =>
            method.Name != nameof(IFileManagerService.BrowseAsync) ? null :
            ++reads == 1 ? old.Task : Task.FromResult<List<ISystemItem>>([latest]);
        using var container = new Startup().ConfigureServices(app, builder => builder.RegisterInstance(manager));
        using var left = container.BeginLifetimeScope();
        using var right = container.BeginLifetimeScope();
        var folder = container.Resolve<IDirectoryItem>();
        folder.FullPath = root.Path;
        var first = left.Resolve<ExplorerRefreshService>();
        var second = right.Resolve<ExplorerRefreshService>();
        var loading = first.EnsureLoadedAsync(folder, false, default);
        using var cancel = new CancellationTokenSource();
        var abandoned = second.RefreshAsync(folder, false, cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned.WaitAsync(TimeSpan.FromSeconds(5)));
        var refreshing = second.RefreshAsync(folder, false, default);
        int readsWhileLoading = reads;
        old.SetResult([new FileItem { FullPath = Path.Combine(root.Path, "old.txt") }]);
        await Task.WhenAll(loading, refreshing);
        Assert.Equal(1, readsWhileLoading);
        Assert.Equal(2, reads);
        Assert.Same(latest, Assert.Single(folder.Children));
        Assert.Same(folder, latest.Parent);
    });

    [WpfFact]
    public Task FlatScan_StaysOffDispatcherEvenWhenProviderCompletesSynchronously() =>
        WpfTestApplication.RunAsync(async app =>
        {
            using var root = new ArchiveTestDirectory();
            var manager = DispatchProxy.Create<IFileManagerService, FileExplorerProgressTests.PassiveProxy>();
            using var cancel = new CancellationTokenSource();
            bool? onDispatcher = null;
            ((FileExplorerProgressTests.PassiveProxy)manager).Handler = (method, _) =>
            {
                if(method.Name != nameof(IFileManagerService.BrowseAsync))
                    return null;
                onDispatcher = app.Dispatcher.CheckAccess();
                cancel.Cancel();
                return Task.FromResult<List<ISystemItem>>([]);
            };
            using var flat = new FileExplorerFlatViewService(manager, new StorageFacade([new LocalStorageProvider()]));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => flat.ScanAsync(root.Path, false, cancel.Token));
            Assert.False(onDispatcher);
        });

    [WpfFact]
    public Task Browse_UsesEnumeratedMetadataAndOneParent() => WpfTestApplication.RunAsync(async app =>
    {
        using var root = new ArchiveTestDirectory();
        string folder = Directory.CreateDirectory(Path.Combine(root.Path, "zzz")).FullName;
        string path = Path.Combine(root.Path, "a.b.txt");
        File.WriteAllBytes(path, [1, 2, 3]);
        var calls = new List<StorageItemMetadata?>();
        using var container = new Startup().ConfigureServices(app, builder =>
            ObserveCreation(builder, (child, metadata) =>
            {
                if(Path.GetDirectoryName(child) == root.Path)
                    calls.Add(metadata);
            }));
        var manager = container.Resolve<IFileManagerService>();
        var items = await manager.BrowseAsync(root.Path);
        Assert.Equal([folder, path], items.Select(item => item.FullPath));
        Assert.IsAssignableFrom<IDirectoryItem>(items[0]);
        var file = Assert.IsAssignableFrom<IFileItem>(items[1]);
        Assert.Equal("a.b", file.Name);
        Assert.Equal(".txt", file.Extension);
        Assert.Equal(3, file.Size);
        Assert.Equal(File.GetLastWriteTime(path), file.LastWriteTimeUtc);
        Assert.Same(items[0].Parent, file.Parent);
        Assert.Equal(root.Path, file.Parent!.FullPath);
        Assert.Equal(Path.GetDirectoryName(root.Path), file.Parent.Parent!.FullPath);
        Assert.Equal(Path.GetPathRoot(path), file.RootDirectory);
        Assert.Equal(2, calls.Count);
        Assert.All(calls, Assert.NotNull);
        Assert.Equal(3, Assert.Single(calls, m => m!.Kind == StorageItemKind.File)!.Size);
    });

    [WpfFact]
    public Task Browse_FiltersHiddenAndDeniedDirectoriesButKeepsEmptyOnes() => WpfTestApplication.RunAsync(async app =>
    {
        using var root = new ArchiveTestDirectory();
        string empty = Directory.CreateDirectory(Path.Combine(root.Path, "empty")).FullName;
        var hidden = Directory.CreateDirectory(Path.Combine(root.Path, "hidden"));
        hidden.Attributes |= FileAttributes.Hidden;
        string path = Path.Combine(root.Path, "hidden.txt");
        File.WriteAllText(path, "test");
        var denied = Directory.CreateDirectory(Path.Combine(root.Path, "denied"));
        using var identity = WindowsIdentity.GetCurrent();
        var original = denied.GetAccessControl();
        var permissions = denied.GetAccessControl();
        permissions.AddAccessRule(new FileSystemAccessRule(identity.User!,
            FileSystemRights.ListDirectory, AccessControlType.Deny));
        using var container = new Startup().ConfigureServices(app);
        var manager = container.Resolve<IFileManagerService>();
        try
        {
            File.SetAttributes(path, FileAttributes.Hidden | FileAttributes.ReadOnly);
            denied.SetAccessControl(permissions);
            Assert.Equal(empty, Assert.Single(await manager.BrowseAsync(root.Path)).FullPath);
            var all = await manager.BrowseAsync(root.Path, includeHidden: true);
            Assert.Equal(3, all.Count);
            Assert.Contains(all, item => item.FullPath == hidden.FullName);
            Assert.DoesNotContain(all, item => item.FullPath == denied.FullName);
            var raw = await container.Resolve<IStorageFacade>().GetChildrenAsync(StorageLocation.Parse(root.Path));
            Assert.Contains(raw, item => item.Location.OpaqueId == denied.FullName);
            Assert.DoesNotContain(raw, item => item.IsHidden);
            var file = Assert.IsAssignableFrom<IFileItem>(all[^1]);
            Assert.True(file.IsHidden);
            Assert.True(file.IsReadOnly);
            var deniedError = await Assert.ThrowsAsync<IOException>(() => manager.BrowseAsync(denied.FullName));
            Assert.IsType<UnauthorizedAccessException>(deniedError.InnerException);
        }
        finally
        {
            var restore = new DirectorySecurity();
            restore.SetSecurityDescriptorBinaryForm(original.GetSecurityDescriptorBinaryForm(), AccessControlSections.Access);
            denied.SetAccessControl(restore);
            File.SetAttributes(path, FileAttributes.Normal);
        }
    });

    [WpfFact]
    public Task FlatScan_SkipsJunctionAndDisappearingChildAndSortsByNameThenPath() => WpfTestApplication.RunAsync(async app =>
    {
        using var root = new ArchiveTestDirectory();
        var target = Directory.CreateDirectory(Path.Combine(root.Path, "target"));
        string vanishing = Directory.CreateDirectory(Path.Combine(root.Path, "vanishing")).FullName;
        string alpha = Path.Combine(root.Path, "alpha.txt");
        string nested = Path.Combine(target.FullName, "Alpha.txt");
        string last = Path.Combine(root.Path, "z.txt");
        foreach(string file in new[] { alpha, nested, last })
            File.WriteAllText(file, "1");

        // A junction does not require developer mode or the symbolic-link privilege.
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            "/d /c mklink /J link target")
        {
            WorkingDirectory = root.Path, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        })!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        using var container = new Startup().ConfigureServices(app, builder =>
            ObserveCreation(builder, (child, _) =>
            {
                if(child == vanishing)
                    Directory.Delete(vanishing);
            }));
        var flat = container.Resolve<IFileExplorerFlatViewService>();
        var result = await flat.ScanAsync(root.Path, false);
        Assert.Equal(2, result.SkippedDirectoryCount);
        Assert.Equal([alpha, nested, last], result.Files.Select(file => file.FullPath));
        Assert.Equal(target.FullName, result.Files[1].Parent!.FullPath);
        var normal = await container.Resolve<IFileManagerService>().BrowseAsync(root.Path);
        Assert.Contains(normal, item => item.Name == "link" && item is IDirectoryItem);
    });

    [WpfFact]
    public Task Browse_MissingFolderAndCancellationOnLastItemDoNotReturnSuccess() => WpfTestApplication.RunAsync(async app =>
    {
        using var root = new ArchiveTestDirectory();
        string path = Path.Combine(root.Path, "only.txt");
        File.WriteAllText(path, "1");
        using var cancel = new CancellationTokenSource();
        using var container = new Startup().ConfigureServices(app, builder =>
            ObserveCreation(builder, (child, _) =>
            {
                if(child == path)
                    cancel.Cancel();
            }));
        var manager = container.Resolve<IFileManagerService>();
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
            manager.BrowseAsync(Path.Combine(root.Path, "gone")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.BrowseAsync(root.Path, ct: cancel.Token));
    });

    internal static void ObserveCreation(ContainerBuilder builder, Action<string, StorageItemMetadata?> observe) =>
        builder.RegisterDecorator<ISystemItemCreateService>((_, _, inner) => new ObservingFactory(inner, observe));

    private sealed class ObservingFactory(ISystemItemCreateService inner,
        Action<string, StorageItemMetadata?> observe) : ISystemItemCreateService
    {
        public IDriveItem CreateRoot(string path) => inner.CreateRoot(path);
        public IDriveItem CreateRoot(StorageItemMetadata metadata) => inner.CreateRoot(metadata);

        public IDirectoryItem CreateDirectory(string path, ISystemItem? parent)
        {
            observe(path, null);
            return inner.CreateDirectory(path, parent);
        }

        public IDirectoryItem CreateDirectory(StorageItemMetadata metadata, ISystemItem parent)
        {
            observe(metadata.Location.ToString(), metadata);
            return inner.CreateDirectory(metadata, parent);
        }

        public IFileItem CreateFile(string path, ISystemItem? parent)
        {
            observe(path, null);
            return inner.CreateFile(path, parent);
        }

        public IFileItem CreateFile(StorageItemMetadata metadata, ISystemItem parent)
        {
            observe(metadata.Location.ToString(), metadata);
            return inner.CreateFile(metadata, parent);
        }
    }
}

using Autofac;

using CryptoBook.Behaviors;
using CryptoBook.DTO;
using CryptoBook.Injections;
using CryptoBook.Interfaces;
using CryptoBook.Security;
using CryptoBook.Services;

using Microsoft.Xaml.Behaviors;

using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

using Xunit;

namespace CryptoBook.Tests;

[Collection("Settings UI")]
public sealed class FileExplorerSelectionCommandTests
{
    [WpfFact]
    public Task ListSelection_PreparesOnceAndReusesTopLevelItemsForCommands() => WpfTestApplication.RunAsync(app =>
    {
        using var container = new Startup().ConfigureServices(app);
        var storage = DispatchProxy.Create<IStorageFacade, CountingStorage>();
        var calls = (CountingStorage)storage;
        calls.Inner = container.Resolve<IStorageFacade>();
        using var scope = container.BeginLifetimeScope(builder =>
        {
            builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>()));
            builder.RegisterInstance(storage);
            // Count the clipboard too. The default singleton resolves storage from the root scope.
            builder.RegisterInstance<IFileClipboardService>(new FileClipboardService(storage));
        });
        var vm = scope.Resolve<IFileExplorerViewModel>();
        var clipboard = scope.Resolve<IFileClipboardService>();
        var keys = scope.Resolve<IKeyProvider>();
        try
        {
            var parent = scope.Resolve<IDirectoryItem>();
            parent.FullPath = @"C:\work";
            var folder = scope.Resolve<IDirectoryItem>();
            folder.FullPath = @"C:\work\folder";
            folder.Parent = parent;
            var items = Enumerable.Range(0, 1000).Select(i => new FileItem
            {
                FullPath = $@"C:\work\folder\sub\{i}.txt", Parent = folder,
                Capabilities = StorageProviderCapabilities.Read
            }).Cast<ISystemItem>().Append(folder).ToArray();
            var list = new ListView { ItemsSource = items, SelectionMode = SelectionMode.Extended };
            var behavior = new ListViewSelectionSnapshotBehavior();
            BindingOperations.SetBinding(behavior, ListViewSelectionSnapshotBehavior.SelectionSnapshotProperty,
                new Binding(nameof(vm.SelectedItemsSnapshot)) { Source = vm, Mode = BindingMode.TwoWay });
            Interaction.GetBehaviors(list).Add(behavior);

            calls.Keys = calls.Parents = 0;
            list.SelectAll();
            var selected = vm.SelectedItemsSnapshot;
            Assert.Same(behavior.SelectionSnapshot, selected);
            Assert.Equal(items.Length, selected.Count);
            Assert.InRange(calls.Keys, items.Length, items.Length + 4);
            Assert.InRange(calls.Parents, items.Length, items.Length + 4);
            calls.Report("SelectAll");
            calls.Keys = calls.Parents = 0;
            Assert.False(vm.EncryptCommand.CanExecute(selected));
            keys.SetKey("selection-test-only");
            for(int i = 0; i < 10; i++)
            {
                Assert.True(vm.CopyPathCommand.CanExecute(selected));
                Assert.True(vm.CopyCommand.CanExecute(selected));
                Assert.True(vm.CutCommand.CanExecute(selected));
                Assert.True(vm.DeleteCommand.CanExecute(selected));
                Assert.True(vm.MoveCommand.CanExecute(selected));
                Assert.True(vm.EncryptCommand.CanExecute(selected));
                Assert.True(vm.DecryptCommand.CanExecute(selected));
                Assert.True(vm.CreateProtectedCopyCommand.CanExecute(selected));
                Assert.True(vm.CreateArchiveCommand.CanExecute(null));
                Assert.False(vm.BatchRenameCommand.CanExecute(null));
                Assert.False(vm.OpenCommand.CanExecute(selected));
                Assert.False(vm.PropertiesCommand.CanExecute(selected));
            }
            calls.Report("10 command polls");
            Assert.Equal((0, 0), (calls.Keys, calls.Parents));
            vm.CopyCommand.Execute(selected);
            Assert.Equal([folder.FullPath], clipboard.GetData().SourcePaths);
            calls.Report("Copy including clipboard");
            Assert.Equal((0, 0), (calls.Keys, calls.Parents));

            folder.Parent = null;
            Assert.False(vm.MoveCommand.CanExecute(selected));
            folder.Capabilities = StorageProviderCapabilities.Delete;
            Assert.False(vm.CopyCommand.CanExecute(selected));
            Assert.True(vm.DeleteCommand.CanExecute(selected));
            Assert.False(vm.CreateArchiveCommand.CanExecute(null));
            calls.Report("Parent and permissions");
            Assert.Equal((0, 0), (calls.Keys, calls.Parents));

            folder.FullPath = @"C:\work\other";
            Assert.True(calls.Keys > 0);
            Assert.False(vm.DeleteCommand.CanExecute(selected));
            list.UnselectAll();
            Assert.Empty(vm.SelectedItemsSnapshot);
            Assert.False(vm.CopyCommand.CanExecute(vm.SelectedItemsSnapshot));
            Interaction.GetBehaviors(list).Remove(behavior);
        }
        finally { vm.Closed.Execute(null); }
    });

    [WpfFact]
    public Task ChangedSelection_TracksPathsAndIgnoresDetachedItemsAndUnrelatedTreeCommands() =>
        WpfTestApplication.RunAsync(app =>
        {
            using var container = new Startup().ConfigureServices(app);
            using var scope = container.BeginLifetimeScope(builder =>
                builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>())));
            var vm = scope.Resolve<IFileExplorerViewModel>();
            try
            {
                var first = new FileItem { FullPath = @"C:\one.txt" };
                var second = new FileItem { FullPath = @"C:\ONE.txt", Capabilities = StorageProviderCapabilities.Read };
                var source = new List<ISystemItem> { first, second };
                vm.SelectedItemsSnapshot = source;
                var selected = vm.SelectedItemsSnapshot;
                source.Clear();
                Assert.True(vm.DeleteCommand.CanExecute(selected));
                Assert.False(vm.DeleteCommand.CanExecute(new[] { second }));
                Assert.True(vm.DeleteCommand.CanExecute(selected));
                second.FullPath = @"C:\two.txt";
                Assert.False(vm.DeleteCommand.CanExecute(selected));
                second.FullPath = "android://invalid";
                Assert.False(vm.CopyCommand.CanExecute(selected));
                Assert.False(vm.CopyPathCommand.CanExecute(selected));
                second.FullPath = "";
                Assert.False(vm.CopyCommand.CanExecute(selected));
                Assert.False(vm.CopyPathCommand.CanExecute(selected));
                Assert.False(vm.CreateArchiveCommand.CanExecute(null));
                vm.CopyCommand.Execute(selected);
                Assert.True(scope.Resolve<IFileClipboardService>().GetData().IsEmpty);
                second.FullPath = @"C:\two.txt";
                Assert.True(vm.CopyCommand.CanExecute(selected));
                var drive = scope.Resolve<IDriveItem>();
                drive.FullPath = @"C:\";
                vm.SelectedItemsSnapshot = [drive, first];
                Assert.True(vm.CopyPathCommand.CanExecute(vm.SelectedItemsSnapshot));
                Assert.False(vm.CopyCommand.CanExecute(vm.SelectedItemsSnapshot));
                Assert.False(vm.DeleteCommand.CanExecute(vm.SelectedItemsSnapshot));
                vm.SelectedItemsSnapshot = [first];
                second.FullPath = "android://invalid";
                Assert.True(vm.CopyCommand.CanExecute(vm.SelectedItemsSnapshot));
            }
            finally { vm.Closed.Execute(null); }
        });

    [WpfFact]
    public Task SelectionChanges_RefreshBoundRelayAndAsyncCommands() => WpfTestApplication.RunAsync(async app =>
    {
        using var container = new Startup().ConfigureServices(app);
        using var scope = container.BeginLifetimeScope(builder =>
            builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>())));
        var vm = scope.Resolve<IFileExplorerViewModel>();
        try
        {
            var file = new FileItem { FullPath = @"C:\file.txt", Name = "file", Extension = ".txt" };
            vm.SelectedItemsSnapshot = [file];
            var archive = new Button { Command = vm.OpenArchiveCommand };
            var copy = new Button { Command = vm.CopyCommand, CommandParameter = vm.SelectedItemsSnapshot };
            var open = new Button { Command = vm.OpenCommand, CommandParameter = vm.SelectedItemsSnapshot };
            var openWith = new Button { Command = vm.OpenWithCommand, CommandParameter = vm.SelectedItemsSnapshot };
            Assert.False(archive.IsEnabled);
            Assert.True(copy.IsEnabled);
            Assert.True(open.IsEnabled);
            Assert.True(openWith.IsEnabled);
            file.IsEditing = true;
            Assert.False(open.IsEnabled);
            file.IsEditing = false;
            file.Capabilities = StorageProviderCapabilities.Read;
            Assert.False(open.IsEnabled);
            Assert.False(openWith.IsEnabled);
            file.Extension = ".zip";
            file.Capabilities = StorageProviderCapabilities.Delete;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(archive.IsEnabled);
            Assert.True(open.IsEnabled);
            Assert.False(copy.IsEnabled);
            vm.SelectedItemsSnapshot = [];
            Assert.False(archive.IsEnabled);
        }
        finally { vm.Closed.Execute(null); }
    });

    [WpfFact]
    public Task CopyAndCut_PreserveAndroidCaseAndCollapseMtpAliases() => WpfTestApplication.RunAsync(app =>
    {
        using var container = new Startup().ConfigureServices(app);
        using var scope = container.BeginLifetimeScope(builder =>
            builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>())));
        var vm = scope.Resolve<IFileExplorerViewModel>();
        var clipboard = scope.Resolve<IFileClipboardService>();
        try
        {
            FileItem FileAt(StorageLocation location) => new()
            {
                Location = location, Capabilities = StorageProviderCapabilities.Read | StorageProviderCapabilities.Delete
            };
            var upper = FileAt(AndroidLocatorCodec.Encode("phone", "/storage/emulated/0/A.txt"));
            var lower = FileAt(AndroidLocatorCodec.Encode("phone", "/storage/emulated/0/a.txt"));
            var mtp = FileAt(WpdLocatorCodec.Encode("phone", "/Download/report.txt"));
            var alias = FileAt(WpdLocatorCodec.Encode("PHONE", "/download/REPORT.txt"));
            vm.SelectedItemsSnapshot = [upper, lower, mtp, alias];
            var selected = vm.SelectedItemsSnapshot;
            string[] expected = [upper.FullPath, lower.FullPath, mtp.FullPath];
            Assert.Equal(4, selected.Count);
            vm.CopyCommand.Execute(selected);
            Assert.Equal(ClipboardOperationKind.Copy, clipboard.GetData().Operation);
            Assert.Equal(expected, clipboard.GetData().SourcePaths);
            vm.CutCommand.Execute(selected);
            Assert.Equal(ClipboardOperationKind.Move, clipboard.GetData().Operation);
            upper.FullPath = "android://invalid";
            Assert.False(vm.CutCommand.CanExecute(selected));
            Assert.Equal(expected, clipboard.GetData().SourcePaths);
        }
        finally { vm.Closed.Execute(null); }
    });

    [WpfFact]
    public Task ClosedArchive_DisablesTheEntireSelectionWithoutItemNotifications() =>
        WpfTestApplication.RunAsync(async app =>
        {
            using var directory = new ArchiveTestDirectory();
            string path = Path.Combine(directory.Path, "test.zip");
            using(var zip = ZipFile.Open(path, ZipArchiveMode.Create))
                zip.CreateEntry("note.txt");
            using var container = new Startup().ConfigureServices(app);
            using var scope = container.BeginLifetimeScope(builder =>
                builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>())));
            var vm = scope.Resolve<IFileExplorerViewModel>();
            var archives = scope.Resolve<ArchiveStorageProvider>();
            try
            {
                var root = await archives.MountAsync(vm.WindowId, path, null, default);
                var entry = new FileItem
                {
                    Location = archives.GetChild(root, "note.txt"), Capabilities = StorageProviderCapabilities.Read
                };
                vm.SelectedItemsSnapshot = [entry, new FileItem { FullPath = path }];
                var selected = vm.SelectedItemsSnapshot;
                Assert.True(vm.CopyCommand.CanExecute(selected));
                archives.CloseOwner(vm.WindowId);
                Assert.False(vm.CopyCommand.CanExecute(selected));
                Assert.False(vm.CopyPathCommand.CanExecute(selected));
                vm.CopyCommand.Execute(selected);
                Assert.True(scope.Resolve<IFileClipboardService>().GetData().IsEmpty);
                Assert.False(vm.CopyCommand.CanExecute(entry));
                Assert.False(vm.OpenCommand.CanExecute(entry));
                Assert.False(vm.ListViewItemDoubleClickCommand.CanExecute(entry));
                Assert.False(vm.DetailedPropertiesCommand.CanExecute(entry));
            }
            finally { vm.Closed.Execute(null); }
        });

    [WpfFact]
    public Task ChangedSelection_StopsTrackingReplacedAndClosedItems() => WpfTestApplication.RunAsync(app =>
    {
        using var container = new Startup().ConfigureServices(app);
        using var scope = container.BeginLifetimeScope(builder =>
            builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>())));
        var vm = scope.Resolve<IFileExplorerViewModel>();
        var first = new TrackedFile { FullPath = @"C:\one.txt" };
        var second = new TrackedFile { FullPath = @"C:\two.txt" };
        try
        {
            vm.SelectedItemsSnapshot = [first, second];
            var selected = vm.SelectedItemsSnapshot;
            vm.SelectedItemsSnapshot = selected;
            Assert.Equal(1, first.Subscriptions);
            Assert.Equal(1, second.Subscriptions);
            Assert.True(vm.BatchRenameCommand.CanExecute(null));
            first.IsEditing = true;
            Assert.False(vm.BatchRenameCommand.CanExecute(null));
            Assert.False(vm.CreateArchiveCommand.CanExecute(null));
            first.IsEditing = false;
            Assert.True(vm.BatchRenameCommand.CanExecute(null));
            vm.SelectedItemsSnapshot = [second];
            Assert.Equal(0, first.Subscriptions);
            Assert.Equal(1, second.Subscriptions);
        }
        finally { vm.Closed.Execute(null); }
        Assert.Equal(0, second.Subscriptions);
        vm.SelectedItemsSnapshot = [first];
        Assert.Empty(vm.SelectedItemsSnapshot);
        Assert.Equal(0, first.Subscriptions);
        Assert.False(vm.CopyCommand.CanExecute(second));
    });

    [WpfFact]
    public Task SortCommand_TracksChildrenAndCancelsQueuedSortOnClose() => WpfTestApplication.RunAsync(async app =>
    {
        var dispatcher = DispatchProxy.Create<IDispatcherService, FileExplorerProgressTests.PassiveProxy>();
        TaskCompletionSource? gate = null;
        async Task DispatchAsync(Action action)
        {
            if(gate is not null) await gate.Task;
            action();
        }
        ((FileExplorerProgressTests.PassiveProxy)dispatcher).Handler = (method, args) =>
            method.Name == nameof(IDispatcherService.InvokeAsync) ? DispatchAsync((Action)args![0]!) : null;
        using var container = new Startup().ConfigureServices(app);
        using var scope = container.BeginLifetimeScope(builder =>
            builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>())));
        var vm = scope.Resolve<IFileExplorerViewModel>();
        var folder = new DirectoryItem(dispatcher, scope.Resolve<IDirectoryMonitoringService>(),
            scope.Resolve<ISystemItemCreateService>(), new SystemItemSortService()) { FullPath = @"C:\work" };
        var first = new FileItem { FullPath = @"C:\work\a.txt", Name = "a", Size = 2 };
        var second = new FileItem { FullPath = @"C:\work\b.txt", Name = "b", Size = 1 };
        var sort = Assert.IsAssignableFrom<IAsyncCommand>(vm.SortedCommand);
        var button = new Button { Command = sort, CommandParameter = "Name" };
        vm.SelectedItem = folder;
        await folder.AddChildAsync([second], item => item.FullPath);
        Assert.False(button.IsEnabled);
        await folder.AddChildAsync([first], item => item.FullPath);
        Assert.True(button.IsEnabled);
        await sort.ExecuteAsync("Name");
        Assert.Equal([first, second], folder.Children);
        gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task pending = sort.ExecuteAsync("Size");
        Assert.True(sort.IsRunning);
        Assert.False(button.IsEnabled);
        vm.Closed.Execute(null);
        gate.SetResult();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal([first, second], folder.Children);
        Assert.False(button.IsEnabled);
    });

    [WpfFact]
    public Task DisposingScopeWithoutClosed_DetachesRowsAndCancelsPreview() => WpfTestApplication.RunAsync(async app =>
    {
        var previews = new DelayedPreviews();
        using var container = new Startup().ConfigureServices(app);
        var file = new TrackedFile { FullPath = @"C:\one.txt", Name = "one" };
        IFileExplorerViewModel vm;
        using(var scope = container.BeginLifetimeScope(builder =>
        {
            builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>()));
            builder.RegisterInstance<IFilePreviewService>(previews);
        }))
        {
            vm = scope.Resolve<IFileExplorerViewModel>();
            vm.SelectedItemsSnapshot = [file];
            vm.ListViewSelectionChangedCommand.Execute(file);
            Assert.Equal(1, file.Subscriptions);
            Assert.False(Assert.Single(previews.Loads).Token.IsCancellationRequested);
        }

        Assert.Equal(0, file.Subscriptions);
        Assert.True(previews.Loads[0].Token.IsCancellationRequested);
        previews.Loads[0].Result.SetResult(new FilePreviewContent(FilePreviewKind.Text, Text: "late"));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(FilePreviewKind.Empty, vm.Preview.PreviewKind);
        Assert.False(vm.Loaded.CanExecute(null));
        Assert.False(vm.ListViewSelectionChangedCommand.CanExecute(file));
        Assert.Null(vm.ChildrenView.Filter);
    });

    [WpfFact]
    public Task Preview_LastSelectionWinsAndCloseCancelsPendingLoad() => WpfTestApplication.RunAsync(async app =>
    {
        var previews = new DelayedPreviews();
        using var container = new Startup().ConfigureServices(app);
        using var scope = container.BeginLifetimeScope(builder =>
        {
            builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>()));
            builder.RegisterInstance<IFilePreviewService>(previews);
        });
        var vm = scope.Resolve<IFileExplorerViewModel>();
        var first = new FileItem { FullPath = @"C:\one.txt", Name = "one" };
        var last = new FileItem { FullPath = @"C:\two.txt", Name = "two" };
        var select = vm.ListViewSelectionChangedCommand;
        select.Execute(first);
        select.Execute(last);
        Assert.True(previews.Loads[0].Token.IsCancellationRequested);
        previews.Loads[1].Result.SetResult(new FilePreviewContent(FilePreviewKind.Text, Text: "last"));
        previews.Loads[0].Result.SetResult(new FilePreviewContent(FilePreviewKind.Text, Text: "first"));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal("two", vm.Preview.FileName);
        Assert.Equal("last", vm.Preview.Text);

        select.Execute(first);
        vm.Closed.Execute(null);
        previews.Loads[2].Result.SetResult(new FilePreviewContent(FilePreviewKind.Text, Text: "late"));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.True(previews.Loads[2].Token.IsCancellationRequested);
        Assert.Equal(FilePreviewKind.Empty, vm.Preview.PreviewKind);
        Assert.False(select.CanExecute(last));
        select.Execute(last);
        Assert.Equal(3, previews.Loads.Count);
    });

    private sealed class DelayedPreviews: IFilePreviewService
    {
        public List<(CancellationToken Token, TaskCompletionSource<FilePreviewContent> Result)> Loads { get; } = [];
        public Task<FilePreviewContent> LoadAsync(IFileItem file, CancellationToken cancellationToken = default)
        {
            var result = new TaskCompletionSource<FilePreviewContent>(TaskCreationOptions.RunContinuationsAsynchronously);
            Loads.Add((cancellationToken, result));
            return result.Task;
        }
    }

    private sealed class TrackedFile: FileItem
    {
        public int Subscriptions { get; private set; }
        public override event PropertyChangedEventHandler? PropertyChanged
        {
            add { base.PropertyChanged += value; Subscriptions++; }
            remove { base.PropertyChanged -= value; Subscriptions--; }
        }
    }

    public class CountingStorage: DispatchProxy
    {
        public IStorageFacade Inner { get; set; } = null!;
        public int Keys, Parents;

        public void Report(string action) => TestContext.Current.TestOutputHelper?.WriteLine(
            $"{action}: GetComparisonKey={Keys}, GetParent={Parents}");

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if(targetMethod!.Name == nameof(IStorageFacade.GetComparisonKey)) Keys++;
            if(targetMethod.Name == nameof(IStorageFacade.GetParent)) Parents++;
            return targetMethod.Invoke(Inner, BindingFlags.DoNotWrapExceptions, null, args, null);
        }
    }
}

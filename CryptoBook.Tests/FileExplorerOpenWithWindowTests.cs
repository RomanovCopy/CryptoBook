using Autofac;

using CryptoBook.Infrastructure;
using CryptoBook.Injections;
using CryptoBook.Interfaces;
using CryptoBook.Services;
using CryptoBook.Validation;
using CryptoBook.ViewModels;
using CryptoBook.Views;

using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

using FileDropRequest = CryptoBook.DTO.FileDropRequest;
using FileExplorerFlatScanResult = CryptoBook.DTO.FileExplorerFlatScanResult;
using FileTransferKind = CryptoBook.DTO.FileTransferKind;
using LaunchResult = CryptoBook.DTO.LaunchResult;
using WorkspaceFileOpenResult = CryptoBook.DTO.WorkspaceFileOpenResult;

using Xunit;

namespace CryptoBook.Tests;

[Collection("Settings UI")]
public sealed class FileExplorerOpenWithWindowTests
{
    internal static ResourceDictionary[] InstallWindowResources(Application app)
    {
        MemorySettingsProvider.Install();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Resources["Res"] = new ResourceWrapper();
        app.Resources["CurrentMargin"] = new Thickness(10, 2, 10, 2);
        var dictionaries = new[] { "WindowStyles", "ControlStyles", "ImageStyles", "ListStyles", "ButtonStyles",
            "EditorToolbarIcons", "TreeViewStyles", "ComboBoxStyles", "ThemedControls" }.Select(resource => new ResourceDictionary
        {
            Source = new Uri($"/CryptoBook;component/Styles/{resource}.xaml", UriKind.Relative)
        }).Append(new ResourceDictionary
        {
            Source = new Uri("/CryptoBook;component/Themes/LightTheme.xaml", UriKind.Relative)
        }).ToArray();
        foreach(var dictionary in dictionaries)
            app.Resources.MergedDictionaries.Add(dictionary);
        return dictionaries;
    }

    [WpfFact]
    public Task Open_DefaultButtonEnterAndDoubleClickUseTheVisibleSelection() => WpfTestApplication.RunAsync(async app =>
    {
        var dictionaries = InstallWindowResources(app);
        using var directory = new ArchiveTestDirectory();
        string path = Path.Combine(directory.Path, "test.txt");
        File.WriteAllText(path, "test");
        var opener = new CancelledOpener();
        using var container = new Startup().ConfigureServices(app, builder =>
            builder.RegisterInstance<IWorkspaceFileOpenService>(opener));
        var windows = container.Resolve<IWindowManager>();
        Guid id = windows.CreateOwnedWindow<FileExplorer>(null, new Dictionary<string, object?>
        {
            [FileExplorerService.InitialDirectoryContextKey] = directory.Path
        });
        var window = Assert.IsType<FileExplorer>(windows.FindHostWindow(id)!.Window);
        var vm = Assert.IsType<FileExplorerViewModel>(window.DataContext);
        try
        {
            window.Show();
            var list = Assert.IsType<ListView>(window.FindName("listview"));
            await WaitForAsync(() => vm.CurrentPath == directory.Path && list.Items.Count == 1);
            var button = Assert.Single(Descendants(window).OfType<Button>(), b => b.IsDefault);
            Assert.Same(vm.OpenCommand, button.Command);
            Assert.False(button.IsEnabled);
            list.SelectedIndex = 0;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(button.IsEnabled);
            var invoke = Assert.IsAssignableFrom<IInvokeProvider>(
                new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke));
            invoke.Invoke();
            await WaitForAsync(() => opener.Paths.Count == 1);
            list.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = Control.MouseDoubleClickEvent });
            Assert.Equal([path, path], opener.Paths);

            PressKey(list, Key.Enter);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal([path, path, path], opener.Paths);
            list.UnselectAll();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.False(button.IsEnabled);
        }
        finally
        {
            window.Close();
            foreach(var dictionary in dictionaries)
                app.Resources.MergedDictionaries.Remove(dictionary);
        }
    });

    [WpfFact]
    public Task InlineRename_EnterCommitsAndEscapeRevertsWithoutOpeningTheFile() => WpfTestApplication.RunAsync(async app =>
    {
        var dictionaries = InstallWindowResources(app);
        using var directory = new ArchiveTestDirectory();
        string path = Path.Combine(directory.Path, "test.txt");
        string renamed = Path.Combine(directory.Path, "renamed.txt");
        File.WriteAllText(path, "test");
        var opener = new CancelledOpener();
        var dialogs = DispatchProxy.Create<IMessageService, FileExplorerProgressTests.PassiveProxy>();
        ((FileExplorerProgressTests.PassiveProxy)dialogs).Handler = (method, _) =>
            method.Name == nameof(IMessageService.ShowConfirmation) ? true : null;
        using var container = new Startup().ConfigureServices(app, builder =>
        {
            builder.RegisterInstance<IWorkspaceFileOpenService>(opener);
            builder.RegisterInstance(dialogs);
            builder.RegisterInstance(DispatchProxy.Create<IPinnedDocumentService, FileExplorerDeviceAvailabilityTests.PassiveProxy>());
            builder.RegisterInstance(DispatchProxy.Create<IRecentDocumentService, FileExplorerDeviceAvailabilityTests.PassiveProxy>());
        });
        var windows = container.Resolve<IWindowManager>();
        Guid id = windows.CreateOwnedWindow<FileExplorer>(null, new Dictionary<string, object?>
        {
            [FileExplorerService.InitialDirectoryContextKey] = directory.Path
        });
        var window = Assert.IsType<FileExplorer>(windows.FindHostWindow(id)!.Window);
        var vm = Assert.IsType<FileExplorerViewModel>(window.DataContext);
        try
        {
            window.Show();
            var list = Assert.IsType<ListView>(window.FindName("listview"));
            await WaitForAsync(() => vm.CurrentPath == directory.Path && list.Items.Count == 1);
            list.SelectedIndex = 0;
            var item = Assert.IsAssignableFrom<IFileItem>(list.SelectedItem);
            var rename = Assert.IsAssignableFrom<IAsyncCommand>(vm.RenameClickCommand);
            await rename.ExecuteAsync(vm.SelectedItemsSnapshot);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var editor = Assert.Single(Descendants(list).OfType<TextBox>(), box => box.IsVisible && box.DataContext == item);
            editor.Text = "cancelled";
            PressKey(editor, Key.Escape);
            await WaitForAsync(() => !item.IsEditing);
            Assert.Equal("test", item.Name);
            Assert.True(File.Exists(path));
            await rename.ExecuteAsync(vm.SelectedItemsSnapshot);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            editor.Text = "renamed";
            PressKey(editor, Key.Enter);
            await WaitForAsync(() => !item.IsEditing && File.Exists(renamed));
            Assert.Equal("test", File.ReadAllText(renamed));
            Assert.False(File.Exists(path));
            Assert.Empty(opener.Paths);
        }
        finally
        {
            window.Close();
            foreach(var dictionary in dictionaries)
                app.Resources.MergedDictionaries.Remove(dictionary);
        }
    });

    private static void PressKey(UIElement element, Key key)
    {
        element.Focus();
        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(element), 0, key)
            { RoutedEvent = Keyboard.KeyDownEvent, Source = element });
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for(int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); ++i)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach(var descendant in Descendants(child))
                yield return descendant;
        }
    }

    private sealed class CancelledOpener: IWorkspaceFileOpenService
    {
        public List<string> Paths { get; } = [];
        public Task<WorkspaceFileOpenResult> OpenAsync(string filePath, CancellationToken cancellationToken = default)
        {
            Paths.Add(filePath);
            return Task.FromResult(WorkspaceFileOpenResult.Cancel());
        }
    }

    private static FileExplorer OpenWindow(IWindowManager windows, string? directory = null)
    {
        Guid id = windows.CreateOwnedWindow<FileExplorer>(null, new Dictionary<string, object?>
        {
            [FileExplorerService.InitialDirectoryContextKey] = directory
        });
        var window = Assert.IsType<FileExplorer>(windows.FindHostWindow(id)!.Window);
        window.Show();
        return window;
    }

    [WpfFact]
    public Task Reopen_RestoresSavedLayoutAndDirectoryWithFreshSelectionAndHistory() => WpfTestApplication.RunAsync(async app =>
    {
        InstallWindowResources(app);
        using var directory = new ArchiveTestDirectory();
        string folder = Directory.CreateDirectory(Path.Combine(directory.Path, "folder")).FullName;
        File.WriteAllText(Path.Combine(folder, "file.txt"), "test");
        using var container = new Startup().ConfigureServices(app);
        var windows = container.Resolve<IWindowManager>();
        var first = OpenWindow(windows, directory.Path);
        var vm = Assert.IsType<FileExplorerViewModel>(first.DataContext);
        await WaitForAsync(() => vm.CurrentPath == directory.Path);
        Rect initial = WindowLayoutDefaults.CreateExplorer(SystemParameters.WorkArea);
        // Windows rounds the initial WPF size to whole physical pixels.
        var dpi = VisualTreeHelper.GetDpi(first);
        Assert.InRange(Math.Abs(initial.Width - first.Width) * dpi.DpiScaleX, 0d, 0.500001d);
        Assert.InRange(Math.Abs(initial.Height - first.Height) * dpi.DpiScaleY, 0d, 0.500001d);
        vm.AddressText = folder;
        await Assert.IsAssignableFrom<IAsyncCommand>(vm.ApplyAddressCommand).ExecuteAsync();
        Assert.True(vm.BackCommand.CanExecute(null));
        first.SetCurrentValue(FrameworkElement.WidthProperty, 874d);
        first.SetCurrentValue(FrameworkElement.HeightProperty, 542d);
        first.SetCurrentValue(Window.LeftProperty, 32d);
        first.SetCurrentValue(Window.TopProperty, 40d);
        vm.LeftColumnPercent = 0.25;
        vm.RightColumnPercent = 0.15;
        vm.IsHiddenFilesVisible = false;
        vm.FilterText = "file";
        Assert.IsType<ListView>(first.FindName("listview")).SelectedIndex = 0;
        Assert.Single(vm.SelectedItemsSnapshot);
        vm.Close.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.False(windows.IsWindowOpen(vm.WindowId));
        Assert.Null(first.DataContext);
        Assert.Empty(vm.SelectedItemsSnapshot);
        Properties.Settings.Default.Reload();

        var second = OpenWindow(windows);
        var reopened = Assert.IsType<FileExplorerViewModel>(second.DataContext);
        try
        {
            await WaitForAsync(() => reopened.CurrentPath == folder);
            Assert.NotEqual(vm.WindowId, reopened.WindowId);
            Assert.Equal(874, second.Width);
            Assert.Equal(542, second.Height);
            Assert.Equal(32, second.Left);
            Assert.Equal(40, second.Top);
            Assert.Equal(0.25, reopened.LeftColumnPercent);
            Assert.Equal(0.15, reopened.RightColumnPercent);
            Assert.False(reopened.IsHiddenFilesVisible);
            Assert.Equal(folder, reopened.AddressText);
            Assert.Empty(reopened.FilterText);
            Assert.Empty(reopened.SelectedItemsSnapshot);
            Assert.Null(reopened.SelectedListItem);
            Assert.False(reopened.BackCommand.CanExecute(null));
        }
        finally { second.Close(); }
    });

    [WpfFact]
    public Task CloseDuringFavoritesLoad_LateResultCannotSubscribeTheClosedWindow() => WpfTestApplication.RunAsync(async app =>
    {
        InstallWindowResources(app);
        using var directory = new ArchiveTestDirectory();
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int subscriptions = 0;
        var favorites = DispatchProxy.Create<IFavoriteDirectoryService, FileExplorerProgressTests.PassiveProxy>();
        ((FileExplorerProgressTests.PassiveProxy)favorites).Handler = (method, args) =>
        {
            switch(method.Name)
            {
                case nameof(IFavoriteDirectoryService.InitializeAsync):
                    started.TrySetResult((CancellationToken)args![0]!);
                    return ready.Task;
                case "add_Changed": subscriptions++; break;
                case "get_Items": return Array.Empty<CryptoBook.DTO.FavoriteDirectory>();
            }
            return null;
        };
        using var container = new Startup().ConfigureServices(app, builder => builder.RegisterInstance(favorites));
        var windows = container.Resolve<IWindowManager>();
        var window = OpenWindow(windows, directory.Path);
        var vm = Assert.IsType<FileExplorerViewModel>(window.DataContext);
        var loading = Assert.IsAssignableFrom<IAsyncCommand>(vm.Loaded);
        try
        {
            var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            window.Close();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Null(window.DataContext);
            ready.TrySetResult();
            await WaitForAsync(() => !loading.IsRunning);
            Assert.Equal(0, subscriptions);
            Assert.True(token.IsCancellationRequested);
            Assert.False(loading.CanExecute(null));
        }
        finally
        {
            ready.TrySetResult();
            if(window.IsVisible) window.Close();
        }
    });

    [WpfFact]
    public Task CanceledClose_KeepsNavigationAndHistoryUsable() => WpfTestApplication.RunAsync(async app =>
    {
        InstallWindowResources(app);
        using var directory = new ArchiveTestDirectory();
        string folder = Directory.CreateDirectory(Path.Combine(directory.Path, "folder")).FullName;
        using var container = new Startup().ConfigureServices(app);
        var windows = container.Resolve<IWindowManager>();
        var window = OpenWindow(windows, directory.Path);
        var vm = Assert.IsType<FileExplorerViewModel>(window.DataContext);
        try
        {
            await WaitForAsync(() => vm.CurrentPath == directory.Path);
            window.Closing += CancelOnce;
            vm.Close.Execute(null);
            Assert.True(windows.IsWindowOpen(vm.WindowId));
            vm.AddressText = folder;
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.ApplyAddressCommand).ExecuteAsync();
            Assert.Equal(folder, vm.CurrentPath);
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.BackCommand).ExecuteAsync();
            Assert.Equal(directory.Path, vm.CurrentPath);
        }
        finally { window.Close(); }

        void CancelOnce(object? sender, System.ComponentModel.CancelEventArgs args)
        {
            window.Closing -= CancelOnce;
            args.Cancel = true;
        }
    });

    [WpfFact]
    public Task DriveSummary_ShowsStatusOrCapacityWithOneUnitPerSize() => WpfTestApplication.RunAsync(async app =>
    {
        InstallWindowResources(app);
        using var container = new Startup().ConfigureServices(app);
        using var scope = AmbientScope.Push(container);
        var template = (DataTemplate)app.FindResource("DiskTree_DriveSummary");
        var row = new ContentPresenter { ContentTemplate = template };
        row.Content = new { RootDirectory = "Tablet", VolumeLabel = "Storage", DriveFormat = "MTP • online", AvailableFreeSpace = 0L, TotalSize = 0L };
        row.ApplyTemplate();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal("MTP • online", Assert.IsType<TextBlock>(template.FindName("Status", row)).Text);
        row.Content = new { RootDirectory = "C:", VolumeLabel = "System", DriveFormat = "NTFS", AvailableFreeSpace = 512L << 20, TotalSize = 8L << 30 };
        row.ApplyTemplate();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal("NTFS • Свободно: 512 MB из 8 GB", Assert.IsType<TextBlock>(template.FindName("Status", row)).Text);
    });

    [WpfFact]
    public Task TwoExplorers_RemovingCurrentDriveKeepsAddressUntilRetry() => WpfTestApplication.RunAsync(async app =>
    {
        InstallWindowResources(app);
        var tablet = new CryptoBook.DTO.WpdDeviceInfo("tablet", "Tablet");
        var devices = new List<CryptoBook.DTO.WpdDeviceInfo> { tablet };
        var bridge = new WpdStorageProviderTests.BridgeStub { Devices = devices };
        bridge.Entries[("tablet", "/Storage")] = new("/Storage", "Storage", true, 0, null);
        bridge.Entries[("tablet", "/Storage/file.txt")] = new("/Storage/file.txt", "file.txt", false, 1, null);
        using var container = new Startup().ConfigureServices(app, builder =>
            builder.RegisterInstance<IWpdStorageBridge>(bridge));
        var windows = container.Resolve<IWindowManager>();
        var drives = container.Resolve<IDriveManagerService>();
        string path = WpdLocatorCodec.Encode(tablet.Id, "/Storage").ToString();
        var left = OpenWindow(windows, path);
        var right = OpenWindow(windows, path);
        try
        {
            var views = new[] { left, right }.Select(window => (
                Vm: Assert.IsType<FileExplorerViewModel>(window.DataContext),
                Tree: Assert.IsType<TreeView>(window.FindName("treeView")))).ToArray();
            await WaitForAsync(() => views.All(view => view.Vm.CurrentPath == path &&
                ReferenceEquals(view.Tree.SelectedItem, view.Vm.SelectedItem)));
            Assert.Contains(drives.WritableDrives, drive => drive.Location.IsLocal);

            devices.Clear();
            await drives.RefreshAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            devices.Add(tablet);
            await drives.RefreshAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            foreach(var (vm, tree) in views)
            {
                Assert.Equal(path, vm.CurrentPath);
                Assert.True(vm.IsCurrentDirectoryUnavailable);
                Assert.True(vm.ChildrenView.IsEmpty);
                Assert.False(vm.CreateDirectoryCommand.CanExecute(null));
                Assert.Null(tree.SelectedItem);
                Assert.True(vm.RetryNavigationCommand.CanExecute(null));
                await Assert.IsAssignableFrom<IAsyncCommand>(vm.RetryNavigationCommand).ExecuteAsync();
                await WaitForAsync(() => ReferenceEquals(vm.SelectedItem, tree.SelectedItem));
                Assert.Equal(path, vm.CurrentPath);
                Assert.False(vm.IsCurrentDirectoryUnavailable);
                Assert.False(vm.BackCommand.CanExecute(null));
                Assert.Single(vm.ChildrenView.Cast<IFileItem>());
            }
        }
        finally
        {
            right.Close();
            left.Close();
        }
    });

    [WpfFact]
    public Task TwoExplorers_FiltersAndTreeSelectionBelongToTheirOwnWindow() => WpfTestApplication.RunAsync(async app =>
    {
        InstallWindowResources(app);
        using var directory = new ArchiveTestDirectory();
        string folder = Directory.CreateDirectory(Path.Combine(directory.Path, "subfolder")).FullName;
        File.WriteAllText(Path.Combine(directory.Path, "one.txt"), "1");
        File.WriteAllText(Path.Combine(directory.Path, "two.txt"), "2");
        using var container = new Startup().ConfigureServices(app);
        var windows = container.Resolve<IWindowManager>();
        var left = OpenWindow(windows, directory.Path);
        var first = Assert.IsType<FileExplorerViewModel>(left.DataContext);
        await WaitForAsync(() => first.CurrentPath == directory.Path);
        var right = OpenWindow(windows, directory.Path);
        var second = Assert.IsType<FileExplorerViewModel>(right.DataContext);
        try
        {
            await WaitForAsync(() => second.CurrentPath == directory.Path);
            first.FilterText = "one.txt";
            second.FilterText = "two.txt";
            first.ChildrenView.Refresh();
            second.ChildrenView.Refresh();
            Assert.Equal("one", Assert.Single(first.ChildrenView.OfType<IFileItem>()).Name);
            Assert.Equal("two", Assert.Single(second.ChildrenView.OfType<IFileItem>()).Name);
            first.AddressText = folder;
            await Assert.IsAssignableFrom<IAsyncCommand>(first.ApplyAddressCommand).ExecuteAsync();
            var leftTree = Assert.IsType<TreeView>(left.FindName("treeView"));
            var rightTree = Assert.IsType<TreeView>(right.FindName("treeView"));
            await WaitForAsync(() => ReferenceEquals(leftTree.SelectedItem, first.SelectedItem));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(folder, first.CurrentPath);
            Assert.Equal(directory.Path, second.CurrentPath);
            Assert.Same(second.SelectedItem, rightTree.SelectedItem);
            var parentRow = Assert.Single(Descendants(leftTree).OfType<TreeViewItem>(),
                row => ReferenceEquals(row.DataContext, second.SelectedItem));
            parentRow.SetCurrentValue(TreeViewItem.IsSelectedProperty, true);
            await WaitForAsync(() => first.CurrentPath == directory.Path);
            Assert.Equal("one", Assert.Single(first.ChildrenView.Cast<ISystemItem>()).Name);
            await Assert.IsAssignableFrom<IAsyncCommand>(first.CollapseAllCommand).ExecuteAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(directory.Path, second.CurrentPath);
            Assert.Same(second.SelectedItem, rightTree.SelectedItem);
            left.Close();
            Assert.Equal("two", Assert.Single(second.ChildrenView.Cast<ISystemItem>()).Name);
        }
        finally
        {
            if(left.IsVisible) left.Close();
            right.Close();
        }
    });

    [WpfFact]
    public Task TwoExplorers_SecondFolderLoadsWhileFirstEnumerationIsPaused() => WpfTestApplication.RunAsync(async app =>
    {
        InstallWindowResources(app);
        using var root = new ArchiveTestDirectory();
        string slow = Directory.CreateDirectory(Path.Combine(root.Path, "slow")).FullName;
        string fast = Directory.CreateDirectory(Path.Combine(root.Path, "fast")).FullName;
        string heldFile = Path.Combine(slow, "first.txt");
        File.WriteAllText(heldFile, "1");
        File.WriteAllText(Path.Combine(fast, "second.txt"), "2");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var container = new Startup().ConfigureServices(app, builder =>
            LocalBrowseTests.ObserveCreation(builder, (path, _) =>
            {
                if(path != heldFile) return;
                entered.TrySetResult();
                if(!release.Wait(TimeSpan.FromSeconds(15)))
                    throw new TimeoutException("Timed out waiting to resume the first folder.");
            }));
        var windows = container.Resolve<IWindowManager>();
        var left = OpenWindow(windows, slow);
        FileExplorer? right = null;
        var first = Assert.IsType<FileExplorerViewModel>(left.DataContext);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            right = OpenWindow(windows, fast);
            var second = Assert.IsType<FileExplorerViewModel>(right.DataContext);
            await WaitForAsync(() => second.CurrentPath == fast);
            Assert.Equal("second", Assert.Single(second.ChildrenView.OfType<IFileItem>()).Name);
            Assert.NotEqual(slow, first.CurrentPath);
            release.Set();
            await WaitForAsync(() => first.CurrentPath == slow);
            Assert.Equal("first", Assert.Single(first.ChildrenView.OfType<IFileItem>()).Name);
            Assert.Equal(fast, second.CurrentPath);
        }
        finally
        {
            release.Set();
            right?.Close();
            left.Close();
        }
    });

    [WpfFact]
    public Task TwoExplorers_KeepSeparateSelectionsWhenOneWindowCloses() => WpfTestApplication.RunAsync(async app =>
    {
        var dictionaries = InstallWindowResources(app);
        using var directory = new ArchiveTestDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "first.txt"), "first");
        File.WriteAllText(Path.Combine(directory.Path, "second.txt"), "second");
        using var container = new Startup().ConfigureServices(app);
        var windows = container.Resolve<IWindowManager>();
        var left = OpenWindow(windows, directory.Path);
        var right = OpenWindow(windows, directory.Path);
        try
        {
            var first = Assert.IsType<FileExplorerViewModel>(left.DataContext);
            var second = Assert.IsType<FileExplorerViewModel>(right.DataContext);
            Assert.NotSame(windows.FindHostWindow(first.WindowId)!.Scope.Resolve<ExplorerRefreshService>(),
                windows.FindHostWindow(second.WindowId)!.Scope.Resolve<ExplorerRefreshService>());
            Assert.NotSame(windows.FindHostWindow(first.WindowId)!.Scope.Resolve<ExplorerItemOpenService>(),
                windows.FindHostWindow(second.WindowId)!.Scope.Resolve<ExplorerItemOpenService>());
            var leftList = Assert.IsType<ListView>(left.FindName("listview"));
            var rightList = Assert.IsType<ListView>(right.FindName("listview"));
            await WaitForAsync(() => leftList.Items.Count == 2 && rightList.Items.Count == 2);
            leftList.SelectedIndex = 0;
            rightList.SelectedIndex = 1;
            Assert.Same(leftList.SelectedItem, Assert.Single(first.SelectedItemsSnapshot));
            var snapshot = second.SelectedItemsSnapshot;
            Assert.Same(rightList.SelectedItem, Assert.Single(snapshot));
            left.Close();
            Assert.Empty(first.SelectedItemsSnapshot);
            Assert.Same(snapshot, second.SelectedItemsSnapshot);
            Assert.True(second.CopyCommand.CanExecute(snapshot));
            second.CopyCommand.Execute(snapshot);
            Assert.Equal([snapshot[0].FullPath], container.Resolve<IFileClipboardService>().GetData().SourcePaths);
        }
        finally
        {
            if(left.IsVisible) left.Close();
            right.Close();
            foreach(var dictionary in dictionaries)
                app.Resources.MergedDictionaries.Remove(dictionary);
        }
    });

    [WpfFact]
    public Task CurrentDocument_UpdatesCommandAndSelectsTheFileInTheVisibleList() => WpfTestApplication.RunAsync(async app =>
    {
        var dictionaries = InstallWindowResources(app);
        using var directory = new ArchiveTestDirectory();
        string start = Path.Combine(directory.Path, "start.txt");
        string folder = Directory.CreateDirectory(Path.Combine(directory.Path, "Папка")).FullName;
        string target = Path.Combine(folder, "Документ.txt");
        File.WriteAllText(start, "start");
        File.WriteAllText(target, "target");
        using var container = new Startup().ConfigureServices(app);
        var windows = container.Resolve<IWindowManager>();
        Guid id = windows.CreateOwnedWindow<FileExplorer>(null, new Dictionary<string, object?>
        {
            [FileExplorerService.InitialDirectoryContextKey] = "local://" + start
        });
        var window = Assert.IsType<FileExplorer>(windows.FindHostWindow(id)!.Window);
        var vm = Assert.IsType<FileExplorerViewModel>(window.DataContext);
        var document = container.Resolve<IDocumentSession>();
        try
        {
            window.Show();
            await WaitForAsync(() => vm.CurrentPath == directory.Path);
            var command = Assert.IsAssignableFrom<IAsyncCommand>(vm.CurrentDocumentCommand);
            Assert.False(command.CanExecute(null));
            int changes = 0;
            command.CanExecuteChanged += (_, _) => changes++;
            document.Rename(target);
            Assert.True(changes > 0);
            Assert.True(command.CanExecute(null));
            await command.ExecuteAsync();
            var list = Assert.IsType<ListView>(window.FindName("listview"));
            await WaitForAsync(() => (list.SelectedItem as IFileItem)?.FullPath == target);
            Assert.Same(vm.SelectedListItem, list.SelectedItem);
            Assert.Equal(folder, vm.CurrentPath);
            Assert.Equal(folder, vm.AddressText);
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.BackCommand).ExecuteAsync();
            Assert.Equal(directory.Path, vm.CurrentPath);
            Assert.Null(list.SelectedItem);
            window.Close();
            changes = 0;
            document.Close();
            Assert.Equal(0, changes);
            Assert.False(command.CanExecute(null));
        }
        finally
        {
            if(window.IsVisible) window.Close();
            foreach(var dictionary in dictionaries)
                app.Resources.MergedDictionaries.Remove(dictionary);
        }
    });

    [WpfFact]
    public Task ClosingDuringViewRefresh_CancelsRenderOnlyForTheClosingWindow() => WpfTestApplication.RunAsync(async app =>
    {
        InstallWindowResources(app);
        using var directory = new ArchiveTestDirectory();
        var render = new RenderGate();
        using var container = new Startup().ConfigureServices(app, builder =>
            builder.RegisterInstance<IViewRenderSynchronizationService>(render));
        var windows = container.Resolve<IWindowManager>();
        var left = OpenWindow(windows, directory.Path);
        var first = Assert.IsType<FileExplorerViewModel>(left.DataContext);
        await WaitForAsync(() => first.CurrentPath == directory.Path);
        var right = OpenWindow(windows, directory.Path);
        var second = Assert.IsType<FileExplorerViewModel>(right.DataContext);
        try
        {
            await WaitForAsync(() => second.CurrentPath == directory.Path);
            var firstHost = windows.FindHostWindow(first.WindowId)!.Scope.Resolve<IExplorerOperationHost>();
            var secondHost = windows.FindHostWindow(second.WindowId)!.Scope.Resolve<IExplorerOperationHost>();
            render.Enabled = true;
            Task pending = firstHost.RefreshAffectedContainersAsync([Assert.IsAssignableFrom<IContainerSystemItem>(first.SelectedItem)]);
            Assert.Same(left, await render.Started.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            left.Close();
            await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(firstHost.IsClosed);
            Assert.True(render.RenderToken.IsCancellationRequested);
            Assert.False(secondHost.IsClosed);
            render.Release.TrySetResult();
            await secondHost.RefreshAffectedContainersAsync([Assert.IsAssignableFrom<IContainerSystemItem>(second.SelectedItem)]);
            Assert.False(render.RenderToken.IsCancellationRequested);
        }
        finally
        {
            render.Release.TrySetResult();
            if(left.IsVisible) left.Close();
            right.Close();
        }
    });

    [WpfFact]
    public Task FlatView_LateResultCannotReplaceTheNextFolder() => WpfTestApplication.RunAsync(async app =>
    {
        InstallWindowResources(app);
        using var root = new ArchiveTestDirectory();
        string next = Directory.CreateDirectory(Path.Combine(root.Path, "next")).FullName;
        var old = new TaskCompletionSource<FileExplorerFlatScanResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var current = new DTO.FileItem { Name = "current", FullPath = Path.Combine(next, "current.txt") };
        var flat = DispatchProxy.Create<IFileExplorerFlatViewService, FileExplorerProgressTests.PassiveProxy>();
        CancellationToken previous = default;
        ((FileExplorerProgressTests.PassiveProxy)flat).Handler = (method, args) =>
        {
            if(method.Name != nameof(IFileExplorerFlatViewService.ScanAsync))
                return null;
            if((string)args![0]! == next)
                return Task.FromResult(new FileExplorerFlatScanResult([current], 0));
            previous = (CancellationToken)args[2]!;
            return old.Task;
        };
        using var container = new Startup().ConfigureServices(app, builder => builder.RegisterInstance(flat));
        var window = OpenWindow(container.Resolve<IWindowManager>(), root.Path);
        var vm = Assert.IsType<FileExplorerViewModel>(window.DataContext);
        try
        {
            await WaitForAsync(() => vm.CurrentPath == root.Path);
            vm.IsFlatViewEnabled = true;
            Assert.True(vm.IsFlatViewLoading);
            vm.AddressText = next;
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.ApplyAddressCommand).ExecuteAsync();
            Assert.True(previous.IsCancellationRequested);
            Assert.Same(current, Assert.Single(vm.ChildrenView.OfType<IFileItem>()));
            old.SetResult(new FileExplorerFlatScanResult([], 0));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(next, vm.CurrentPath);
            Assert.False(vm.IsFlatViewLoading);
            Assert.Same(current, Assert.Single(vm.ChildrenView.OfType<IFileItem>()));
        }
        finally
        {
            old.TrySetCanceled();
            window.Close();
        }
    });

    [WpfFact]
    public Task Copy_ProgressStaysOpenUntilTheFlatListIsRendered() => WpfTestApplication.RunAsync(async app =>
    {
        var dictionaries = InstallWindowResources(app);
        using var directory = new ArchiveTestDirectory();
        string source = Path.Combine(directory.Path, "test.txt");
        File.WriteAllText(source, "test");
        string destination = Directory.CreateDirectory(Path.Combine(directory.Path, "copies")).FullName;
        string copy = Path.Combine(destination, "test.txt");
        var render = new RenderGate();
        using var container = new Startup().ConfigureServices(app, builder =>
        {
            builder.RegisterInstance<IViewRenderSynchronizationService>(render);
            builder.RegisterInstance(DispatchProxy.Create<IMessageService, FileExplorerDeviceAvailabilityTests.PassiveProxy>());
        });
        var windows = container.Resolve<IWindowManager>();
        Guid id = windows.CreateOwnedWindow<FileExplorer>(null, new Dictionary<string, object?>
        {
            [FileExplorerService.InitialDirectoryContextKey] = destination
        });
        var window = Assert.IsType<FileExplorer>(windows.FindHostWindow(id)!.Window);
        try
        {
            window.Show();
            var explorer = Assert.IsType<FileExplorerViewModel>(window.DataContext);
            var list = Assert.IsType<ListView>(window.FindName("listview"));
            await WaitForAsync(() => explorer.CurrentPath == destination);
            explorer.IsFlatViewEnabled = true;
            await WaitForAsync(() => !explorer.IsFlatViewLoading);
            render.Enabled = true;
            explorer.DropCommand.Execute(new FileDropRequest([source], destination, FileTransferKind.Copy));

            Assert.Same(window, await render.Started.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            var progress = Assert.Single(app.Windows.OfType<ProgressWindow>());
            Assert.True(progress.IsVisible);
            Assert.Equal("test", File.ReadAllText(copy));
            var target = Assert.IsAssignableFrom<IContainerSystemItem>(explorer.SelectedItem);
            Assert.Equal(copy, Assert.Single(target.Children).FullPath);
            Assert.Equal(copy, Assert.Single(list.Items.OfType<IFileItem>()).FullPath);
            render.Release.TrySetResult();
            await WaitForAsync(() => !progress.IsVisible);
        }
        finally
        {
            render.Release.TrySetResult();
            window.Close();
            foreach(var dictionary in dictionaries)
                app.Resources.MergedDictionaries.Remove(dictionary);
        }
    });

    private sealed class RenderGate: IViewRenderSynchronizationService
    {
        public bool Enabled { get; set; }
        public CancellationToken RenderToken { get; private set; }
        public TaskCompletionSource<FrameworkElement> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task WaitForRenderAsync(FrameworkElement view, CancellationToken cancellationToken = default)
        {
            await new WpfViewRenderSynchronizationService().WaitForRenderAsync(view, cancellationToken);
            if(!Enabled) return;
            RenderToken = cancellationToken;
            Started.TrySetResult(view);
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
        }
    }

    [WpfFact]
    public Task OpenWith_ShowsRegisteredCommandsInTheFolderContextMenu() => WpfTestApplication.RunAsync(async app =>
    {
        var dictionaries = InstallWindowResources(app);
        using var directory = new ArchiveTestDirectory();
        Directory.CreateDirectory(Path.Combine(directory.Path, "Папка"));
        File.WriteAllText(Path.Combine(directory.Path, "Текст.txt"), "test");
        File.WriteAllText(Path.Combine(directory.Path, "Разметка.MD"), "# test");

        var launcher = DispatchProxy.Create<IFileLauncherService, RecordingFolderLauncher>();
        using var container = new Startup().ConfigureServices(app, builder =>
        {
            builder.RegisterInstance(launcher);
            builder.RegisterInstance(
                DispatchProxy.Create<IMessageService, FileExplorerDeviceAvailabilityTests.PassiveProxy>());
        });
        var windows = container.Resolve<IWindowManager>();
        Guid id = windows.CreateWindow<FileExplorer>(new Dictionary<string, object?>
        {
            [FileExplorerService.InitialDirectoryContextKey] = directory.Path
        });
        var window = Assert.IsType<FileExplorer>(windows.FindHostWindow(id)!.Window);
        var explorer = Assert.IsType<FileExplorerViewModel>(window.DataContext);
        ContextMenu? menu = null;
        try
        {
            window.Width = 1120;
            window.Height = 720;
            window.Show();
            await WaitForAsync(() => string.Equals(explorer.CurrentPath, directory.Path, StringComparison.OrdinalIgnoreCase));

            var list = Assert.IsType<ListView>(window.FindName("listview"));
            var folder = Assert.Single(list.Items.OfType<IDirectoryItem>());
            var file = Assert.Single(list.Items.OfType<IFileItem>(), f => f.Extension == ".txt");
            var markdown = Assert.Single(list.Items.OfType<IFileItem>(), f =>
                f.Extension.Equals(".md", StringComparison.OrdinalIgnoreCase));
            menu = OpenContextMenu(list, folder);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            MenuItem folderOpenWith = FindOpenWith(menu);
            Assert.True(folderOpenWith.HasItems);
            Assert.True(folderOpenWith.IsEnabled);
            Assert.Null(folderOpenWith.Command);

            var registered = WindowsFolderApplications.GetRegistered();
            var defaultApplication = Assert.Single(registered, entry =>
                entry.Verb.Equals("open", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(registered.Select(entry => entry.Name),
                folderOpenWith.Items.OfType<FileExplorerViewModel.FolderOpenWithMenuItem>().Select(item => item.Name));
            folderOpenWith.IsSubmenuOpen = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var child = Assert.IsType<MenuItem>(folderOpenWith.ItemContainerGenerator.ContainerFromIndex(0));
            Assert.Equal(defaultApplication.Name, child.Header);
            var invoke = Assert.IsAssignableFrom<IInvokeProvider>(
                new MenuItemAutomationPeer(child).GetPattern(PatternInterface.Invoke));
            invoke.Invoke();
            var recording = (RecordingFolderLauncher)launcher;
            await WaitForAsync(() => recording.OpenedFolder is not null);
            Assert.Equal((folder.FullPath, defaultApplication.Verb), recording.OpenedFolder);

            menu.IsOpen = false;
            menu = OpenContextMenu(list, file);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            MenuItem fileOpenWith = FindOpenWith(menu);
            Assert.False(fileOpenWith.HasItems);
            Assert.True(fileOpenWith.IsEnabled);
            Assert.Same(explorer.OpenWithCommand, fileOpenWith.Command);
            Assert.Equal(Visibility.Collapsed, FindMarkdownCopy(menu).Visibility);

            menu.IsOpen = false;
            menu = OpenContextMenu(list, markdown);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var copy = FindMarkdownCopy(menu);
            Assert.True(copy.IsVisible && copy.IsEnabled);
            Assert.Same(explorer.OpenMarkdownCopyCommand, copy.Command);
            Assert.Same(explorer.SelectedItemsSnapshot, copy.CommandParameter);

            menu.IsOpen = false;
            menu = OpenContextMenu(list, folder, file);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            MenuItem mixedOpenWith = FindOpenWith(menu);
            Assert.False(mixedOpenWith.HasItems);
            Assert.False(mixedOpenWith.IsEnabled);
            Assert.Equal(Visibility.Collapsed, FindMarkdownCopy(menu).Visibility);
        }
        finally
        {
            if(menu is not null)
                menu.IsOpen = false;
            window.Close();
            foreach(var dictionary in dictionaries)
                app.Resources.MergedDictionaries.Remove(dictionary);
        }
    });

    private static ContextMenu OpenContextMenu(ListView list, ISystemItem item, ISystemItem? other = null)
    {
        list.SelectedItem = item;
        if(other is not null)
            list.SelectedItems.Add(other);
        list.ScrollIntoView(item);
        list.UpdateLayout();
        var row = Assert.IsType<ListViewItem>(list.ItemContainerGenerator.ContainerFromItem(item));
        var menu = Assert.IsType<ContextMenu>(row.ContextMenu);
        menu.PlacementTarget = row;
        menu.IsOpen = true;
        return menu;
    }

    private static MenuItem FindOpenWith(ContextMenu menu) =>
        Assert.Single(menu.Items.OfType<MenuItem>(), item =>
            Equals(item.Header, LocalizationManager.GetString("Explorer.OpenWith")));

    private static MenuItem FindMarkdownCopy(ContextMenu menu) =>
        Assert.Single(menu.Items.OfType<MenuItem>(), item =>
            Equals(item.Header, LocalizationManager.GetString("Markdown.OpenInMainEditor")));

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for(int attempt = 0; attempt < 100; attempt++)
        {
            if(condition())
                return;
            await Task.Delay(50);
        }
        Assert.True(condition());
    }

    public class RecordingFolderLauncher: FileExplorerDeviceAvailabilityTests.PassiveProxy
    {
        public (string Path, string Verb)? OpenedFolder { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if(targetMethod?.Name == nameof(IFileLauncherService.OpenFolderWith))
            {
                var path = (string)args![0]!;
                var verb = (string)args[1]!;
                OpenedFolder = (path, verb);
                return LaunchResult.Ok(verb, path);
            }
            return base.Invoke(targetMethod, args);
        }
    }
}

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
using FileTransferKind = CryptoBook.DTO.FileTransferKind;
using LaunchResult = CryptoBook.DTO.LaunchResult;
using WorkspaceFileOpenResult = CryptoBook.DTO.WorkspaceFileOpenResult;

using Xunit;

namespace CryptoBook.Tests;

[Collection("Settings UI")]
public sealed class FileExplorerOpenWithWindowTests
{
    private static ResourceDictionary[] InstallWindowResources(Application app)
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

    [WpfFact]
    public Task TwoExplorers_KeepSeparateSelectionsWhenOneWindowCloses() => WpfTestApplication.RunAsync(async app =>
    {
        var dictionaries = InstallWindowResources(app);
        using var directory = new ArchiveTestDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "first.txt"), "first");
        File.WriteAllText(Path.Combine(directory.Path, "second.txt"), "second");
        using var container = new Startup().ConfigureServices(app);
        var windows = container.Resolve<IWindowManager>();
        FileExplorer OpenWindow()
        {
            Guid id = windows.CreateOwnedWindow<FileExplorer>(null, new Dictionary<string, object?>
            {
                [FileExplorerService.InitialDirectoryContextKey] = directory.Path
            });
            var window = Assert.IsType<FileExplorer>(windows.FindHostWindow(id)!.Window);
            window.Show();
            return window;
        }

        var left = OpenWindow();
        var right = OpenWindow();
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
        public TaskCompletionSource<FrameworkElement> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task WaitForRenderAsync(FrameworkElement view, CancellationToken cancellationToken = default)
        {
            await new WpfViewRenderSynchronizationService().WaitForRenderAsync(view, cancellationToken);
            if(!Enabled) return;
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
            var file = Assert.Single(list.Items.OfType<IFileItem>());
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

            menu.IsOpen = false;
            menu = OpenContextMenu(list, folder, file);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            MenuItem mixedOpenWith = FindOpenWith(menu);
            Assert.False(mixedOpenWith.HasItems);
            Assert.False(mixedOpenWith.IsEnabled);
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

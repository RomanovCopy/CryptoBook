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
using System.Windows.Threading;

using LaunchResult = CryptoBook.DTO.LaunchResult;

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

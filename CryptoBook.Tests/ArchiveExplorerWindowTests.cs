using Autofac;

using CryptoBook.Behaviors;
using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Injections;
using CryptoBook.Interfaces;
using CryptoBook.Services;
using CryptoBook.Security;
using CryptoBook.FileTemplates;
using CryptoBook.Validation;
using CryptoBook.ViewModels;
using CryptoBook.Views;

using Microsoft.Xaml.Behaviors;

using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

using Xunit;

namespace CryptoBook.Tests;

[Collection("Settings UI")]
public sealed class ArchiveExplorerWindowTests
{
    private ExceptionDispatchInfo? dispatcherFailure;

    [WpfFact]
    public Task TreeSelection_FollowsLateArchiveRowsBeyondTheViewport() => WpfTestApplication.RunAsync(async app =>
    {
        var dispatcher = new WpfDispatcherService(app.Dispatcher);
        var monitor = DispatchProxy.Create<IDirectoryMonitoringService, FileExplorerDeviceAvailabilityTests.PassiveProxy>();
        DirectoryItem Folder(string path, DirectoryItem? parent = null) =>
            new(dispatcher, monitor, null!, null!) { FullPath = path, Name = Path.GetFileName(path), Parent = parent };

        var root = Folder(@"C:\Tree");
        var parent = Folder(@"C:\Tree\Archive folder", root);
        var archive = Folder("archive://session/Files.zip", parent);
        foreach(var branch in new[] { root, parent })
        {
            await branch.AddChildAsync(Enumerable.Range(0, 256)
                .Select(index => Folder(Path.Combine(branch.FullPath, $"Folder {index}"), branch)), item => item.FullPath);
            branch.IsExpanded = true;
        }

        var styles = new ResourceDictionary { Source = new Uri("/CryptoBook;component/Styles/TreeViewStyles.xaml", UriKind.Relative) };
        var tree = new TreeView
        {
            Style = (Style)styles["DiskTree_TreeViewStyle"],
            ItemTemplate = (HierarchicalDataTemplate)XamlReader.Parse("""
                <HierarchicalDataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                          ItemsSource="{Binding DirectoryChildren}">
                    <TextBlock Text="{Binding Name}"/>
                </HierarchicalDataTemplate>
                """),
            Items = { root }
        };
        var behavior = new FileExplorerTreeInteractionBehavior();
        Interaction.GetBehaviors(tree).Add(behavior);
        var window = new Window { Content = tree, Width = 420, Height = 250, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            archive.IsSelected = true;
            behavior.SelectedDirectory = archive;
            // Let the dispatcher drain before publishing each missing level, as with delayed bindings.
            await Dispatcher.Yield(DispatcherPriority.SystemIdle);
            await root.AddChildAsync([parent], item => item.FullPath);
            await Dispatcher.Yield(DispatcherPriority.SystemIdle);
            await parent.AddChildAsync([archive], item => item.FullPath);
            await UntilAsync(() => TreeSelectionIssue(tree, archive, parent) is null,
                "The pending archive selection did not resume.", () => TreeSelectionIssue(tree, archive, parent));
            Assert.True(Descendants<TreeViewItem>(tree).Count() < root.Children.Count);

            // Switch back before the other archive is published. Its delayed insertion
            // must not take selection or scroll the current archive out of view.
            var other = Folder("archive://other/Late.zip", root);
            archive.IsSelected = false;
            other.IsSelected = true;
            behavior.SelectedDirectory = other;
            await Dispatcher.Yield(DispatcherPriority.SystemIdle);
            other.IsSelected = false;
            archive.IsSelected = true;
            behavior.SelectedDirectory = archive;
            await Dispatcher.Yield(DispatcherPriority.SystemIdle);
            await root.AddChildAsync([other], item => item.FullPath);
            await Dispatcher.Yield(DispatcherPriority.SystemIdle);
            Assert.Null(TreeSelectionIssue(tree, archive, parent));
        }
        finally { window.Close(); }
    });

    [WpfFact]
    public Task DeletingSourceFolder_LeavesNestedArchiveBeforeRecycling() => WpfTestApplication.RunAsync(async app =>
    {
        MemorySettingsProvider.Install();
        using var directory = new ArchiveTestDirectory();
        var service = directory.CreateService();
        string folder = Directory.CreateDirectory(Path.Combine(directory.Path, "source")).FullName;
        string file = Path.Combine(directory.Path, "note.txt");
        string inner = Path.Combine(directory.Path, "inner.zip");
        string outer = Path.Combine(folder, "outer.zip");
        await File.WriteAllTextAsync(file, "nested");
        await service.CreateAsync([file], inner, ArchiveFormat.Zip);
        await service.CreateAsync([inner], outer, ArchiveFormat.Zip);
        var messages = new RecordingMessages { AllowConfirmation = true };
        var progress = new FileOperationCoordinatorTests.ProgressDialogStub();
        var recycle = new FolderRecycleBin(folder);
        using var container = new Startup().ConfigureServices(app, builder =>
        {
            builder.RegisterInstance(service).AsSelf().As<IArchiveService>();
            builder.RegisterInstance<IMessageService>(messages);
            builder.RegisterInstance<IProgressDialogService>(progress);
            builder.RegisterInstance<IRecycleBinService>(recycle);
        });
        using var scope = container.BeginLifetimeScope(builder =>
            builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>())));
        var navigation = scope.Resolve<ExplorerNavigationService>();
        var vm = scope.Resolve<IFileExplorerViewModel>();
        var provider = scope.Resolve<ArchiveStorageProvider>();
        try
        {
            await navigation.RefreshDrivesAsync(default);
            Assert.True(await navigation.NavigateAsync(directory.Path, FileExplorerNavigationMode.Restore));
            var parent = Assert.IsAssignableFrom<IContainerSystemItem>(vm.SelectedItem);
            var source = parent.Children.Single(item => item.FullPath == folder);
            Assert.True(await navigation.OpenArchiveAsync(outer, default));
            var outerRoot = Assert.Single(vm.ArchiveDirectories);
            var nestedFile = Assert.Single(outerRoot.Children.OfType<IFileItem>());
            Assert.True(await navigation.OpenArchiveAsync(nestedFile.FullPath, default), string.Join(Environment.NewLine, messages.Errors));
            var nestedRoot = Assert.IsAssignableFrom<IContainerSystemItem>(vm.SelectedItem);
            Assert.Same(outerRoot, nestedRoot.Parent);
            Assert.Equal("note", Assert.Single(nestedRoot.Children.OfType<IFileItem>()).Name);
            string nestedAddress = vm.CurrentDisplayPath;
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.UpCommand).ExecuteAsync();
            Assert.Same(outerRoot, vm.SelectedItem);
            vm.AddressText = nestedAddress;
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.ApplyAddressCommand).ExecuteAsync();
            Assert.Same(nestedRoot, vm.SelectedItem);
            Assert.Equal(2, vm.ArchiveDirectories.Count);
            string snapshot = provider.SourcePath(nestedRoot.Location);
            recycle.BeforeRecycle = () => vm.CurrentPath;
            vm.DeleteCommand.Execute(source);
            await UntilAsync(() => !progress.IsOperationActive && (recycle.DirectoryAtRecycle is not null || messages.Errors.Count > 0));
            Assert.Empty(messages.Errors);
            Assert.Equal(directory.Path, recycle.DirectoryAtRecycle);
            Assert.Same(parent, vm.SelectedItem);
            Assert.False(vm.IsCurrentDirectoryUnavailable);
            Assert.Empty(vm.ArchiveDirectories);
            Assert.False(provider.IsMounted(outerRoot.Location));
            Assert.False(provider.IsMounted(nestedRoot.Location));
            Assert.False(File.Exists(snapshot));
            Assert.False(Directory.Exists(folder));
            Assert.DoesNotContain(parent.Children, item => item.FullPath == folder);
            Assert.Single(parent.Children, item => item.FullPath == folder + "-recycled");
            Assert.False(vm.BackCommand.CanExecute(null));
            Assert.False(vm.ForwardCommand.CanExecute(null));
        }
        finally { vm.Closed.Execute(null); }
    });

    [WpfFact]
    public Task VisibleExplorer_BrowsesPreviewsCopiesAndNavigates_AndPromptsForPassword() => WpfTestApplication.RunAsync(async app =>
    {
        MemorySettingsProvider.Install();
        using var directory = new ArchiveTestDirectory();
        // The archive is appended after physical folders, outside the initial tree viewport.
        for(int index = 0; index < 96; index++)
            Directory.CreateDirectory(Path.Combine(directory.Path, $"Folder {index:D2}"));
        string folder = Directory.CreateDirectory(Path.Combine(directory.Path, "Документы")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "Текст.txt"), "Просмотр внутри архива 🔐");
        await File.WriteAllTextAsync(Path.Combine(folder, "Другой.txt"), "other");
        string archive = Path.Combine(directory.Path, "Документы.zip");
        var service = directory.CreateService();
        await service.CreateAsync([folder], archive, ArchiveFormat.Zip);
        string protectedArchive = Path.Combine(directory.Path, "Защищённый.7z");
        await service.CreateAsync([folder], protectedArchive, ArchiveFormat.SevenZip, "Пароль 🔐");
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Resources["Res"] = new ResourceWrapper();
        app.Resources["CurrentMargin"] = new Thickness(10, 2, 10, 2);
        foreach(string resource in new[] { "WindowStyles", "ControlStyles", "ImageStyles", "ListStyles", "ButtonStyles",
            "EditorToolbarIcons", "TreeViewStyles", "ComboBoxStyles", "ThemedControls" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"/CryptoBook;component/Styles/{resource}.xaml", UriKind.Relative)
            });
        var messages = new RecordingMessages();
        var recycleBin = new RecordingRecycleBin();
        using var container = new Startup().ConfigureServices(app, builder =>
        {
            builder.RegisterInstance<IMessageService>(messages);
            builder.RegisterInstance<IRecycleBinService>(recycleBin);
            builder.RegisterInstance<IDocumentRecoveryService>(new NoRecovery());
            builder.RegisterInstance(service).AsSelf().As<IArchiveService>();
            builder.RegisterInstance<IFavoriteDirectoryStore>(new JsonFavoriteDirectoryStore(Path.Combine(directory.Path, "favorites.json")));
            builder.RegisterInstance<IPinnedDocumentStore>(new JsonPinnedDocumentStore(Path.Combine(directory.Path, "pinned.json")));
            builder.RegisterInstance<IRecentDocumentStore>(new JsonRecentDocumentStore(Path.Combine(directory.Path, "recent.json")));
        });
        var windows = container.Resolve<IWindowManager>();
        var listener = new BindingErrors();
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        Guid id = windows.CreateWindow<FileExplorer>(new Dictionary<string, object?>
        {
            [FileExplorerService.InitialDirectoryContextKey] = directory.Path
        });
        var window = Assert.IsType<FileExplorer>(windows.FindHostWindow(id)!.Window);
        var vm = Assert.IsType<FileExplorerViewModel>(window.DataContext);
        var scope = DiScope.GetScope(window)!;
        var navigation = scope.Resolve<ExplorerNavigationService>();
        var light = new ResourceDictionary { Source = new Uri("/CryptoBook;component/Themes/LightTheme.xaml", UriKind.Relative) };
        app.Resources.MergedDictionaries.Add(light);
        window.Dispatcher.UnhandledException += RecordDispatcherFailure;
        try
        {
            window.Width = 1120;
            window.Height = 720;
            window.Show();
            await UntilAsync(() => vm.CurrentPath == directory.Path);
            int driveCount = vm.GetDrives.Count;
            var sourceParent = Assert.IsAssignableFrom<IContainerSystemItem>(vm.SelectedItem);
            var localArchive = sourceParent.Children
                .OfType<IFileItem>().Single(file => file.FullPath == archive);
            Assert.True(vm.OpenArchiveCommand.CanExecute(new[] { localArchive }));
            // Exercise the default double-click path, not only the explicit service.
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.ListViewItemDoubleClickCommand).ExecuteAsync(localArchive);
            await UntilAsync(() => vm.IsArchiveView);
            string root = vm.CurrentPath;
            Assert.Equal(driveCount, vm.GetDrives.Count);
            var archiveDirectory = Assert.IsAssignableFrom<IDirectoryItem>(vm.SelectedItem);
            Assert.Same(sourceParent, archiveDirectory.Parent);
            Assert.Equal("Документы.zip", archiveDirectory.Name);
            Assert.Same(archiveDirectory, Assert.Single(vm.ArchiveDirectories));
            Assert.DoesNotContain(sourceParent.Children, item => ReferenceEquals(item, archiveDirectory));
            Assert.Single(sourceParent.Children.OfType<IFileItem>(), file => file.FullPath == archive);
            var tree = Assert.IsType<TreeView>(window.FindName("treeView"));
            // WPF can update selection before the virtualized row is laid out in the viewport.
            await UntilAsync(() => TreeSelectionIssue(tree, archiveDirectory, sourceParent) is null,
                "The opened archive was not selected and visible under its parent in the folder tree.",
                () => TreeSelectionIssue(tree, archiveDirectory, sourceParent));
            Assert.Null(TreeSelectionIssue(tree, archiveDirectory, sourceParent));
            var archives = container.Resolve<ArchiveStorageProvider>();
            Guid otherId = windows.CreateOwnedWindow<FileExplorer>(null, new Dictionary<string, object?>
            {
                [FileExplorerService.InitialDirectoryContextKey] = directory.Path
            });
            var otherWindow = Assert.IsType<FileExplorer>(windows.FindHostWindow(otherId)!.Window);
            var other = Assert.IsType<FileExplorerViewModel>(otherWindow.DataContext);
            try
            {
                Assert.NotSame(scope.Resolve<ExplorerArchiveService>(), DiScope.GetScope(otherWindow)!.Resolve<ExplorerArchiveService>());
                Assert.NotSame(scope.Resolve<ExplorerNavigationService>(), DiScope.GetScope(otherWindow)!.Resolve<ExplorerNavigationService>());
                otherWindow.Show();
                await UntilAsync(() => other.CurrentPath == directory.Path);
                Assert.Empty(other.ArchiveDirectories);
                Assert.Same(vm.GetDrives, other.GetDrives);
                var otherFile = other.ChildrenView.OfType<IFileItem>().Single(item => item.FullPath == archive);
                await Assert.IsAssignableFrom<IAsyncCommand>(other.OpenArchiveCommand).ExecuteAsync(otherFile);
                var otherRoot = Assert.Single(other.ArchiveDirectories);
                Assert.NotEqual(root, other.CurrentPath);
                Assert.Equal(otherRoot.FullPath, other.CurrentPath);
                Assert.True(archives.IsMounted(otherRoot.Location));
                Assert.True(await navigation.NavigateAsync(archive, FileExplorerNavigationMode.Standard));
                Assert.Equal(root, vm.CurrentPath);
                Assert.Same(archiveDirectory, Assert.Single(vm.ArchiveDirectories));
                otherWindow.Close();
                Assert.False(archives.IsMounted(otherRoot.Location));
                Assert.Empty(other.ArchiveDirectories);
                Assert.False(other.OpenArchiveCommand.CanExecute(otherFile));
                Assert.False(other.BackCommand.CanExecute(null));
                Assert.True(vm.BackCommand.CanExecute(null));
            }
            finally { if(otherWindow.IsVisible) otherWindow.Close(); }
            Assert.True(archives.IsMounted(archiveDirectory.Location));
            Assert.Single(await archives.GetChildrenAsync(archiveDirectory.Location));
            Assert.Same(archiveDirectory, vm.SelectedItem);
            Assert.EndsWith("Документы.zip!/", vm.CurrentDisplayPath);
            Assert.False(vm.CanUseFlatView);
            var inner = Assert.IsAssignableFrom<IContainerSystemItem>(vm.SelectedItem).Children.OfType<IContainerSystemItem>().Single();
            vm.ListViewItemDoubleClickCommand.Execute(inner);
            await UntilAsync(() => vm.CurrentPath == inner.FullPath && TreeSelectionIssue(tree, inner, archiveDirectory) is null,
                "The archive folder was not opened, selected and visible in the folder tree.",
                () => TreeSelectionIssue(tree, inner, archiveDirectory));
            Assert.Null(TreeSelectionIssue(tree, inner, archiveDirectory));
            var file = inner.Children.OfType<IFileItem>().Single(file => file.Name == "Текст");
            vm.SelectedListItem = file;
            vm.SelectedItemsSnapshot = [file];
            await vm.Preview.SelectAsync(file);
            Assert.Equal(FilePreviewKind.Text, vm.Preview.PreviewKind);
            Assert.Equal("Просмотр внутри архива 🔐", vm.Preview.Text);
            Assert.True(vm.CopyCommand.CanExecute(new[] { file }));
            foreach(var command in new[] { vm.DeleteCommand, vm.CutCommand, vm.RenameClickCommand })
                Assert.True(command.CanExecute(new[] { file }));
            foreach(var command in new[] { vm.OpenWithCommand, vm.EncryptCommand, vm.CreateArchiveCommand })
                Assert.False(command.CanExecute(new[] { file }));
            Assert.False(vm.PasteCommand.CanExecute(null));
            Assert.True(vm.CreateDirectoryCommand.CanExecute(null));
            Assert.False(vm.Favorites.AddCurrentDirectoryCommand.CanExecute(vm.CurrentPath));
            var renameFile = inner.Children.OfType<IFileItem>().Single(item => item.Name == "Другой");
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.RenameClickCommand).ExecuteAsync(new[] { renameFile });
            Assert.True(renameFile.IsEditing);
            renameFile.Name = "Переименованный";
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.RenameCommand).ExecuteAsync(renameFile);
            await UntilAsync(() => !renameFile.IsEditing && !app.Windows.OfType<ProgressWindow>().Any());
            Assert.EndsWith("Переименованный.txt", Uri.UnescapeDataString(renameFile.FullPath));
            var directoryTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) =>
            {
                var dialog = app.Windows.OfType<DirectoryNameDialog>().FirstOrDefault();
                if(dialog is null) return;
                ((TextBox)dialog.FindName("DirectoryNameTextBox")).Text = "Новая папка";
                Descendants<Button>(dialog).Single(button => button.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }, Dispatcher.CurrentDispatcher);
            try { await Assert.IsAssignableFrom<IAsyncCommand>(vm.CreateDirectoryCommand).ExecuteAsync(); }
            finally { directoryTimer.Stop(); }
            await UntilAsync(() => inner.Children.OfType<IContainerSystemItem>().Any(item => item.Name == "Новая папка") &&
                !app.Windows.OfType<ProgressWindow>().Any());
            // Archive selection removes descendants without interpreting encoded names as Windows paths.
            Assert.Single(FileExplorerSelectionPolicy.NormalizeForOperation(
                new ISystemItem[] { inner, file }, scope.Resolve<IStorageFacade>()));
            foreach(string culture in new[] { "ru-RU", "en-US", "uk-UA", "de-DE" })
            foreach(string theme in new[] { "Light", "Dark" })
            {
                LocalizationManager.SelectCulture(culture);
                var dictionary = new ResourceDictionary { Source = new Uri($"/CryptoBook;component/Themes/{theme}Theme.xaml", UriKind.Relative) };
                app.Resources.MergedDictionaries.Add(dictionary);
                window.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Contains(ArchivePathPolicy.Text("Editable"), window.Title);
                int confirmationCount = messages.Confirmations.Count;
                vm.DeleteCommand.Execute(new[] { renameFile });
                await UntilAsync(() => messages.Confirmations.Count == confirmationCount + 1);
                var confirmation = messages.Confirmations[^1];
                Assert.Equal(ArchivePathPolicy.Text("DeleteTitle"), confirmation.Title);
                Assert.Equal(ArchivePathPolicy.Text("DeleteWarning"), confirmation.Message);
                Assert.DoesNotContain("Android", confirmation.Message, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(renameFile, inner.Children); // Canceling must preserve the entry.
                Render(window, culture + "-" + theme + "-Explorer");
                Guid promptId = windows.CreateWindow<ArchivePasswordWindow>(new Dictionary<string, object?>
                {
                    ["source"] = protectedArchive, ["retry"] = false
                });
                var prompt = Assert.IsType<ArchivePasswordWindow>(windows.FindHostWindow(promptId)!.Window);
                prompt.Show();
                prompt.UpdateLayout();
                var passwordVm = Assert.IsType<ArchivePasswordViewModel>(prompt.DataContext);
                var passwordBox = Assert.IsType<PasswordBox>(prompt.FindName("ArchivePassword"));
                passwordBox.Password = "temporary";
                Assert.Equal(9, passwordVm.Password!.Length);
                Render(prompt, culture + "-" + theme + "-Password");
                prompt.Close();
                using var ignored = windows.GetResult<System.Security.SecureString>(promptId);
                Assert.Null(passwordVm.Password);
                app.Resources.MergedDictionaries.Remove(dictionary);
            }
            LocalizationManager.SelectCulture("ru-RU");
            messages.AllowConfirmation = true;
            try
            {
                vm.DeleteCommand.Execute(new[] { renameFile });
                await UntilAsync(() => !inner.Children.Contains(renameFile) && !app.Windows.OfType<ProgressWindow>().Any());
            }
            finally { messages.AllowConfirmation = false; }
            Assert.Equal(ArchivePathPolicy.Text("DeleteWarning"), messages.Confirmations[^1].Message);
            Console.WriteLine("ARCHIVE_UI: themes and preview passed");
            // Navigation via Up, Back, Forward, and the editable address uses the same history.
            vm.UpCommand.Execute(null);
            await UntilAsync(() => vm.CurrentPath == root);
            vm.BackCommand.Execute(null);
            await UntilAsync(() => vm.CurrentPath == inner.FullPath);
            Console.WriteLine("ARCHIVE_UI: history and address passed");
            vm.ForwardCommand.Execute(null);
            await UntilAsync(() => vm.CurrentPath == root);
            vm.AddressText = archive + "!/Документы";
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.ApplyAddressCommand).ExecuteAsync();
            Assert.Equal(inner.FullPath, vm.CurrentPath);
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.BackCommand).ExecuteAsync();
            Assert.Equal(root, vm.CurrentPath);
            Assert.True(vm.ForwardCommand.CanExecute(null));
            vm.AddressText = archive + "!/missing-directory";
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.ApplyAddressCommand).ExecuteAsync();
            Assert.Single(messages.Errors);
            Assert.Equal(root, vm.CurrentPath);
            Assert.True(vm.ForwardCommand.CanExecute(null));
            messages.Errors.Clear();
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.ForwardCommand).ExecuteAsync();
            Assert.Equal(inner.FullPath, vm.CurrentPath);
            vm.AddressText = archive + "!/../outside";
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.ApplyAddressCommand).ExecuteAsync();
            Assert.Single(messages.Errors);
            Assert.Contains(ArchivePathPolicy.Text("UnsafePath"), messages.Errors[0]);
            Assert.Equal(inner.FullPath, vm.CurrentPath);
            Assert.Same(inner, vm.SelectedItem);
            messages.Errors.Clear();
            Assert.True(await navigation.NavigateAsync(inner.FullPath, FileExplorerNavigationMode.Standard));
            vm.FilterText = "Текст";
            await UntilAsync(() => vm.ChildrenView.Cast<object>().Count() == 1);
            vm.FilterText = "";
            vm.CopyCommand.Execute(new[] { file });
            string destination = Directory.CreateDirectory(Path.Combine(directory.Path, "Извлечено")).FullName;
            Assert.True(await navigation.NavigateAsync(destination, FileExplorerNavigationMode.Standard));
            Assert.Equal(destination, vm.CurrentPath);
            Assert.True(vm.PasteCommand.CanExecute(null));
            var paste = Assert.IsAssignableFrom<IAsyncCommand>(vm.PasteCommand);
            await paste.ExecuteAsync();
            await UntilAsync(() => File.Exists(Path.Combine(destination, "Текст.txt")));
            Assert.Equal("Просмотр внутри архива 🔐", await File.ReadAllTextAsync(Path.Combine(destination, "Текст.txt")));
            await UntilAsync(() => !app.Windows.OfType<ProgressWindow>().Any());
            Assert.Equal(destination, vm.CurrentPath);
            Assert.True(vm.PasteCommand.CanExecute(null));
            bool conflictShown = false;
            var conflictTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) =>
            {
                var conflict = app.Windows.OfType<FileConflictDialog>().FirstOrDefault();
                if(conflict is null) return;
                var conflictVm = (FileConflictDialogViewModel)conflict.DataContext;
                Assert.False(conflictVm.ReplaceCommand.CanExecute(null));
                conflictShown = true;
                conflictVm.KeepBothCommand.Execute(null);
            }, Dispatcher.CurrentDispatcher);
            try
            {
                await paste.ExecuteAsync();
                await UntilAsync(() => Directory.GetFiles(destination, "*.txt").Length == 2 && !app.Windows.OfType<ProgressWindow>().Any(),
                    "Second paste did not complete.", () => $"Conflict shown: {conflictShown}. Current path: {vm.CurrentDisplayPath}. " +
                        $"Destination files: {Directory.GetFiles(destination).Length}. Errors: {string.Join(", ", messages.Errors)}");
            }
            finally { conflictTimer.Stop(); }
            Assert.True(conflictShown);
            Console.WriteLine("ARCHIVE_UI: copy and paste passed");
            // Refresh retains the nested archive folder and history without adding a drive.
            await navigation.RefreshDrivesAsync(default);
            Assert.True(await navigation.NavigateAsync(root, FileExplorerNavigationMode.Standard));
            Assert.False(vm.IsCurrentDirectoryUnavailable);
            Assert.Same(archiveDirectory, vm.SelectedItem);
            vm.UpCommand.Execute(null);
            await UntilAsync(() => vm.CurrentPath == directory.Path);
            Assert.False(vm.IsArchiveView);
            Assert.Equal(driveCount, vm.GetDrives.Count);
            Assert.DoesNotContain(vm.GetDrives, drive => ArchiveStorageProvider.IsArchive(drive.Location));
            Assert.Single(vm.ChildrenView.OfType<IFileItem>(), file => file.FullPath == archive);
            Assert.DoesNotContain(vm.ChildrenView.Cast<ISystemItem>(), item => ReferenceEquals(item, archiveDirectory));
            vm.BackCommand.Execute(null);
            await UntilAsync(() => vm.CurrentPath == root);
            Assert.Same(archiveDirectory, vm.SelectedItem);
            vm.ForwardCommand.Execute(null);
            await UntilAsync(() => vm.CurrentPath == directory.Path);
            Console.WriteLine("ARCHIVE_UI: drive refresh and exit passed");
            // Regression: updating an entry reopens the browsing session. Deleting
            // the source after leaving the archive must release it before native recycling.
            localArchive = Assert.IsAssignableFrom<IContainerSystemItem>(vm.SelectedItem).Children
                .OfType<IFileItem>().Single(item => item.FullPath == archive);
            int deletePrompts = messages.Confirmations.Count;
            var delete = Assert.IsAssignableFrom<IAsyncCommand>(vm.DeleteCommand);
            await delete.ExecuteAsync(new[] { localArchive });
            await UntilAsync(() => messages.Confirmations.Count == deletePrompts + 1 && !app.Windows.OfType<ProgressWindow>().Any());
            Assert.True(File.Exists(archive));
            Assert.Same(archiveDirectory, Assert.Single(vm.ArchiveDirectories));
            Assert.Null(recycleBin.Result);
            var lockedDeletion = await new WindowsRecycleBinService().RecycleBatchAsync([archive]);
            Assert.False(lockedDeletion.Success);
            Assert.Equal(0, lockedDeletion.CompletedCount);
            Assert.Contains("0x80270027", lockedDeletion.Failure?.ErrorMessage ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(archive));
            Console.WriteLine("ARCHIVE_UI: retained source reproduced 0x80270027");
            messages.AllowConfirmation = true;
            try
            {
                await delete.ExecuteAsync(new[] { localArchive });
                await UntilAsync(() => recycleBin.Result is not null && !app.Windows.OfType<ProgressWindow>().Any());
                Assert.True(recycleBin.Result!.Success, recycleBin.Result.Failure?.ErrorMessage);
                Assert.Equal(1, recycleBin.Result.CompletedCount);
                Assert.Equal(0, recycleBin.Result.PermanentlyDeletedCount);
                Assert.False(File.Exists(archive));
                Assert.Empty(vm.ArchiveDirectories);
                Assert.DoesNotContain(Descendants<TreeViewItem>(tree), item => ReferenceEquals(item.DataContext, archiveDirectory));
                Assert.DoesNotContain(vm.ChildrenView.OfType<IFileItem>(), item => item.FullPath == archive);
                Assert.Empty(messages.Errors);
                vm.BackCommand.Execute(null);
                await UntilAsync(() => vm.CurrentPath != directory.Path);
                Assert.False(vm.IsArchiveView);
                Assert.Empty(messages.Errors);
                vm.ForwardCommand.Execute(null);
                await UntilAsync(() => vm.CurrentPath == directory.Path);
            }
            finally
            {
                messages.AllowConfirmation = false;
                string? recycled = recycleBin.Result?.Results.FirstOrDefault(item => item.Success)?.AffectedPath;
                if(recycled is not null && !File.Exists(archive))
                    await RecycleBinValidation.RestoreAsync(recycled, archive);
            }
            Assert.True(await navigation.OpenArchiveAsync(archive, default));
            Assert.NotEqual(root, vm.CurrentPath);
            inner = Assert.IsAssignableFrom<IContainerSystemItem>(vm.SelectedItem).Children.OfType<IContainerSystemItem>().Single();
            Assert.True(await navigation.NavigateAsync(inner.FullPath, FileExplorerNavigationMode.Standard));
            Assert.DoesNotContain(inner.Children, item => item.Name == "Переименованный");
            Assert.True(await navigation.NavigateAsync(directory.Path, FileExplorerNavigationMode.Standard));
            Console.WriteLine("ARCHIVE_UI: edited archive recycled, restored and reopened");
            var beforeCancel = vm.SelectedItem;
            var rootsBeforeCancel = vm.ArchiveDirectories;
            var cancelTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) =>
            {
                if(app.Windows.OfType<ArchivePasswordWindow>().FirstOrDefault()?.DataContext is ArchivePasswordViewModel prompt)
                    prompt.CancelCommand.Execute(null);
            }, Dispatcher.CurrentDispatcher);
            try { Assert.False(await navigation.NavigateAsync(protectedArchive, FileExplorerNavigationMode.Standard)); }
            finally { cancelTimer.Stop(); }
            Assert.Equal(directory.Path, vm.CurrentPath);
            Assert.Same(beforeCancel, vm.SelectedItem);
            Assert.Same(rootsBeforeCancel, vm.ArchiveDirectories);
            Assert.Null(archives.FindRoot(vm.WindowId, protectedArchive, scope.Resolve<IStorageFacade>()));
            using(var unlocked = File.Open(protectedArchive, FileMode.Open, FileAccess.Write, FileShare.None)) { }
            int attempts = 0;
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) =>
            {
                var prompt = app.Windows.OfType<ArchivePasswordWindow>().FirstOrDefault();
                if(prompt is null) return;
                var passwordVm = (ArchivePasswordViewModel)prompt.DataContext;
                var box = (PasswordBox)prompt.FindName("ArchivePassword");
                box.Password = ++attempts == 1 ? "wrong" : "Пароль 🔐";
                passwordVm.AcceptCommand.Execute(null);
            }, Dispatcher.CurrentDispatcher);
            try { Assert.True(await navigation.OpenArchiveAsync(protectedArchive, default)); }
            finally { timer.Stop(); }
            Assert.Equal(2, attempts);
            Console.WriteLine("ARCHIVE_UI: password retry passed");
            Assert.True(vm.IsArchiveView);
            Assert.Equal(driveCount, vm.GetDrives.Count);
            Assert.IsAssignableFrom<IDirectoryItem>(vm.SelectedItem);
            Assert.Equal(directory.Path, CryptoBook.Properties.Settings.Default.LastDirectory_FileExplorer);
            // Open an archive document through the real command, close its explorer,
            // edit it, and save through the ordinary File menu into the encrypted archive.
            var protectedFolder = Assert.IsAssignableFrom<IContainerSystemItem>(vm.SelectedItem).Children.OfType<IContainerSystemItem>().Single();
            Assert.True(await navigation.NavigateAsync(protectedFolder.FullPath, FileExplorerNavigationMode.Standard));
            var protectedText = Assert.IsAssignableFrom<IContainerSystemItem>(vm.SelectedItem).Children.OfType<IFileItem>().Single(item => item.Name == "Текст");
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.OpenCommand).ExecuteAsync(new[] { protectedText });
            Assert.True(window.IsVisible);
            var documents = container.Resolve<IDocumentSession>();
            await UntilAsync(() => documents.FilePath?.StartsWith("archive://", StringComparison.Ordinal) == true);
            window.Close();
            var editor = container.Resolve<IRichTextBoxService>();
            editor.Document.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("Сохранено обратно")));
            Assert.True(documents.IsDirty);
            Assert.True(await container.Resolve<IMenuFileModel>().TrySaveCurrentAsync());
            Assert.False(documents.IsDirty);
            documents.Close();
            string savedOutput = Path.Combine(directory.Path, "Сохранённый архив");
            await service.ExtractAsync(protectedArchive, savedOutput, "Пароль 🔐");
            Assert.Contains("Сохранено обратно", await File.ReadAllTextAsync(Path.Combine(savedOutput, "Документы/Текст.txt")));
            // CryptoBook protection is preserved independently of the archive password.
            container.Resolve<IKeyProvider>().SetKey("g7L!2x9R#v4M$z8Q");
            var secureFiles = container.Resolve<ISecureFileProcessor>();
            string protectedDocument = Path.Combine(directory.Path, "Защищённый.cbook");
            using(var plaintext = new MemoryStream("Защищённый документ"u8.ToArray()))
                await secureFiles.EncryptStreamAsync(plaintext, ".txt", protectedDocument);
            string documentArchive = Path.Combine(directory.Path, "protected-document.zip");
            await service.CreateAsync([protectedDocument], documentArchive, ArchiveFormat.Zip);
            Guid documentOwner = Guid.NewGuid();
            var documentRoot = await archives.MountAsync(documentOwner, documentArchive, null, default);
            var protectedEntry = Assert.Single(await archives.GetChildrenAsync(documentRoot));
            Assert.True((await container.Resolve<IWorkspaceFileOpenService>().OpenAsync(protectedEntry.Location.ToString())).Success);
            archives.CloseOwner(documentOwner);
            Assert.IsType<SecureFileTemplate>(documents.Template);
            editor.Document.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("Защита сохранена")));
            messages.AllowConfirmation = true;
            try { Assert.True(await container.Resolve<IMenuFileModel>().TrySaveCurrentAsync()); }
            finally { messages.AllowConfirmation = false; }
            documents.Close();
            string protectedOutput = Path.Combine(directory.Path, "protected-output");
            await service.ExtractAsync(documentArchive, protectedOutput);
            string savedProtectedFile = Path.Combine(protectedOutput, "Защищённый.cbook");
            Assert.True(await container.Resolve<ISecureFileValidator>().HasCryptoBookHeaderAsync(savedProtectedFile));
            await using(var decrypted = await secureFiles.DecryptFileContentAsync(savedProtectedFile))
            {
                var restored = await container.Resolve<IFlowDocumentLoadService>().PrepareAsync(decrypted.Content, new XamlPackageFileTemplate());
                Assert.Contains("Защита сохранена", new System.Windows.Documents.TextRange(restored.ContentStart, restored.ContentEnd).Text);
            }
            container.Resolve<IKeyProvider>().Clear();
            using(var editable = File.Open(protectedArchive, FileMode.Open, FileAccess.Write, FileShare.None)) { }
            using(var editable = File.Open(archive, FileMode.Open, FileAccess.Write, FileShare.None)) { }
            Assert.Empty(listener.Errors);
            Assert.Empty(messages.Errors);
        }
        finally
        {
            try
            {
                window.Close();
                app.Resources.MergedDictionaries.Remove(light);
                PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
                LocalizationManager.SelectCulture("en-US");
            }
            finally { window.Dispatcher.UnhandledException -= RecordDispatcherFailure; }
        }
        dispatcherFailure?.Throw();
    });

    private void RecordDispatcherFailure(object sender, DispatcherUnhandledExceptionEventArgs args)
    {
        dispatcherFailure ??= ExceptionDispatchInfo.Capture(args.Exception);
        args.Handled = true;
    }

    private async Task UntilAsync(Func<bool> condition, string timeoutMessage = "Explorer operation timed out.",
        Func<string?>? explainTimeout = null)
    {
        var watch = Stopwatch.StartNew();
        while(!condition())
        {
            dispatcherFailure?.Throw();
            if(watch.Elapsed >= TimeSpan.FromSeconds(30))
                Assert.Fail($"{timeoutMessage} {explainTimeout?.Invoke()}");
            await Task.Delay(25);
        }
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        dispatcherFailure?.Throw();
    }

    private static string? TreeSelectionIssue(TreeView tree, IContainerSystemItem item, IContainerSystemItem parent)
    {
        if(!ReferenceEquals(tree.SelectedItem, item))
        {
            return $"Selected: {(tree.SelectedItem as ISystemItem)?.FullPath ?? "(none)"}. " +
                $"Model selected: {item.IsSelected}. {DescribeRealizedTreePath(tree, item)}";
        }
        var row = Descendants<TreeViewItem>(tree).SingleOrDefault(node => ReferenceEquals(node.DataContext, item));
        if(row is null) return "The selected item has no rendered row.";
        if(ItemsControl.ItemsControlFromItemContainer(row) is not TreeViewItem parentRow ||
           !ReferenceEquals(parentRow.DataContext, parent)) return "The rendered row is under a different parent.";
        var label = Descendants<TextBlock>(row).FirstOrDefault(text => text.Text == item.Name);
        if(label is not { IsVisible: true, IsArrangeValid: true })
            return $"Label present: {label is not null}. Visible: {label?.IsVisible}. Arranged: {label?.IsArrangeValid}.";
        var origin = label.TransformToAncestor(tree).Transform(new Point(0, 0));
        return origin.X >= 0 && origin.X <= tree.ActualWidth - 20 &&
               origin.Y >= 0 && origin.Y <= tree.ActualHeight - 20
            ? null : $"Label origin: {origin}. Tree size: {tree.ActualWidth} x {tree.ActualHeight}.";
    }

    private static string DescribeRealizedTreePath(TreeView tree, ISystemItem target)
    {
        var path = new Stack<ISystemItem>();
        for(ISystemItem? item = target; item is not null; item = item.Parent)
            path.Push(item);
        ItemsControl owner = tree;
        var states = new List<string>();
        foreach(var item in path)
        {
            int index = owner.Items.IndexOf(item);
            if(owner.ItemContainerGenerator.ContainerFromItem(item) is not TreeViewItem row)
            {
                states.Add($"{item.FullPath} missing at index {index} of {owner.Items.Count}");
                break;
            }
            states.Add($"{item.FullPath} at index {index}, expanded {row.IsExpanded}, selected {row.IsSelected}");
            owner = row;
        }
        return string.Join(" > ", states);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T: DependencyObject
    {
        for(int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if(child is T result) yield return result;
            foreach(var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
    private static void Render(Window window, string name)
    {
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while(root.Parent is not null && !Directory.Exists(Path.Combine(root.FullName, "CryptoBook.Tests"))) root = root.Parent;
        string folder = Path.Combine(root.FullName, "artifacts", "ArchiveStage2", "screenshots");
        Directory.CreateDirectory(folder);
        using var output = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(output);
    }
    private sealed class BindingErrors: TraceListener
    {
        public List<string> Errors { get; } = [];
        public override void Write(string? message) { if(!string.IsNullOrEmpty(message)) Errors.Add(message); }
        public override void WriteLine(string? message) => Write(message);
    }
    private sealed class FolderRecycleBin(string folder): IRecycleBinService
    {
        internal Func<string> BeforeRecycle { get; set; } = null!;
        internal string? DirectoryAtRecycle { get; private set; }
        public Task<FileOperationResult> RecycleAsync(string path, CancellationToken cancellationToken = default)
        {
            Assert.Equal(folder, path);
            DirectoryAtRecycle = BeforeRecycle();
            Directory.Move(folder, folder + "-recycled");
            return Task.FromResult(FileOperationResult.Ok());
        }
    }

    private sealed class RecordingRecycleBin: IRecycleBinService
    {
        private readonly WindowsRecycleBinService native = new();
        internal FileOperationBatchResult? Result { get; private set; }
        public Task<FileOperationResult> RecycleAsync(string path, CancellationToken cancellationToken = default) =>
            native.RecycleAsync(path, cancellationToken);
        public Task<RecycleBinDeletionPlan> PlanDeletionAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default) =>
            native.PlanDeletionAsync(paths, cancellationToken);
        public async Task<FileOperationBatchResult> RecycleBatchAsync(IReadOnlyList<string> paths,
            IProgressReporter? progress = null, CancellationToken cancellationToken = default) =>
            Result = await native.RecycleBatchAsync(paths, progress, cancellationToken);
    }

    private sealed class RecordingMessages: IMessageService
    {
        internal List<string> Errors { get; } = [];
        internal List<(string Title, string Message)> Confirmations { get; } = [];
        internal bool AllowConfirmation { get; set; }
        public Task<Guid> ShowMessage(string title, string message, bool isCanceled = false)
        {
            if(isCanceled)
            {
                Confirmations.Add((title, message));
                return Task.FromResult(Guid.Empty);
            }
            Errors.Add(title + ": " + message);
            Console.WriteLine("ARCHIVE_UI_MESSAGE: " + title + ": " + message);
            return Task.FromResult(Guid.Empty);
        }
        public void CloseDialog(Guid id) { }
        public bool ShowConfirmation(Guid id) => AllowConfirmation;
    }

    private sealed class NoRecovery: IDocumentRecoveryService
    {
        public bool HasSnapshot => false;
        public void Start() { }
        public Task StopAsync() => Task.CompletedTask;
        public Task<bool> RestoreSnapshotAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task DeleteSnapshotAsync() => Task.CompletedTask;
        public void Dispose() { }
    }
}

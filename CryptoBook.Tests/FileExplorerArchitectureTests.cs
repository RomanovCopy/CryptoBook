using Autofac;

using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Injections;
using CryptoBook.Interfaces;
using CryptoBook.Services;
using CryptoBook.Security;
using CryptoBook.Validation;
using CryptoBook.ViewModels;

using System.IO;
using System.Reflection;

using Xunit;

namespace CryptoBook.Tests;

[Collection("Settings UI")]
public sealed class FileExplorerArchitectureTests
{
    [WpfFact]
    public Task WindowSettings_OnlyLoadedLiveModelsCanSave() => WpfTestApplication.RunAsync(app =>
    {
        var provider = MemorySettingsProvider.Install();
        using var container = new Startup().ConfigureServices(app);
        using var scope = container.BeginLifetimeScope();
        var model = scope.Resolve<IFileExplorerModel>();
        Assert.Same(model, scope.Resolve<IExplorerNavigationHost>());
        Assert.Same(scope.Resolve<ExplorerViewSynchronizationService>(), scope.Resolve<IExplorerOperationHost>());
        int saves = provider.SaveCount;
        model.Execute_Closing(null);
        Assert.Equal(saves, provider.SaveCount);

        model.Execute_Loaded(null);
        model.WindowWidth = 985;
        model.WindowState = System.Windows.WindowState.Maximized;
        model.Execute_Loaded(null);
        Assert.Equal(985, model.WindowWidth);
        model.Execute_Closing(null);
        model.Execute_Closed(null);
        model.WindowWidth = 1234;
        model.Execute_Closing(null);
        Assert.Equal(saves + 1, provider.SaveCount);
        Assert.False(model.CanExecute_Loaded(null));
        Assert.False(model.CanExecute_Closing(null));
        Assert.True(scope.Resolve<IExplorerOperationHost>().IsClosed);

        Properties.Settings.Default.Reload();
        using var next = container.BeginLifetimeScope();
        var reopened = next.Resolve<IFileExplorerModel>();
        reopened.Execute_Loaded(null);
        Assert.Equal(985, reopened.WindowWidth);
        Assert.Equal(System.Windows.WindowState.Maximized, reopened.WindowState);
    });

    [Fact]
    public void FilePropertiesService_RejectsMissingPathBeforeCallingShell()
    {
        string missingPath = Path.Combine(
            Path.GetTempPath(),
            $"cryptobook-missing-{Guid.NewGuid():N}");

        var result = new WindowsFilePropertiesService().Show(missingPath);

        Assert.False(result.Success);
        Assert.Equal("shell:properties", result.Action);
        Assert.Equal(missingPath, result.Target);
    }

    [Fact]
    public void DocumentEntryPoints_DependOnWorkspaceFileOpenService()
    {
        AssertConstructorUsesWorkspaceOpener(typeof(RecentDocumentsViewModel));
        AssertConstructorUsesWorkspaceOpener(typeof(PinnedDocumentsViewModel));
    }

    [Fact]
    public void PrimaryFileSelection_DoesNotUseWindowsPickerDialogs()
    {
        string[] sourceFiles =
        [
            FindRepositoryFile("CryptoBook", "Services", "FilePickerService.cs"),
            FindRepositoryFile("CryptoBook", "Services", "FolderPickerService.cs"),
            FindRepositoryFile("CryptoBook", "Services", "LocalFolderPickerService.cs"),
            FindRepositoryFile("CryptoBook", "Models", "MediaPlayerModel.cs")
        ];

        foreach(string sourceFile in sourceFiles)
        {
            string source = File.ReadAllText(sourceFile);
            Assert.DoesNotContain("OpenFileDialog", source);
            Assert.DoesNotContain("FolderBrowserDialog", source);
        }
    }

    [Fact]
    public void ProtectedCopy_IsPrimaryToolbarActionAndKeepsLegacyReplacementSeparate()
    {
        string viewSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook",
            "Views",
            "FileExplorer.xaml"));
        Assert.Contains(
            "Command=\"{Binding CreateProtectedCopyCommand, UpdateSourceTrigger=PropertyChanged}\"",
            viewSource);
        Assert.Contains(
            "PlacementTarget.Tag.EncryptCommand",
            viewSource);
        // FileExplorerProgressTests exercises the command through IFileSecurityService.
    }

    [Fact]
    public void HomeOpenCommand_DelegatesToFileExplorer()
    {
        string source = File.ReadAllText(FindRepositoryFile(
            "CryptoBook",
            "ViewModels",
            "HomeViewModel.cs"));

        Assert.Contains("menuFileViewModel.OpenFile", source);
        Assert.DoesNotContain("IFilePickerService", source);
    }

    [Fact]
    public void ManageMode_ExposesOpenButtonForCurrentSelection()
    {
        string source = File.ReadAllText(FindRepositoryFile(
            "CryptoBook",
            "Views",
            "FileExplorer.xaml"));

        Assert.Contains("<Setter Property=\"Command\" Value=\"{Binding OpenCommand}\"/>", source);
        Assert.Contains(
            "<Setter Property=\"CommandParameter\" Value=\"{Binding SelectedItemsSnapshot}\"/>",
            source);
        Assert.Contains(
            "<DataTrigger Binding=\"{Binding IsPickerMode}\" Value=\"True\">",
            source);
        Assert.Contains(
            "<Setter Property=\"Command\" Value=\"{Binding ConfirmSelectionCommand}\"/>",
            source);
    }

    [WpfFact]
    public Task ManageMode_UsesWorkspaceOpenerAndClosesOnlyAfterSuccessfulOpen() => WpfTestApplication.RunAsync(async app =>
    {
        var windows = new WindowManagerStub();
        var opener = new WorkspaceOpener();
        var launcher = DispatchProxy.Create<IFileLauncherService, RecordingLauncher>();
        var messages = new RecordingMessages();
        using var container = new Startup().ConfigureServices(app);
        using var scope = container.BeginLifetimeScope(builder =>
        {
            builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>()));
            builder.RegisterInstance<IWindowManager>(windows);
            builder.RegisterInstance<IWorkspaceFileOpenService>(opener);
            builder.RegisterInstance(launcher);
            builder.RegisterInstance<IMessageService>(messages);
        });
        var vm = scope.Resolve<IFileExplorerViewModel>();
        try
        {
            const string path = @"C:\work\protected.cbook";
            vm.SelectedItemsSnapshot = [new FileItem { FullPath = path, Name = "protected", Extension = ".cbook" }];
            var selected = vm.SelectedItemsSnapshot;
            Assert.True(vm.OpenWithCommand.CanExecute(selected));
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.OpenWithCommand).ExecuteAsync(selected);
            Assert.Equal([path], opener.OpenedWith);
            Assert.Empty(windows.Closed);

            Assert.True(vm.OpenCommand.CanExecute(selected));
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.OpenCommand).ExecuteAsync(selected);
            Assert.Equal([path], opener.Opened);
            Assert.Empty(windows.Closed);
            opener.Result = WorkspaceFileOpenResult.Fail("access denied");
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.ListViewItemDoubleClickCommand).ExecuteAsync(selected);
            Assert.Equal(["access denied"], messages.Errors);
            Assert.Empty(windows.Closed);
            Assert.Empty(((RecordingLauncher)launcher).Calls);
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.RevealInExplorerCommand).ExecuteAsync(selected);
            Assert.Equal([nameof(IFileLauncherService.RevealInExplorer)], ((RecordingLauncher)launcher).Calls);
            opener.Result = WorkspaceFileOpenResult.InternalSuccess();
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.OpenCommand).ExecuteAsync(selected);
            Assert.Equal([path, path, path], opener.Opened);
            Assert.Equal([vm.WindowId], windows.Closed);
            Assert.Equal([nameof(IFileLauncherService.RevealInExplorer)], ((RecordingLauncher)launcher).Calls);
        }
        finally { vm.Closed.Execute(null); }
    });

    [Fact]
    public void PropertiesCommand_UsesNativeShellPropertySheet()
    {
        string viewSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook",
            "Views",
            "FileExplorer.xaml"));
        string propertiesServiceSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook",
            "Services",
            "WindowsFilePropertiesService.cs"));
        string launcherSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook",
            "Services",
            "FileLauncherService.cs"));
        string modelSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook",
            "Models",
            "FileExplorerModel.cs"));
        string viewModelSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook",
            "ViewModels",
            "FileExplorerViewModel.cs"));

        Assert.Contains("[Common.Properties]", viewSource);
        Assert.Contains("PropertiesCommand", viewSource);
        Assert.Contains("SeeMaskInvokeIdList", propertiesServiceSource);
        Assert.Contains("ShellExecuteEx(ref info)", propertiesServiceSource);
        Assert.DoesNotContain("ShellExecuteEx", launcherSource);
        Assert.Contains("IFilePropertiesService", viewModelSource);
        Assert.DoesNotContain("Execute_PropertiesCommand", modelSource);
    }

    [WpfTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task CloseDuringOpen_CancelsOnceAndIgnoresLateResults(bool withApplication, bool fail) =>
        WpfTestApplication.RunAsync(async app =>
        {
            var windows = new WindowManagerStub();
            var pending = new TaskCompletionSource<WorkspaceFileOpenResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var opener = new WorkspaceOpener { Pending = pending.Task };
            var messages = new RecordingMessages();
            using var container = new Startup().ConfigureServices(app);
            using var scope = container.BeginLifetimeScope(builder =>
            {
                builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>()));
                builder.RegisterInstance<IWindowManager>(windows);
                builder.RegisterInstance<IWorkspaceFileOpenService>(opener);
                builder.RegisterInstance<IMessageService>(messages);
            });
            var vm = scope.Resolve<IFileExplorerViewModel>();
            vm.SelectedItemsSnapshot = [new FileItem { FullPath = @"C:\work\file.txt", Name = "file", Extension = ".txt" }];
            var selected = vm.SelectedItemsSnapshot;
            var command = Assert.IsAssignableFrom<IAsyncCommand>(withApplication ? vm.OpenWithCommand : vm.OpenCommand);
            Task opening = command.ExecuteAsync(selected);
            Assert.False(command.CanExecute(selected));
            (withApplication ? vm.OpenWithCommand : vm.ListViewItemDoubleClickCommand).Execute(selected);
            vm.Closed.Execute(null);
            if(fail) pending.SetException(new IOException("late error"));
            else pending.SetResult(WorkspaceFileOpenResult.ExternalSuccess());
            await opening.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(opener.Token.IsCancellationRequested);
            Assert.Empty(messages.Errors);
            Assert.Empty(windows.Closed);
            Assert.Single(withApplication ? opener.OpenedWith : opener.Opened);
            Assert.False(command.CanExecute(selected));
            Assert.False(vm.ListViewItemDoubleClickCommand.CanExecute(selected));
        });

    [Fact]
    public void WorkspaceOpener_UsesReadOnlyCopyAndNativeDialogForOpenWith()
    {
        string serviceSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook",
            "Services",
            "WorkspaceFileOpenService.cs"));

        Assert.Contains("FileAttributes.ReadOnly", serviceSource);
        Assert.Contains("LaunchOpenWith(protectedCopyPath)", serviceSource);

        string launcherSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook",
            "Services",
            "FileLauncherService.cs"));
        Assert.Contains("SHOpenWithDialog", launcherSource);
        Assert.DoesNotContain(
            "fileLauncherService.Open(path, \"openas\")",
            serviceSource);
    }

    [Fact]
    public void SystemOpenWithDialog_RejectsMissingFileBeforeNativeCall()
    {
        string missingPath = Path.Combine(
            Path.GetTempPath(),
            $"cryptobook-open-with-{Guid.NewGuid():N}.txt");

        LaunchResult result = new FileLauncherService()
            .ShowOpenWithDialog(missingPath);

        Assert.False(result.Success);
        Assert.Equal("shell:open-with-dialog", result.Action);
        Assert.Equal(missingPath, result.Target);
    }

    [Fact]
    public void HomeMediaPlayerCommand_ReusesSideMenuEntryPoint()
    {
        string viewModelSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook",
            "ViewModels",
            "HomeViewModel.cs"));
        string viewSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook",
            "MyPages",
            "Home.xaml"));

        Assert.Contains(
            "OpenMediaPlayer => menuContentViewModel.MediaPlayer",
            viewModelSource);
        Assert.Contains("Command=\"{Binding OpenMediaPlayer}\"", viewSource);
    }

    [Fact]
    public void MediaPlayerOpenCommand_UsesPersistentFileExplorerSelection()
    {
        Type[] parameterTypes = Assert.Single(typeof(CryptoBook.Models.MediaPlayerModel).GetConstructors())
            .GetParameters()
            .Select(parameter => parameter.ParameterType)
            .ToArray();
        string source = File.ReadAllText(FindRepositoryFile(
            "CryptoBook",
            "Models",
            "MediaPlayerModel.cs"));

        Assert.Contains(typeof(IFileExplorerService), parameterTypes);
        Assert.DoesNotContain(typeof(IFilePickerService), parameterTypes);
        Assert.Contains("_fileExplorerService.ShowFileSelection(", source);
        Assert.Contains("OpenPathAsync(", source);
        Assert.Contains("catalogSelectionPath", source);
        Assert.Contains("OpenSelectedFileAsync(selection)", source);
        Assert.Contains("_windowManager.ActivateWindow(WindowId)", source);
        Assert.Contains("OpenFileInNewWindow(selection);", source);

        int newWindowMethodStart = source.IndexOf(
            "private void OpenFileInNewWindow(",
            StringComparison.Ordinal);
        int selectedFileMethodStart = source.IndexOf(
            "private async Task OpenSelectedFileAsync(",
            newWindowMethodStart,
            StringComparison.Ordinal);
        Assert.True(newWindowMethodStart >= 0);
        Assert.True(selectedFileMethodStart > newWindowMethodStart);
        string newWindowMethod = source[
            newWindowMethodStart..selectedFileMethodStart];
        Assert.DoesNotContain(
            "_disposed || _isClosing",
            newWindowMethod);

        string pickerSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook",
            "Services",
            "FileExplorerService.cs"));
        Assert.Contains(
            "windowManager.CreateSiblingWindow<FileExplorer>(",
            pickerSource);
        Assert.Contains("windowManager.ShowWindow(windowId)", pickerSource);
        Assert.Contains("FileSelectionHandlerContextKey", pickerSource);
    }

    [WpfFact]
    public Task PersistentFileSelection_InvokesHandlerWithoutClosingExplorer() => WpfTestApplication.RunAsync(async app =>
    {
        var windows = new WindowManagerStub();
        var opener = new WorkspaceOpener();
        var picked = new List<MediaCatalogSelection>();
        using var container = new Startup().ConfigureServices(app);
        using var scope = container.BeginLifetimeScope(builder =>
        {
            builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>
            {
                [FileExplorerService.ModeContextKey] = FileExplorerMode.SelectFile,
                [FileExplorerService.FileSelectionHandlerContextKey] = (Action<MediaCatalogSelection>)picked.Add
            }));
            builder.RegisterInstance<IWindowManager>(windows);
            builder.RegisterInstance<IWorkspaceFileOpenService>(opener);
        });
        var vm = scope.Resolve<IFileExplorerViewModel>();
        var first = new FileItem { FullPath = @"C:\Media\one.jpg" };
        var second = new FileItem { FullPath = @"C:\Media\two.mp4" };
        try
        {
            vm.SelectedListItem = first;
            vm.SelectedItemsSnapshot = [first];
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.OpenCommand).ExecuteAsync(vm.SelectedItemsSnapshot);
            vm.SelectedItemsSnapshot = [second];
            await Assert.IsAssignableFrom<IAsyncCommand>(vm.ListViewItemDoubleClickCommand).ExecuteAsync(vm.SelectedItemsSnapshot);
            Assert.Equal([first.FullPath, second.FullPath], picked.Select(item => item.SelectedPath));
            Assert.Empty(opener.Opened);
            Assert.Empty(windows.Closed);
            Assert.False(vm.HasResult);
        }
        finally { vm.Closed.Execute(null); }
        vm.ConfirmSelectionCommand.Execute(null);
        vm.CancelSelectionCommand.Execute(null);
        Assert.Equal(2, picked.Count);
        Assert.Empty(windows.Closed);
    });

    [WpfTheory]
    [InlineData(FileExplorerMode.SelectFolder)]
    [InlineData(FileExplorerMode.SelectFile)]
    public Task Picker_ConfirmsOnlyTheRequestedKindWithoutOpeningFiles(FileExplorerMode mode) =>
        WpfTestApplication.RunAsync(async app =>
        {
            var windows = new WindowManagerStub();
            var opener = new WorkspaceOpener();
            using var container = new Startup().ConfigureServices(app);
            using var scope = container.BeginLifetimeScope(builder =>
            {
                builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>
                    { [FileExplorerService.ModeContextKey] = mode }));
                builder.RegisterInstance<IWindowManager>(windows);
                builder.RegisterInstance<IWorkspaceFileOpenService>(opener);
            });
            var vm = scope.Resolve<IFileExplorerViewModel>();
            var file = new FileItem { FullPath = @"C:\work\note.txt" };
            var folder = scope.Resolve<IDirectoryItem>();
            folder.FullPath = @"C:\work";
            try
            {
                vm.SelectedListItem = folder;
                Assert.Equal(mode == FileExplorerMode.SelectFolder, vm.ConfirmSelectionCommand.CanExecute(null));
                Assert.True(vm.ListViewItemDoubleClickCommand.CanExecute(folder));
                vm.SelectedListItem = file;
                vm.SelectedItemsSnapshot = [file];
                var command = Assert.IsAssignableFrom<IAsyncCommand>(vm.ListViewItemDoubleClickCommand);
                Assert.Equal(mode == FileExplorerMode.SelectFile, command.CanExecute(vm.SelectedItemsSnapshot));
                await command.ExecuteAsync(vm.SelectedItemsSnapshot);
                if(mode == FileExplorerMode.SelectFolder)
                {
                    Assert.Empty(windows.Closed);
                    Assert.False(vm.CanUseFlatView);
                    vm.SelectedListItem = folder;
                    vm.ConfirmSelectionCommand.Execute(null);
                }
                Assert.Equal(mode == FileExplorerMode.SelectFile ? file.FullPath : folder.FullPath, vm.Result);
                Assert.Equal([vm.WindowId], windows.Closed);
                Assert.Empty(opener.Opened);
            }
            finally { vm.Closed.Execute(null); }
        });

    [Fact]
    public void FileExplorerService_PersistentSelection_IsModelessAndKeepsHandler()
    {
        var windows = new WindowManagerStub();
        var service = new FileExplorerService(
            windows,
            new FileManagerService([]));
        MediaCatalogSelection? selected = null;
        Action<MediaCatalogSelection> handler = value => selected = value;

        service.ShowFileSelection(@"C:\Media", handler);

        Assert.Equal(typeof(CryptoBook.Views.FileExplorer), windows.CreatedType);
        Assert.True(windows.CreatedAsSibling);
        Assert.Equal(1, windows.ShowCount);
        Assert.Equal(0, windows.ShowDialogCount);
        Assert.Equal(
            FileExplorerMode.SelectFile,
            windows.Arguments?[FileExplorerService.ModeContextKey]);
        var selectionHandler = Assert.IsType<Action<MediaCatalogSelection>>(
            windows.Arguments?[FileExplorerService.FileSelectionHandlerContextKey]);
        var selection = new MediaCatalogSelection(@"C:\Media\video.mp4", []);
        selectionHandler(selection);
        Assert.Same(selection, selected);
    }

    [Fact]
    public void FileExplorerService_PersistentSelection_ReusesWindowAndReplacesHandler()
    {
        var windows = new WindowManagerStub();
        var service = new FileExplorerService(windows, new FileManagerService([]));
        var firstSelections = new List<MediaCatalogSelection>();
        var currentSelections = new List<MediaCatalogSelection>();
        service.ShowFileSelection(@"C:\Media", firstSelections.Add);
        Guid windowId = windows.CreatedWindowId;
        var handler = Assert.IsType<Action<MediaCatalogSelection>>(
            windows.Arguments?[FileExplorerService.FileSelectionHandlerContextKey]);
        var first = new MediaCatalogSelection(@"C:\Media\first.jpg", []);
        handler(first);

        service.ShowFileSelection(@"C:\Other", currentSelections.Add);
        service.ShowFileSelection(null, currentSelections.Add);
        var second = new MediaCatalogSelection(@"C:\Media\second.jpg", []);
        handler(second);
        handler(first);

        Assert.Equal(1, windows.CreateCount);
        Assert.Equal(1, windows.ShowCount);
        Assert.Equal([windowId, windowId], windows.ActivatedWindowIds);
        Assert.Equal(@"C:\Media", windows.Arguments?[FileExplorerService.InitialDirectoryContextKey]);
        Assert.Equal([first], firstSelections);
        Assert.Equal([second, first], currentSelections);
    }

    [Fact]
    public void FileExplorerService_PersistentSelection_RecreatesClosedWindow()
    {
        var windows = new WindowManagerStub();
        var service = new FileExplorerService(windows, new FileManagerService([]));
        var selections = new List<MediaCatalogSelection>();
        service.ShowFileSelection(null, _ => Assert.Fail("Closed window handler was invoked."));
        Guid firstWindowId = windows.CreatedWindowId;
        var oldHandler = Assert.IsType<Action<MediaCatalogSelection>>(
            windows.Arguments?[FileExplorerService.FileSelectionHandlerContextKey]);
        windows.CloseWindow(firstWindowId);

        service.ShowFileSelection(@"C:\Other", selections.Add);
        var handler = Assert.IsType<Action<MediaCatalogSelection>>(
            windows.Arguments?[FileExplorerService.FileSelectionHandlerContextKey]);
        var selection = new MediaCatalogSelection(@"C:\Other\video.mp4", []);
        oldHandler(selection);
        handler(selection);

        Assert.Equal(2, windows.CreateCount);
        Assert.Equal(2, windows.ShowCount);
        Assert.NotEqual(firstWindowId, windows.CreatedWindowId);
        Assert.Empty(windows.ActivatedWindowIds);
        Assert.Equal([selection], selections);
    }

    [Fact]
    public async Task FileExplorerService_PickersAndManageWindow_DoNotReplacePersistentSelection()
    {
        var windows = new WindowManagerStub();
        var service = new FileExplorerService(windows, new FileManagerService([]));
        service.ShowFileSelection(@"C:\Media", _ => { });
        Guid selectionWindowId = windows.CreatedWindowId;

        service.Show();
        await service.PickFileAsync(null, CancellationToken.None);
        await service.PickFolderAsync(null, CancellationToken.None);
        service.ShowFileSelection(null, _ => { });

        Assert.Equal(4, windows.CreateCount);
        Assert.Equal(2, windows.ShowCount);
        Assert.Equal(2, windows.ShowDialogCount);
        Assert.Equal([selectionWindowId], windows.ActivatedWindowIds);
    }

    [WpfFact]
    public Task PersistentFileSelection_UsesHandlerWithoutDialogResult() => WpfTestApplication.RunAsync(app =>
    {
        using IContainer container = new Startup().ConfigureServices(app);
        MediaCatalogSelection? selection = null;
        var context = new WindowContext(new Dictionary<string, object?>
        {
            [FileExplorerService.ModeContextKey] = FileExplorerMode.SelectFile,
            [FileExplorerService.FileSelectionHandlerContextKey] =
                (Action<MediaCatalogSelection>)(value => selection = value)
        });
        using ILifetimeScope scope = container.BeginLifetimeScope(builder =>
            builder.RegisterInstance<IWindowContext>(context)
                .As<IWindowContext>()
                .SingleInstance());
        IFileExplorerViewModel viewModel = scope.Resolve<IFileExplorerViewModel>();
        var file = new FileItem
        {
            Name = "video.mp4",
            FullPath = @"C:\Media\video.mp4"
        };

        try
        {
            viewModel.SelectedListItem = file;
            viewModel.SelectedItemsSnapshot = [file];

            Assert.True(viewModel.ConfirmSelectionCommand.CanExecute(null));
            viewModel.ConfirmSelectionCommand.Execute(null);

            Assert.NotNull(selection);
            Assert.Equal(file.FullPath, selection.SelectedPath);
            Assert.Empty(selection.FilePaths);
            Assert.False(viewModel.HasResult);
        }
        finally
        {
            viewModel.Closed.Execute(null);
        }
    });

    [Fact]
    public void ExplorerAndCoordinator_DoNotInterpretProviderLocatorsAsNativePaths()
    {
        string modelSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook",
            "Models",
            "FileExplorerModel.cs"));
        string selectionSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook", "Services", "ExplorerSelectionService.cs"));
        string refreshSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook", "Services", "ExplorerRefreshService.cs"));
        string synchronization = File.ReadAllText(FindRepositoryFile(
            "CryptoBook", "Services", "ExplorerViewSynchronizationService.cs"));
        string archiveSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook", "Services", "ExplorerArchiveService.cs"));
        string navigationSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook", "Services", "ExplorerNavigationService.cs"));
        string securitySource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook", "Services", "ExplorerFileSecurityService.cs"));
        string securityDialogs = File.ReadAllText(FindRepositoryFile(
            "CryptoBook", "Services", "ExplorerFileSecurityDialogs.cs"));
        string operations = File.ReadAllText(FindRepositoryFile(
            "CryptoBook", "Services", "ExplorerFileOperationService.cs"));
        string open = File.ReadAllText(FindRepositoryFile(
            "CryptoBook", "Services", "ExplorerItemOpenService.cs"));
        string edit = File.ReadAllText(FindRepositoryFile(
            "CryptoBook", "Services", "ExplorerItemEditService.cs"));
        string links = File.ReadAllText(FindRepositoryFile(
            "CryptoBook", "Services", "ExplorerDocumentLinkService.cs"));
        string coordinatorSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook",
            "Services",
            "FileOperationCoordinator.cs"));

        foreach(string source in new[] { modelSource, selectionSource, refreshSource, synchronization, archiveSource, navigationSource,
            securitySource, securityDialogs, operations, open, edit, links, coordinatorSource })
        {
            Assert.DoesNotContain("Path.Get", source);
            Assert.DoesNotContain("Path.Combine", source);
            Assert.DoesNotContain("Path.Exists", source);
            Assert.DoesNotContain("File.Exists", source);
            Assert.DoesNotContain("Directory.Exists", source);
        }
        Assert.DoesNotContain("IStorageFacade", modelSource);
        Assert.Contains("IStorageFacade", synchronization);
        Assert.Contains("IStorageFacade", coordinatorSource);
    }

    [WpfTheory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public Task DeviceDeletion_RequiresExplicitConfirmationBeforeCallingCoordinator(bool android, bool confirm) =>
        WpfTestApplication.RunAsync(app =>
        {
            var probe = new DeletionProbe(confirm);
            using var container = new Startup().ConfigureServices(app);
            using var scope = container.BeginLifetimeScope(builder =>
            {
                builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>()));
                builder.RegisterInstance<IMessageService>(probe);
                builder.RegisterInstance<IFileOperationCoordinator>(probe);
            });
            var vm = scope.Resolve<IFileExplorerViewModel>();
            try
            {
                var location = android ? AndroidLocatorCodec.Encode("phone", "/storage/emulated/0/file.txt")
                    : WpdLocatorCodec.Encode("phone", "/Download/file.txt");
                vm.SelectedItemsSnapshot = [new FileItem { Location = location, Capabilities = StorageProviderCapabilities.Delete }];
                Assert.True(vm.DeleteCommand.CanExecute(vm.SelectedItemsSnapshot));
                vm.DeleteCommand.Execute(vm.SelectedItemsSnapshot);
                Assert.Equal(LocalizationManager.GetString("Explorer.PermanentDeleteAndroidWarning"), probe.Warning);
                Assert.True(probe.AllowCancel);
                Assert.Equal(probe.DialogId, probe.ConfirmedDialog);
                if(confirm)
                    Assert.Equal([location.ToString()], probe.Deleted);
                else
                    Assert.Empty(probe.Deleted);
                Assert.False(probe.DeletedBeforeConfirmation);
            }
            finally { vm.Closed.Execute(null); }
        });

    [Fact]
    public void LocalDeletion_UsesRecoverableDeleteFlow()
    {
        string coordinatorSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook", "Services", "FileOperationCoordinator.cs"));
        string localOperationsSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook", "Services", "LocalFileOperationService.cs"));
        Assert.Contains("_localOperations.DeleteAsync", coordinatorSource);
        Assert.Contains("Explorer.RecoverableDeleteWarning", localOperationsSource);
    }

    [Fact]
    public void PickerStatus_UsesHumanReadablePathAndDynamicLabel()
    {
        string viewSource = File.ReadAllText(FindRepositoryFile(
            "CryptoBook",
            "Views",
            "FileExplorer.xaml"));

        Assert.Contains(
            "SelectedItem.DisplayPath, ElementName=listview",
            viewSource);
        Assert.DoesNotContain(
            "SelectedItem.FullPath, ElementName=listview",
            viewSource);
        Assert.Contains("Text=\"{Binding PickerPathLabel}\"", viewSource);
        Assert.Contains(
            "Text=\"{Binding PickerSelectionDisplayPath}\"",
            viewSource);
        Assert.DoesNotContain(
            "Text=\"{Binding PickerSelectionPath}\"",
            viewSource);
    }

    [Fact]
    public void RemoteDecryptionOptions_KeepSaveCopyMode()
    {
        var viewModel = new DecryptionOptionsViewModel(
            new WindowContext(new Dictionary<string, object?>
            {
                ["sourcePath"] = "/Download/book.cbook",
                ["originalExtension"] = ".png",
                ["availableFormats"] = new[] { DecryptionOutputFormat.Original },
                ["defaultFormat"] = DecryptionOutputFormat.Original,
                ["canReplaceSource"] = false
            }),
            new WindowManagerStub());

        viewModel.SelectedTargetMode = EncryptionTargetMode.ReplaceSource;
        viewModel.ButtonOk.Execute(null);

        Assert.False(viewModel.CanReplaceSource);
        Assert.Equal(EncryptionTargetMode.SaveAs, viewModel.Result?.TargetMode);
    }

    private static void AssertConstructorUsesWorkspaceOpener(Type type)
    {
        ConstructorInfo constructor = Assert.Single(type.GetConstructors());
        Type[] parameterTypes = constructor.GetParameters()
            .Select(parameter => parameter.ParameterType)
            .ToArray();

        Assert.Contains(typeof(IWorkspaceFileOpenService), parameterTypes);
        Assert.DoesNotContain(typeof(IDocumentSwitchCoordinator), parameterTypes);
    }

    private sealed class WorkspaceOpener: IWorkspaceFileOpenService
    {
        public WorkspaceFileOpenResult Result { get; set; } = WorkspaceFileOpenResult.Cancel();
        public Task<WorkspaceFileOpenResult>? Pending { get; init; }
        public CancellationToken Token { get; private set; }
        public List<string> Opened { get; } = [];
        public List<string> OpenedWith { get; } = [];

        public Task<WorkspaceFileOpenResult> OpenAsync(string filePath, CancellationToken cancellationToken = default)
        {
            Opened.Add(filePath);
            Token = cancellationToken;
            return Pending ?? Task.FromResult(Result);
        }

        public Task<WorkspaceFileOpenResult> OpenWithAsync(string filePath, CancellationToken cancellationToken = default)
        {
            OpenedWith.Add(filePath);
            Token = cancellationToken;
            return Pending ?? Task.FromResult(WorkspaceFileOpenResult.ExternalSuccess());
        }
    }

    private sealed class RecordingMessages: IMessageService
    {
        public List<string> Errors { get; } = [];
        public Task<Guid> ShowMessage(string title, string message, bool isCanceled = false)
        {
            Errors.Add(message);
            return Task.FromResult(Guid.NewGuid());
        }
        public void CloseDialog(Guid id) { }
        public bool ShowConfirmation(Guid id) => false;
    }

    public class RecordingLauncher: DispatchProxy
    {
        public List<string> Calls { get; } = [];
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Calls.Add(targetMethod!.Name);
            return LaunchResult.Ok(targetMethod.Name, string.Empty);
        }
    }

    private sealed class DeletionProbe(bool confirm): IMessageService, IFileOperationCoordinator
    {
        public Guid DialogId { get; } = Guid.NewGuid();
        public Guid? ConfirmedDialog { get; private set; }
        public string? Warning { get; private set; }
        public bool AllowCancel { get; private set; }
        public bool DeletedBeforeConfirmation { get; private set; }
        public List<string> Deleted { get; } = [];

        public Task<Guid> ShowMessage(string title, string message, bool isCanceled = false)
        {
            Warning = message;
            AllowCancel = isCanceled;
            return Task.FromResult(DialogId);
        }

        public bool ShowConfirmation(Guid id)
        {
            ConfirmedDialog = id;
            return confirm;
        }

        public void CloseDialog(Guid id) { }
        public Task<FileOperationBatchResult> TransferAsync(IEnumerable<string> sourcePaths, string destinationDirectory,
            FileTransferKind operation, CancellationToken cancellationToken = default,
            Func<Task>? synchronizeViewAsync = null) => throw new NotSupportedException();

        public Task<FileOperationBatchResult> DeleteAsync(IEnumerable<string> sourcePaths,
            CancellationToken cancellationToken = default, Func<Task>? synchronizeViewAsync = null,
            Func<FileOperationBatchResult, Task>? synchronizeResultAsync = null,
            Func<IReadOnlyList<string>, CancellationToken, Task>? prepareLocalDeletionAsync = null)
        {
            DeletedBeforeConfirmation |= ConfirmedDialog != DialogId;
            Deleted.AddRange(sourcePaths);
            return Task.FromResult(new FileOperationBatchResult([], Deleted.Count, 0, false, false));
        }
    }

    private sealed class WindowManagerStub: IWindowManager
    {
        public Type? CreatedType { get; private set; }
        public bool CreatedAsSibling { get; private set; }
        public IReadOnlyDictionary<string, object?>? Arguments { get; private set; }
        public int ShowCount { get; private set; }
        public int ShowDialogCount { get; private set; }
        public int CreateCount { get; private set; }
        public Guid CreatedWindowId { get; private set; }
        public List<Guid> ActivatedWindowIds { get; } = [];
        public List<Guid> Closed { get; } = [];
        private readonly HashSet<Guid> openWindowIds = [];

        public Guid CreateWindow<T>(
            IReadOnlyDictionary<string, object?>? args = null)
            where T: System.Windows.Window
        {
            CreatedType = typeof(T);
            Arguments = args;
            CreateCount++;
            CreatedWindowId = Guid.NewGuid();
            openWindowIds.Add(CreatedWindowId);
            return CreatedWindowId;
        }

        public Guid CreateSiblingWindow<T>(
            IReadOnlyDictionary<string, object?>? args = null)
            where T: System.Windows.Window
        {
            CreatedAsSibling = true;
            return CreateWindow<T>(args);
        }

        public TResult? GetResult<TResult>(Guid guid) => default;
        public void ShowWindow(Guid windowId) => ShowCount++;
        public void ShowWindowDialog(Guid windowId) => ShowDialogCount++;
        public void ActivateWindow(Guid windowId) => ActivatedWindowIds.Add(windowId);
        public void CloseWindow(Guid windowId)
        {
            Closed.Add(windowId);
            openWindowIds.Remove(windowId);
        }
        public bool IsWindowOpen(Guid windowId) => openWindowIds.Contains(windowId);
        public WindowHost? FindHostWindow(Guid windowId) => null;
    }

    private static string FindRepositoryFile(params string[] parts)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while(directory is not null)
        {
            string candidate = Path.Combine([directory.FullName, .. parts]);
            if(File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }

        throw new FileNotFoundException(string.Join(Path.DirectorySeparatorChar, parts));
    }
}

using Autofac;

using CryptoBook.DTO;
using CryptoBook.FileTemplates;
using CryptoBook.Infrastructure;
using CryptoBook.Injections;
using CryptoBook.Interfaces;
using CryptoBook.Services;
using CryptoBook.Validation;
using CryptoBook.Views;

using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Input;

using Xunit;

namespace CryptoBook.Tests;

[Collection("Settings UI")]
public sealed class ExplorerFileOperationTests
{
    [WpfFact]
    public Task CutPaste_CancelKeepsSourceAndClipboardThenKeepBothSurvivesFailedRefresh() => RunAsync(async test =>
    {
        var file = test.Write("from", "note.txt", "new");
        string target = test.Write("", "note.txt", "old").FullPath;
        await ExecuteAsync(test.Vm.CopyPathCommand, file);
        Assert.Equal(file.FullPath, test.CopiedText);
        Assert.True(test.Clipboard.GetData().IsEmpty);
        var paste = test.Vm.PasteCommand;
        int changes = 0;
        paste.CanExecuteChanged += (_, _) => changes++;
        Assert.False(paste.CanExecute(null));
        test.Vm.CutCommand.Execute(file);
        Assert.True(changes > 0);
        test.Conflict = FileConflictAction.Cancel;
        await ExecuteAsync(paste);
        Assert.Equal("old", File.ReadAllText(target));
        Assert.Equal("new", File.ReadAllText(file.FullPath));
        Assert.Equal([file.FullPath], test.Clipboard.GetData().SourcePaths);

        test.Conflict = FileConflictAction.KeepBoth;
        await test.TrackAsync(file.FullPath);
        test.View.ViewRefreshRequested += () => throw new IOException("refresh failed");
        await ExecuteAsync(paste);
        Assert.False(File.Exists(file.FullPath));
        Assert.Equal("old", File.ReadAllText(target));
        string copy = Assert.Single(Directory.GetFiles(test.Root.FullPath), path => path != target);
        Assert.Equal("new", File.ReadAllText(copy));
        test.AssertLinks(copy);
        Assert.Contains(test.Root.Children, row => row.FullPath == copy);
        Assert.True(test.Clipboard.GetData().IsEmpty);
        Assert.False(paste.CanExecute(null));
        Assert.Equal(LocalizationManager.Format("Explorer.RefreshAfterOperationFailed",
            Environment.NewLine, "refresh failed"), Assert.Single(test.Notifications));
    });

    [WpfFact]
    public Task Paste_BlockedManifestKeepsCutAndRecoveryAllowsRetry() => RunAsync(async test =>
    {
        var source = test.Write("from", "note.txt", "original");
        string parent = test.Root.FullPath;
        string target = Path.Combine(parent, "note.txt");
        await test.TrackAsync(source.FullPath);
        test.Vm.CutCommand.Execute(source);
        FileStream? locked = null;
        test.OnProgress = value =>
        {
            if(value != 1) return;
            string folder = Assert.Single(Directory.GetDirectories(parent, LocalOperationJournal.Prefix + "*"));
            locked = File.Open(Path.Combine(folder, "journal.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
        };
        try { await ExecuteAsync(test.Vm.PasteCommand); }
        finally { locked?.Dispose(); }
        test.OnProgress = null;
        Assert.False(File.Exists(target));
        Assert.Equal([source.FullPath], test.Clipboard.GetData().SourcePaths);
        Assert.Contains(LocalizationManager.GetString("Explorer.RecoveryRequired"), Assert.Single(test.Notifications));

        test.Confirm = true;
        await ExecuteAsync(test.Vm.RestoreFilesCommand);
        Assert.Equal("original", File.ReadAllText(source.FullPath));
        test.AssertLinks(source.FullPath);
        await ExecuteAsync(test.Vm.PasteCommand);
        Assert.True(test.Clipboard.GetData().IsEmpty);
        Assert.Equal("original", File.ReadAllText(target));
        test.AssertLinks(target);
    });

    [WpfFact]
    public Task Paste_CleanupFailureKeepsCommittedMoveAndRestoringOnlyCleansUp() => RunAsync(async test =>
    {
        var source = test.Write("from", "note.txt", "new");
        string target = test.Write("", "note.txt", "old").FullPath;
        await test.TrackAsync(source.FullPath);
        test.Vm.CutCommand.Execute(source);
        test.Conflict = FileConflictAction.Replace;
        string parent = test.Root.FullPath;
        FileStream? locked = null;
        test.OnProgress = value =>
        {
            if(value != 1) return;
            string folder = Assert.Single(Directory.GetDirectories(parent, LocalOperationJournal.Prefix + "*"));
            string backup = Assert.Single(Directory.GetFiles(folder), path => Path.GetExtension(path) == "");
            locked = File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.Read);
        };
        try { await ExecuteAsync(test.Vm.PasteCommand); }
        finally { locked?.Dispose(); }

        Assert.True(test.Clipboard.GetData().IsEmpty);
        Assert.False(File.Exists(source.FullPath));
        Assert.Equal("new", File.ReadAllText(target));
        test.AssertLinks(target);
        Assert.Contains(LocalizationManager.Format("Explorer.CleanupPending", parent), Assert.Single(test.Notifications));
        test.Confirm = true;
        await ExecuteAsync(test.Vm.RestoreFilesCommand);
        Assert.False(test.Vm.RestoreFilesCommand.CanExecute(null));
        Assert.Equal("new", File.ReadAllText(target));
        test.AssertLinks(target);
    });

    [WpfFact]
    public Task Paste_DoesNotClearANewerCopyFromAnotherWindow() => RunAsync(async test =>
    {
        using var scope = test.OpenScope();
        var other = scope.Resolve<IFileExplorerViewModel>();
        try
        {
            Assert.NotSame(test.Scope.Resolve<ExplorerFileOperationService>(), scope.Resolve<ExplorerFileOperationService>());
            Assert.NotSame(test.Scope.Resolve<ExplorerItemEditService>(), scope.Resolve<ExplorerItemEditService>());
            Assert.Same(test.Scope.Resolve<IFileOperationCoordinator>(), scope.Resolve<IFileOperationCoordinator>());
            var original = test.Write("from", "first.txt");
            var newer = test.Write("from", "second.txt");
            test.Vm.CutCommand.Execute(original);
            test.View.ViewRefreshRequested += () =>
            {
                other.CopyCommand.Execute(newer);
                return Task.CompletedTask;
            };
            await ExecuteAsync(test.Vm.PasteCommand);
            Assert.False(File.Exists(original.FullPath));
            Assert.True(File.Exists(Path.Combine(test.Root.FullPath, "first.txt")));
            Assert.Equal(ClipboardOperationKind.Copy, test.Clipboard.GetData().Operation);
            Assert.Equal([newer.FullPath], test.Clipboard.GetData().SourcePaths);
            test.Vm.Closed.Execute(null);
            Assert.False(test.Vm.PasteCommand.CanExecute(null));
            Assert.True(other.CopyCommand.CanExecute(newer));
            Assert.Empty(test.Notifications);
        }
        finally { other.Closed.Execute(null); }
    });

    [WpfFact]
    public Task DropAndMove_RejectDescendantsAndRespectTheFolderPicker() => RunAsync(async test =>
    {
        var source = test.Write("source", "document.txt");
        string folder = Path.GetDirectoryName(source.FullPath)!;
        string child = Directory.CreateDirectory(Path.Combine(folder, "child")).FullName;
        var drop = Assert.IsAssignableFrom<IAsyncCommand>(test.Vm.DropCommand);
        foreach(string target in new[] { folder, child })
        {
            var request = new FileDropRequest([folder], target, FileTransferKind.Move);
            Assert.False(drop.CanExecute(request));
            await drop.ExecuteAsync(request);
        }
        Assert.Equal(0, test.ProgressCount);
        await ExecuteAsync(test.Vm.MoveCommand, source);
        Assert.True(File.Exists(source.FullPath));
        Assert.Equal(0, test.ProgressCount);
        test.Destination = test.Root.FullPath;
        await ExecuteAsync(test.Vm.MoveCommand, source);
        Assert.False(File.Exists(source.FullPath));
        Assert.Contains(test.Root.Children, row => row.FullPath == Path.Combine(test.Root.FullPath, "document.txt"));
        Assert.Equal(1, test.ProgressCount);
        Assert.Empty(test.Notifications);
    });

    [WpfFact]
    public Task ClosingDuringFolderChoice_CancelsWithoutStartingAMove() => RunAsync(async test =>
    {
        var source = test.Write("", "source.txt");
        test.Destination = Directory.CreateDirectory(Path.Combine(test.Root.FullPath, "target")).FullName;
        test.FolderChoice = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var move = Assert.IsAssignableFrom<IAsyncCommand>(test.Vm.MoveCommand);
        Task running = move.ExecuteAsync(source);
        Assert.True(move.IsRunning);
        Assert.False(move.CanExecute(source));
        test.Vm.Closed.Execute(null);
        Assert.True(test.PickerToken.IsCancellationRequested);
        test.FolderChoice.SetResult(test.Destination);
        await running;
        Assert.False(move.CanExecute(source));
        Assert.True(File.Exists(source.FullPath));
        Assert.Empty(Directory.GetFiles(test.Destination));
        Assert.Equal(0, test.ProgressCount);
        Assert.Empty(test.Notifications);
    });

    [WpfFact]
    public Task Creation_RejectsInvalidAndOccupiedNamesAndAddsOnlyOneDirectory() => RunAsync(async test =>
    {
        test.Vm.CreateFileCommand.Execute(null);
        Assert.Equal(typeof(NewFileDialog), Assert.Single(test.Windows));
        foreach(string? name in new[] { null, " ", "CON.txt", "bad|name", "folder", "folder" })
        {
            test.DirectoryName = name;
            await ExecuteAsync(test.Vm.CreateDirectoryCommand);
        }
        Assert.Equal(4, test.Notifications.Count);
        Assert.Equal(LocalizationManager.Format("Explorer.ItemAlreadyExists", "folder"), test.Notifications[^1]);
        string path = Assert.Single(Directory.GetDirectories(test.Root.FullPath));
        Assert.Equal("folder", Path.GetFileName(path));
        Assert.Equal(path, Assert.Single(test.Root.DirectoryChildren).FullPath);
    });

    [WpfFact]
    public Task Close_DiscardsUncommittedRenameAndReleasesTheRowForOtherWindows() => RunAsync(async test =>
    {
        var item = test.Write("", "pending.txt");
        using var scope = test.OpenScope();
        var other = scope.Resolve<IFileExplorerViewModel>();
        try
        {
            await ExecuteAsync(test.Vm.RenameClickCommand, item);
            item.Name = "unsaved";
            Assert.False(other.RenameClickCommand.CanExecute(item));
            test.Vm.Closed.Execute(null);
            Assert.False(item.IsEditing);
            Assert.Equal("pending", item.Name);
            Assert.True(other.RenameClickCommand.CanExecute(item));
            Assert.True(File.Exists(item.FullPath));
            Assert.Empty(test.Notifications);
        }
        finally { other.Closed.Execute(null); }
    });

    [WpfFact]
    public Task InlineRename_CancelConflictAndSuccessKeepTheCorrectFileAndLinks() => RunAsync(async test =>
    {
        var item = test.Write("", "one.txt", "one");
        string original = item.FullPath;
        string occupied = test.Write("", "two.txt", "two").FullPath;
        await test.TrackAsync(original);
        await ExecuteAsync(test.Vm.RenameClickCommand, item);
        item.Name = "cancel";
        test.Confirm = false;
        await ExecuteAsync(test.Vm.CancelRenameCommand, item);
        Assert.True(item.IsEditing);
        test.Confirm = true;
        await ExecuteAsync(test.Vm.CancelRenameCommand, item);
        Assert.False(item.IsEditing);
        Assert.Equal("one", item.Name);

        await ExecuteAsync(test.Vm.RenameClickCommand, item);
        item.Name = "two";
        await ExecuteAsync(test.Vm.RenameCommand, item);
        Assert.Single(test.Notifications);
        Assert.Equal("one", item.Name);
        Assert.Equal("one", File.ReadAllText(original));
        Assert.Equal("two", File.ReadAllText(occupied));
        test.AssertLinks(original);

        await ExecuteAsync(test.Vm.RenameClickCommand, item);
        item.Name = "renamed";
        await ExecuteAsync(test.Vm.RenameCommand, item);
        Assert.False(item.IsEditing);
        Assert.Equal(".txt", item.Extension);
        string renamed = Path.Combine(test.Root.FullPath, "renamed.txt");
        Assert.Equal(renamed, item.FullPath);
        Assert.Equal(renamed, item.DisplayPath);
        Assert.False(File.Exists(original));
        Assert.Equal("one", File.ReadAllText(renamed));
        test.AssertLinks(renamed);
        Assert.Single(test.Notifications);
    });

    [WpfFact]
    public Task InlineRename_LockedPinsDoNotPreventUpdatingTheSessionAndRecentList() => RunAsync(async test =>
    {
        var item = test.Write("", "old.txt");
        string original = item.FullPath;
        await test.TrackAsync(original);
        using var locked = File.Open(test.PinnedPath, FileMode.Open, FileAccess.Read, FileShare.None);
        await ExecuteAsync(test.Vm.RenameClickCommand, item);
        item.Name = "new.md";
        await ExecuteAsync(test.Vm.RenameCommand, item);

        string target = Path.Combine(test.Root.FullPath, "new.md");
        Assert.False(File.Exists(original));
        Assert.Equal("test", File.ReadAllText(target));
        Assert.Equal(target, item.FullPath);
        Assert.Equal(".md", item.Extension);
        Assert.False(item.IsEditing);
        Assert.Equal(target, test.Scope.Resolve<IDocumentSession>().FilePath);
        Assert.Equal(original, Assert.Single(test.Scope.Resolve<IPinnedDocumentService>().Items).Path);
        Assert.Equal(target, Assert.Single(test.Scope.Resolve<IRecentDocumentService>().Items).Path);
        Assert.Equal(LocalizationManager.GetString("DocumentLinks.RenameSyncFailed"), Assert.Single(test.Notifications));
    });

    [WpfFact]
    public Task Restore_DeclineThenRetryAfterConflictUpdatesJournalViewAndLinks() => RunAsync(async test =>
    {
        string source = test.Write("", "source.txt", "original").FullPath;
        string saved;
        using(var journal = LocalOperationJournal.Create(test.Root.FullPath))
        {
            saved = journal.Allocate(source);
            journal.Move(source, saved);
        }
        await test.TrackAsync(saved);
        var restore = test.Vm.RestoreFilesCommand;
        Assert.False(restore.CanExecute(null));
        await ExecuteAsync(test.Vm.RefreshCommand);
        test.Confirm = false;
        await ExecuteAsync(restore);
        Assert.False(File.Exists(source));
        Assert.Empty(test.Notifications);

        test.Confirm = true;
        File.WriteAllText(source, "external");
        await ExecuteAsync(restore);
        Assert.Equal("external", File.ReadAllText(source));
        Assert.Equal("original", File.ReadAllText(saved));
        Assert.Contains(LocalizationManager.GetString("Explorer.RecoveryRequired"), Assert.Single(test.Notifications));
        test.AssertLinks(saved);
        File.Delete(source);

        await ExecuteAsync(restore);
        Assert.False(restore.CanExecute(null));
        Assert.False(File.Exists(saved));
        Assert.Equal("original", File.ReadAllText(source));
        Assert.Equal(source, Assert.Single(test.Root.Children).FullPath);
        test.AssertLinks(source);
        Assert.Equal(LocalizationManager.GetString("Explorer.RestoreFilesDone"), test.Notifications[^1]);
        Assert.Equal(3, test.Confirmations.Count);
    });

    [WpfFact]
    public Task Restore_UnknownLogIsReportedAndPreserved() => RunAsync(async test =>
    {
        string folder = Directory.CreateDirectory(Path.Combine(test.Root.FullPath,
            LocalOperationJournal.Prefix + Guid.NewGuid().ToString("N"))).FullName;
        string manifest = Path.Combine(folder, "journal.json"), backup = Path.Combine(folder, "backup");
        File.WriteAllText(manifest, "CBJ99\n");
        File.WriteAllText(backup, "original");
        test.Confirm = true;
        await ExecuteAsync(test.Vm.RefreshCommand);
        await ExecuteAsync(test.Vm.RestoreFilesCommand);
        string message = Assert.Single(test.Notifications);
        Assert.Contains(LocalizationManager.GetString("Explorer.InvalidJournal"), message);
        Assert.Contains(folder, message);
        Assert.Equal("CBJ99\n", File.ReadAllText(manifest));
        Assert.Equal("original", File.ReadAllText(backup));
    });

    [WpfFact]
    public Task Restore_PreservesLinksAlreadyPointingToTheOriginalName() => RunAsync(async test =>
    {
        string source = test.Write("", "tracked.txt").FullPath;
        await test.TrackAsync(source);
        using(var journal = LocalOperationJournal.Create(test.Root.FullPath))
            journal.Move(source, journal.Allocate(source));
        await ExecuteAsync(test.Vm.RefreshCommand);
        test.Confirm = true;
        await ExecuteAsync(test.Vm.RestoreFilesCommand);
        Assert.True(File.Exists(source));
        test.AssertLinks(source);
    });

    [WpfFact]
    public Task UnknownRecycleCapacity_DecliningPermanentDeletionLeavesTheSource() => RunAsync(async test =>
    {
        var file = test.Write("", "keep.txt");
        test.Confirm = false;
        await ExecuteAsync(test.Vm.DeleteCommand, file);
        Assert.Equal(LocalizationManager.GetString("Explorer.PermanentDeleteTitle"), Assert.Single(test.Confirmations));
        Assert.True(File.Exists(file.FullPath));
        Assert.Empty(test.Notifications);
    });

    private static Task ExecuteAsync(ICommand command, object? parameter = null)
    {
        Assert.True(command.CanExecute(parameter));
        return Assert.IsAssignableFrom<IAsyncCommand>(command).ExecuteAsync(parameter);
    }

    private static Task RunAsync(Func<Fixture, Task> test) => WpfTestApplication.RunAsync(async app =>
    {
        MemorySettingsProvider.Install();
        using var directory = new ArchiveTestDirectory();
        using var fixture = new Fixture(app, directory.Path);
        await test(fixture);
    });

    private sealed class Fixture : IDisposable, IFolderPickerService, IFileConflictResolver, ITextClipboardService,
        IMessageService, IProgressDialogService, IProgressReporter, IRecycleBinService
    {
        private readonly IContainer container;
        public ILifetimeScope Scope { get; }
        public ExplorerViewSynchronizationService View => Scope.Resolve<ExplorerViewSynchronizationService>();
        public IFileExplorerViewModel Vm { get; }
        public IDriveItem Root { get; }
        public IFileClipboardService Clipboard => Scope.Resolve<IFileClipboardService>();
        public FileConflictAction Conflict { get; set; }
        public int ProgressCount { get; private set; }
        public List<string> Notifications { get; } = [];
        public List<string> Confirmations { get; } = [];
        public List<Type> Windows { get; } = [];
        public bool Confirm { get; set; }
        public string? DirectoryName { get; set; }
        public string? Destination { get; set; }
        public TaskCompletionSource<string?>? FolderChoice { get; set; }
        public CancellationToken PickerToken { get; private set; }
        public string? CopiedText { get; private set; }
        public string PinnedPath { get; }

        public Fixture(Application app, string path)
        {
            PinnedPath = Path.Combine(path, "pinned.json");
            var roots = new ObservableCollection<IDriveItem>();
            var drives = DispatchProxy.Create<IDriveManagerService, FileExplorerProgressTests.PassiveProxy>();
            var readOnly = new ReadOnlyObservableCollection<IDriveItem>(roots);
            ((FileExplorerProgressTests.PassiveProxy)drives).Handler = (method, _) =>
                method.Name == "get_WritableDrives" ? readOnly : null;
            var windows = DispatchProxy.Create<IWindowManager, FileExplorerProgressTests.PassiveProxy>();
            ((FileExplorerProgressTests.PassiveProxy)windows).Handler = (method, _) =>
            {
                if(method.Name == nameof(IWindowManager.CreateWindow))
                    Windows.Add(method.GetGenericArguments()[0]);
                return method.Name == nameof(IWindowManager.GetResult) ? DirectoryName : null;
            };

            container = new Startup().ConfigureServices(app, builder =>
            {
                builder.RegisterInstance(drives);
                builder.RegisterInstance(windows);
                builder.RegisterInstance(DispatchProxy.Create<IDirectoryMonitoringService, FileExplorerProgressTests.PassiveProxy>());
                builder.RegisterInstance<IPinnedDocumentStore>(new JsonPinnedDocumentStore(PinnedPath));
                builder.RegisterInstance<IRecentDocumentStore>(new JsonRecentDocumentStore(Path.Combine(path, "recent.json")));
                builder.RegisterInstance(this).As<IFolderPickerService>().As<IFileConflictResolver>().As<ITextClipboardService>()
                    .As<IMessageService>().As<IProgressDialogService>().As<IRecycleBinService>().ExternallyOwned();
            });
            Scope = OpenScope();
            Root = Scope.Resolve<IDriveItem>();
            Root.RootDirectory = Root.FullPath = Directory.CreateDirectory(Path.Combine(path, "files")).FullName;
            Root.IsLoaded = true;
            roots.Add(Root);
            Vm = Scope.Resolve<IFileExplorerViewModel>();
            Scope.Resolve<IExplorerNavigationHost>().ShowDirectory(Root, Root.FullPath, Root.FullPath, null);
        }

        public ILifetimeScope OpenScope() => container.BeginLifetimeScope(builder =>
            builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>())));

        public IFileItem Write(string folder, string name, string content = "test")
        {
            string parent = Directory.CreateDirectory(Path.Combine(Root.FullPath, folder)).FullName;
            string file = Path.Combine(parent, name);
            File.WriteAllText(file, content);
            var factory = Scope.Resolve<ISystemItemCreateService>();
            return factory.CreateFile(file, folder.Length == 0 ? Root : factory.CreateDirectory(parent, Root));
        }

        public async Task TrackAsync(string path)
        {
            Scope.Resolve<IDocumentSession>().Open(path, new PlainTextTemplate());
            await Scope.Resolve<IPinnedDocumentService>().PinAsync(path);
            await Scope.Resolve<IRecentDocumentService>().RecordOpenedAsync(path);
            AssertLinks(path);
        }

        public void AssertLinks(string path)
        {
            Assert.Equal(path, Scope.Resolve<IDocumentSession>().FilePath);
            Assert.Equal(path, Assert.Single(Scope.Resolve<IPinnedDocumentService>().Items).Path);
            Assert.Equal(path, Assert.Single(Scope.Resolve<IRecentDocumentService>().Items).Path);
        }

        public Task<Guid> ShowMessage(string title, string message, bool isCanceled = false)
        {
            if(isCanceled) Confirmations.Add(title);
            else Notifications.Add(message);
            return Task.FromResult(Guid.NewGuid());
        }

        public bool ShowConfirmation(Guid id) => Confirm;
        public void CloseDialog(Guid id) { }

        public Task<string?> PickFolderAsync(string? initialDirectory, CancellationToken ct)
        {
            PickerToken = ct;
            return FolderChoice?.Task ?? Task.FromResult(Destination);
        }

        public Task<FileConflictDecision> ResolveAsync(string sourcePath, string destinationPath, bool isDirectory,
            CancellationToken cancellationToken) => Task.FromResult(new FileConflictDecision(Conflict));

        public Task<T> RunAsync<T>(string operationName, Func<IProgressReporter, CancellationToken, Task<T>> operation)
        {
            ProgressCount++;
            return operation(this, CancellationToken.None);
        }

        public Action<double?>? OnProgress { get; set; }
        public void Report(double? value, string? currentInfo = null) => OnProgress?.Invoke(value);

        public Task<RecycleBinDeletionPlan> PlanDeletionAsync(IReadOnlyList<string> paths,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new RecycleBinDeletionPlan([new(Root.FullPath, 1, null, 0)]));

        public Task<FileOperationResult> RecycleAsync(string path, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Unexpected recycling");

        public bool TrySetText(string text)
        {
            CopiedText = text;
            return true;
        }

        public void Dispose()
        {
            Vm.Closed.Execute(null);
            Scope.Dispose();
            container.Dispose();
        }
    }
}

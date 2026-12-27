using Autofac;

using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Injections;
using CryptoBook.Interfaces;
using CryptoBook.Security;
using CryptoBook.Services;
using CryptoBook.Validation;
using CryptoBook.Views;

using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Input;

using Xunit;

namespace CryptoBook.Tests;

[Collection("Settings UI")]
public sealed class ExplorerFileSecurityTests
{
    [WpfFact]
    public Task ProtectedCopyAndExport_KeepOriginalsAndUseChosenName() => RunAsync(async test =>
    {
        var source = test.Write("report.txt");
        var copy = test.Item("report.cbook");
        await ExecuteAsync(test.Vm.CreateProtectedCopyCommand, source);
        Assert.Empty(test.FolderRequests);
        test.AssertOriginal(source);
        await test.AssertProtectedAsync(copy);

        test.Options = new(EncryptionTargetMode.SaveAs, DecryptionOutputFormat.Original);
        test.Names.Enqueue("CON.txt");
        test.Names.Enqueue("chosen.bin");
        await ExecuteAsync(test.Vm.DecryptCommand, copy);

        Assert.Equal([test.DirectoryPath], test.FolderRequests);
        Assert.Contains(LocalizationManager.GetString("Explorer.FileNameInvalid"), test.Notifications);
        Assert.Empty(test.Confirmations);
        test.AssertOriginal(test.Item("chosen.txt"));
        test.AssertOriginal(source);
        await test.AssertProtectedAsync(copy);
        test.AssertClean();
    });

    [WpfFact]
    public Task Replacement_RefusingEitherConfirmationPreservesContainer() => RunAsync(async test =>
    {
        var source = test.Write("book.txt");
        var copy = test.Item("book.cbook");
        await ExecuteAsync(test.Vm.CreateProtectedCopyCommand, source);
        await test.AssertProtectedAsync(copy);
        test.Options = new(EncryptionTargetMode.ReplaceSource, DecryptionOutputFormat.PlainText);
        test.Answers.Enqueue(false);
        await ExecuteAsync(test.Vm.DecryptCommand, copy);
        Assert.Equal([LocalizationManager.GetString("Explorer.OverwriteTitle")], test.Confirmations);
        test.AssertClean();

        test.Answers.Enqueue(true);
        test.Answers.Enqueue(false);
        await ExecuteAsync(test.Vm.DecryptCommand, copy);
        Assert.Equal(3, test.Confirmations.Count);
        Assert.Equal(LocalizationManager.GetString("DecryptionOptions.PlainTextReplaceTitle"), test.Confirmations[^1]);
        await test.AssertProtectedAsync(copy);
        test.AssertOriginal(source);
        Assert.Equal(2, Directory.GetFiles(test.DirectoryPath).Length);
        test.AssertClean();

        test.Options = new(EncryptionTargetMode.ReplaceSource, DecryptionOutputFormat.Original);
        test.Answers.Enqueue(true);
        await ExecuteAsync(test.Vm.DecryptCommand, copy);
        Assert.False(File.Exists(copy.FullPath));
        test.AssertOriginal(source);
        test.AssertOriginal(test.Item("book (2).txt"));
        test.AssertClean();
    });

    [WpfFact]
    public Task InPlaceFile_DeclineThenEncryptAndSaveDecryptedCopy() => RunAsync(async test =>
    {
        var source = test.Write("data.bin");
        test.Mode = EncryptionTargetMode.ReplaceSource;
        test.Answers.Enqueue(false);
        await ExecuteAsync(test.Vm.EncryptCommand, source);
        Assert.Single(test.Confirmations);
        test.AssertOriginal(source);
        Assert.Equal(0, test.ProgressCount);

        test.Answers.Enqueue(true);
        await ExecuteAsync(test.Vm.EncryptCommand, source);
        await test.AssertProtectedAsync(source);
        test.Mode = EncryptionTargetMode.SaveAs;
        await ExecuteAsync(test.Vm.DecryptCommand, source); // Cancel at the name prompt.
        Assert.Single(Directory.GetFiles(test.DirectoryPath));
        test.AssertClean();

        test.Names.Enqueue("restored");
        await ExecuteAsync(test.Vm.DecryptCommand, source);
        test.AssertOriginal(test.Item("restored.bin"));
        await test.AssertProtectedAsync(source);
        test.AssertClean();
    });

    [WpfFact]
    public Task InPlaceFile_SaveCopyCannotOverwriteSourceWhenExtensionIsRestored() => RunAsync(async test =>
    {
        var source = test.Write("draft.bin");
        test.Mode = EncryptionTargetMode.ReplaceSource;
        test.Answers.Enqueue(true);
        await ExecuteAsync(test.Vm.EncryptCommand, source);
        await test.AssertProtectedAsync(source);
        byte[] encrypted = File.ReadAllBytes(source.FullPath);

        test.Mode = EncryptionTargetMode.SaveAs;
        test.Names.Enqueue("draft.txt");
        test.Names.Enqueue("other");
        await ExecuteAsync(test.Vm.DecryptCommand, source);
        Assert.True(encrypted.AsSpan().SequenceEqual(File.ReadAllBytes(source.FullPath)));
        test.AssertOriginal(test.Item("other.bin"));
        Assert.Single(test.Confirmations);
        test.AssertClean();
    });

    [WpfFact]
    public Task Batch_OnlyReplacesAfterConfirmationAndCanExportToAnotherFolder() => RunAsync(async test =>
    {
        FileItem[] items = [test.Write("first.txt"), test.Write("second.bin")];
        test.Answers.Enqueue(false);
        await ExecuteAsync(test.Vm.EncryptCommand, items);
        Assert.Equal(0, test.ProgressCount);
        Assert.All(items, test.AssertOriginal);
        test.Answers.Enqueue(true);
        await ExecuteAsync(test.Vm.EncryptCommand, items);
        foreach(var item in items)
            await test.AssertProtectedAsync(item);

        test.Mode = EncryptionTargetMode.SaveAs;
        test.Destination = Directory.CreateDirectory(Path.Combine(test.DirectoryPath, "export")).FullName;
        await ExecuteAsync(test.Vm.DecryptCommand, items);
        foreach(var item in items)
        {
            await test.AssertProtectedAsync(item);
            test.AssertOriginal(test.Item(Path.Combine("export", Path.GetFileName(item.FullPath))));
        }

        test.Mode = EncryptionTargetMode.ReplaceSource;
        test.Answers.Enqueue(false);
        await ExecuteAsync(test.Vm.DecryptCommand, items);
        foreach(var item in items)
            await test.AssertProtectedAsync(item);
        test.Answers.Enqueue(true);
        await ExecuteAsync(test.Vm.DecryptCommand, items);
        Assert.All(items, test.AssertOriginal);
        Assert.Equal(4, test.Confirmations.Count);
        Assert.Single(test.FolderRequests);
        test.AssertClean();
    });

    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LateCancellation_DeletesPreparedContentWithoutOpeningOptions(bool throwOnReturn) => RunAsync(async test =>
    {
        var source = test.Write("original.txt");
        await ExecuteAsync(test.Vm.CreateProtectedCopyCommand, source);
        var copy = test.Item("original.cbook");
        test.AfterPreparation = cancellation =>
        {
            cancellation.Cancel();
            if(throwOnReturn)
                throw new OperationCanceledException(cancellation.Token);
        };
        await ExecuteAsync(test.Vm.DecryptCommand, copy);
        Assert.True(test.PreparedContentObserved);
        Assert.Empty(test.Windows);
        Assert.Empty(test.FolderRequests);
        test.AssertOriginal(source);
        await test.AssertProtectedAsync(copy);
        test.AssertClean();
    });

    [WpfFact]
    public Task Mtp_ReadOnlySourceCanOnlyBeExportedAndKeepsItsProviderPath() => RunAsync(async test =>
    {
        var source = test.Write("local.bin");
        await ExecuteAsync(test.Vm.CreateProtectedCopyCommand, source);
        var bytes = File.ReadAllBytes(test.Item("local.cbook").FullPath);
        var remote = new FileItem
        {
            Location = WpdLocatorCodec.Encode("device", "/Download/report.cbook"),
            Name = "report", Extension = ".cbook", Capabilities = StorageProviderCapabilities.Read
        };
        var key = ("device", "/Download/report.cbook");
        test.Bridge.Entries[key] = new(key.Item2, "report.cbook", false, bytes.Length, null);
        test.Bridge.Content[key] = bytes;

        Assert.False(test.Vm.EncryptCommand.CanExecute(remote));
        Assert.False(test.Vm.CreateProtectedCopyCommand.CanExecute(remote));
        test.Options = new(EncryptionTargetMode.ReplaceSource, DecryptionOutputFormat.Original);
        await ExecuteAsync(test.Vm.DecryptCommand, remote);
        Assert.False(test.ReplacementOffered);
        Assert.Empty(test.Confirmations);
        Assert.Single(test.Bridge.Content);
        test.AssertClean();

        test.Options = new(EncryptionTargetMode.SaveAs, DecryptionOutputFormat.Original);
        test.Names.Enqueue("from-device");
        await ExecuteAsync(test.Vm.DecryptCommand, remote);
        Assert.Equal([WpdLocatorCodec.Encode("device", "/Download").ToString()], test.FolderRequests);
        test.AssertOriginal(test.Item("from-device.bin"));
        Assert.True(bytes.AsSpan().SequenceEqual(test.Bridge.Content[key]));
        test.AssertClean();
    });

    [WpfFact]
    public Task KeyDialog_RequeriesCommandsAndClosedExplorerIgnoresFurtherRequests() => RunAsync(async test =>
    {
        var source = test.Write("key.bin");
        var keys = test.Scope.Resolve<IKeyProvider>();
        keys.Clear();
        var encrypt = test.Vm.EncryptCommand;
        var decrypt = test.Vm.DecryptCommand;
        var copy = test.Vm.CreateProtectedCopyCommand;
        var button = new System.Windows.Controls.Button { Command = copy, CommandParameter = source };
        Assert.False(button.IsEnabled);
        int changes = 0;
        foreach(var command in new[] { encrypt, decrypt, copy })
        {
            command.CanExecuteChanged += (_, _) => changes++;
            Assert.False(command.CanExecute(source));
            await Assert.IsAssignableFrom<IAsyncCommand>(command).ExecuteAsync(source);
        }
        Assert.Empty(test.Windows);
        Assert.Equal(0, test.ProgressCount);

        await Assert.IsAssignableFrom<IAsyncCommand>(test.Vm.EncryptingKeyCommand).ExecuteAsync();
        Assert.Equal([typeof(KeyInputWindow)], test.Windows);
        Assert.True(changes >= 3);
        Assert.True(encrypt.CanExecute(source));
        Assert.True(decrypt.CanExecute(source));
        Assert.True(copy.CanExecute(source));
        Assert.True(button.IsEnabled);
        test.Vm.Closed.Execute(null);
        Assert.False(button.IsEnabled);
        Assert.False(encrypt.CanExecute(source));
        Assert.False(decrypt.CanExecute(source));
        Assert.False(copy.CanExecute(source));
    });

    [WpfFact]
    public Task TwoScopes_ClosingFirstDoesNotDisableSecondOrShareSelection() => RunAsync(async test =>
    {
        using var other = test.OpenScope();
        var second = other.Resolve<IFileExplorerViewModel>();
        try
        {
            Assert.NotSame(test.Scope.Resolve<ExplorerFileSecurityService>(), other.Resolve<ExplorerFileSecurityService>());
            Assert.Same(test.Scope.Resolve<IFileSecurityService>(), other.Resolve<IFileSecurityService>());
            var item = test.Write("second.txt");
            second.SelectedItemsSnapshot = [item];
            Assert.Empty(test.Vm.SelectedItemsSnapshot);
            var copy = second.CreateProtectedCopyCommand;
            int changes = 0;
            copy.CanExecuteChanged += (_, _) => changes++;
            item.Capabilities = StorageProviderCapabilities.Read;
            Assert.True(changes > 0);
            Assert.False(copy.CanExecute(second.SelectedItemsSnapshot));
            item.Capabilities = StorageProviderCapabilities.None;
            test.Vm.Closed.Execute(null);
            Assert.False(test.Vm.CreateProtectedCopyCommand.CanExecute(item));
            Assert.False(test.Vm.EncryptingKeyCommand.CanExecute(null));
            await ExecuteAsync(copy, second.SelectedItemsSnapshot);
            await test.AssertProtectedAsync(test.Item("second.cbook"));
            test.AssertOriginal(item);
        }
        finally { second.Closed.Execute(null); }
    });

    private static Task ExecuteAsync(ICommand command, object selection)
    {
        Assert.True(command.CanExecute(selection));
        return Assert.IsAssignableFrom<IAsyncCommand>(command).ExecuteAsync(selection);
    }

    private static Task RunAsync(Func<Fixture, Task> test) => WpfTestApplication.RunAsync(async app =>
    {
        MemorySettingsProvider.Install();
        using var fixture = new Fixture(app);
        await test(fixture);
        Assert.Empty(fixture.Errors);
    });

    private sealed class Fixture : IDisposable, IFolderPickerService, ITextInputService, IMessageService,
        IProgressDialogService, IProgressReporter
    {
        private readonly IContainer container;
        private readonly byte[] content = System.Security.Cryptography.RandomNumberGenerator.GetBytes(128);
        public string DirectoryPath { get; } = Directory.CreateTempSubdirectory("CryptoBook-security-").FullName;
        private string TemporaryRoot => Path.Combine(DirectoryPath, "temporary");
        public string? Destination { get; set; }
        public EncryptionTargetMode Mode { get; set; } = EncryptionTargetMode.Cancels;
        public DecryptionOptions? Options { get; set; }
        public bool? ReplacementOffered { get; private set; }
        public List<Type> Windows { get; } = [];
        public List<string?> FolderRequests { get; } = [];
        public Queue<string> Names { get; } = new();
        public Queue<bool> Answers { get; } = new();
        public List<string> Confirmations { get; } = [];
        public List<string> Notifications { get; } = [];
        public List<string> Errors { get; } = [];
        public int ProgressCount { get; private set; }
        public Action<CancellationTokenSource>? AfterPreparation { get; set; }
        public bool PreparedContentObserved { get; private set; }
        public WpdStorageProviderTests.BridgeStub Bridge { get; } = new();
        public ILifetimeScope Scope { get; }
        public IFileExplorerViewModel Vm { get; }

        public Fixture(Application app)
        {
            Destination = DirectoryPath;
            Directory.CreateDirectory(TemporaryRoot);
            var windows = DispatchProxy.Create<IWindowManager, FileExplorerProgressTests.PassiveProxy>();
            ((FileExplorerProgressTests.PassiveProxy)windows).Handler = HandleWindow;
            var local = DispatchProxy.Create<ILocalFileSystemFacade, FileExplorerProgressTests.PassiveProxy>();
            var realFiles = new LocalFileSystemFacade();
            ((FileExplorerProgressTests.PassiveProxy)local).Handler = (method, args) =>
                method.Name == nameof(ILocalFileSystemFacade.TemporaryPath) ? TemporaryRoot : method.Invoke(realFiles, args);
            container = new Startup().ConfigureServices(app, builder =>
            {
                builder.RegisterInstance(windows);
                builder.RegisterInstance(local);
                builder.RegisterInstance<IStorageFacade>(new StorageFacade([new LocalStorageProvider(), new WpdStorageProvider(Bridge)]));
                builder.RegisterInstance(this).As<IFolderPickerService>().As<ITextInputService>().As<IMessageService>()
                    .As<IProgressDialogService>().ExternallyOwned();
                builder.Register(context => new DecryptionExportService(context.Resolve<ISecureFileProcessor>(),
                    context.Resolve<ISecureFileValidator>(), context.Resolve<IDecryptedDocumentConversionService>(),
                    TemporaryRoot, context.Resolve<IStorageFacade>())).As<IDecryptionExportService>().SingleInstance();
            });
            SetTestKey();
            Scope = OpenScope();
            Vm = Scope.Resolve<IFileExplorerViewModel>();
        }

        public ILifetimeScope OpenScope() => container.BeginLifetimeScope(builder =>
            builder.RegisterInstance<IWindowContext>(new WindowContext(new Dictionary<string, object?>())));

        public FileItem Item(string name) => new()
        {
            FullPath = Path.Combine(DirectoryPath, name),
            Name = Path.GetFileNameWithoutExtension(name), Extension = Path.GetExtension(name)
        };

        public FileItem Write(string name)
        {
            var item = Item(name);
            File.WriteAllBytes(item.FullPath, content);
            return item;
        }

        public void AssertOriginal(FileItem item) => Assert.True(content.AsSpan().SequenceEqual(File.ReadAllBytes(item.FullPath)));

        private void SetTestKey() => container.Resolve<IKeyProvider>().SetKey("Test!7x-" + Guid.NewGuid().ToString("N"));

        public async Task AssertProtectedAsync(FileItem item) =>
            Assert.True(await container.Resolve<ISecureFileValidator>().HasCryptoBookHeaderAsync(item.FullPath));

        public void AssertClean() => Assert.Empty(Directory.EnumerateFileSystemEntries(TemporaryRoot));

        private object? HandleWindow(MethodInfo method, object?[]? args)
        {
            if(method.Name == nameof(IWindowManager.CreateWindow))
            {
                var window = method.GetGenericArguments()[0];
                Windows.Add(window);
                if(window == typeof(KeyInputWindow))
                    SetTestKey();
                if(window == typeof(DecryptionOptionsWindow))
                    ReplacementOffered = (bool)((IReadOnlyDictionary<string, object?>)args![0]!)["canReplaceSource"]!;
                return Guid.NewGuid();
            }
            if(method.Name == nameof(IWindowManager.GetResult))
                return method.ReturnType == typeof(EncryptionTargetMode) ? Mode : Options;
            return null;
        }

        public Task<string?> PickFolderAsync(string? initialDirectory, CancellationToken ct)
        {
            FolderRequests.Add(initialDirectory);
            return Task.FromResult(Destination);
        }

        public string? Request(string title, string prompt, string initialValue, string acceptButtonText) =>
            Names.TryDequeue(out string? name) ? name : null;

        public Task<Guid> ShowMessage(string title, string message, bool isCanceled = false)
        {
            if(isCanceled)
                Confirmations.Add(title);
            else if(title == LocalizationManager.GetString("Explorer.DecryptionError") ||
                    title == LocalizationManager.GetString("Explorer.EncryptionError") ||
                    title == LocalizationManager.GetString("Explorer.RefreshError"))
                Errors.Add(title);
            else
                Notifications.Add(message);
            return Task.FromResult(Guid.NewGuid());
        }

        public bool ShowConfirmation(Guid id) => Answers.Dequeue();
        public void CloseDialog(Guid id) { }
        public void Report(double? value, string? currentInfo = null) { }

        public async Task<T> RunAsync<T>(string operationName, Func<IProgressReporter, CancellationToken, Task<T>> operation)
        {
            ProgressCount++;
            using var cancellation = new CancellationTokenSource();
            var result = await operation(this, cancellation.Token);
            if(result is PreparedDecryption prepared)
            {
                PreparedContentObserved = File.Exists(prepared.ContentPath);
                AfterPreparation?.Invoke(cancellation);
            }
            return result;
        }

        public void Dispose()
        {
            Vm.Closed.Execute(null);
            Scope.Dispose();
            container.Dispose();
            Directory.Delete(DirectoryPath, recursive: true);
        }
    }
}

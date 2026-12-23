using Autofac;

using CryptoBook.Behaviors;
using CryptoBook.DTO;
using CryptoBook.Injections;
using CryptoBook.Interfaces;
using CryptoBook.Security;

using Microsoft.Xaml.Behaviors;

using System.Reflection;
using System.Windows.Controls;
using System.Windows.Data;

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
            vm.CopyCommand.Execute(selected);
            Assert.Equal([folder.FullPath], clipboard.GetData().SourcePaths);
            Assert.Equal((0, 0), (calls.Keys, calls.Parents));

            folder.Parent = null;
            Assert.False(vm.MoveCommand.CanExecute(selected));
            folder.Capabilities = StorageProviderCapabilities.Delete;
            Assert.False(vm.CopyCommand.CanExecute(selected));
            Assert.True(vm.DeleteCommand.CanExecute(selected));
            Assert.False(vm.CreateArchiveCommand.CanExecute(null));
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

    public class CountingStorage: DispatchProxy
    {
        public IStorageFacade Inner { get; set; } = null!;
        public int Keys, Parents;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if(targetMethod!.Name == nameof(IStorageFacade.GetComparisonKey)) Keys++;
            if(targetMethod.Name == nameof(IStorageFacade.GetParent)) Parents++;
            return targetMethod.Invoke(Inner, BindingFlags.DoNotWrapExceptions, null, args, null);
        }
    }
}

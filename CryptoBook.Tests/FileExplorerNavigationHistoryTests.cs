using CryptoBook.DTO;
using CryptoBook.Interfaces;
using CryptoBook.Models;
using CryptoBook.Services;

using System.IO;

using Xunit;

namespace CryptoBook.Tests
{
    public sealed class FileExplorerNavigationHistoryTests
    {
        private readonly StorageFacade storage = new([new LocalStorageProvider()]);

        [Fact]
        public void ExplorerContract_SeparatesEditableAddressFromReadOnlyCurrentPath()
        {
            var currentPath = typeof(IFileExplorerModel).GetProperty(
                nameof(IFileExplorerModel.CurrentPath));
            var addressText = typeof(IFileExplorerModel).GetProperty(
                nameof(IFileExplorerModel.AddressText));

            Assert.NotNull(currentPath);
            Assert.False(currentPath!.CanWrite);
            Assert.NotNull(addressText);
            Assert.True(addressText!.CanWrite);
        }

        [Fact]
        public void Commit_StoresNormalizedPathsAndMovesBetweenStacks()
        {
            var history = new FileExplorerNavigationHistory(storage);
            string first = Path.GetFullPath(@"C:\Work");
            string second = Path.GetFullPath(@"C:\Work\Documents");

            history.Commit(null, first, FileExplorerNavigationMode.Restore);
            history.Commit(first + Path.DirectorySeparatorChar, second, FileExplorerNavigationMode.Standard);

            Assert.Equal([first], history.BackPaths);
            Assert.Empty(history.ForwardPaths);

            history.Commit(second, first + Path.DirectorySeparatorChar, FileExplorerNavigationMode.Back);

            Assert.Empty(history.BackPaths);
            Assert.Equal([second], history.ForwardPaths);

            history.Commit(first, second, FileExplorerNavigationMode.Forward);

            Assert.Equal([first], history.BackPaths);
            Assert.Empty(history.ForwardPaths);
        }

        [Fact]
        public void Commit_UsesProviderIdentityAndKeepsOriginalLocators()
        {
            var devices = new StorageFacade([new LocalStorageProvider(),
                new AndroidStorageProvider(new AndroidStorageProviderTests.BridgeStub()),
                new WpdStorageProvider(new WpdStorageProviderTests.BridgeStub())]);
            var history = new FileExplorerNavigationHistory(devices);
            string first = AndroidLocatorCodec.Encode("phone", "/storage/emulated/0/@").ToString();
            string second = AndroidLocatorCodec.Encode("phone", "/storage/emulated/0/Z").ToString();
            string mtp = WpdLocatorCodec.Encode("phone", "/Documents").ToString();
            string alias = WpdLocatorCodec.Encode("PHONE", "/documents").ToString();
            history.Commit(first, second, FileExplorerNavigationMode.Standard);
            history.Commit(second, mtp, FileExplorerNavigationMode.Standard);
            history.Commit(mtp, alias, FileExplorerNavigationMode.Standard);
            Assert.Equal([first, second], history.BackPaths);
            history.Commit(mtp, second, FileExplorerNavigationMode.Back);
            Assert.Equal(mtp, history.ForwardPath);
            history.Commit(second, alias, FileExplorerNavigationMode.Forward);
            Assert.False(history.CanGoForward);
            Assert.Equal([first, second], history.BackPaths);
        }

        [Fact]
        public void RemovingClosedSessions_SkipsFallbackAndKeepsUnrelatedHistory()
        {
            var history = new FileExplorerNavigationHistory(storage);
            var sessions = new ClosedArchiveSessions(new HashSet<string> { "outer", "inner" }, @"C:\Work");
            history.Commit(@"C:\First", @"C:\Work", FileExplorerNavigationMode.Standard);
            history.Commit(@"C:\Work", "archive://outer/", FileExplorerNavigationMode.Standard);
            history.Commit("archive://outer/", @"C:\Work", FileExplorerNavigationMode.Standard);
            history.Commit(@"C:\Work", "archive://inner/docs", FileExplorerNavigationMode.Standard);
            history.Commit("archive://inner/docs", @"C:\Last", FileExplorerNavigationMode.Standard);
            history.Commit(@"C:\Last", "archive://inner/docs", FileExplorerNavigationMode.Back);
            history.Commit("archive://inner/docs", @"C:\Work", FileExplorerNavigationMode.Back);

            history.RemoveWhere(sessions.Contains, @"C:\Work");

            Assert.Equal([@"C:\First"], history.BackPaths);
            Assert.Equal([@"C:\Last"], history.ForwardPaths);
        }

        [Fact]
        public void StandardNavigation_AfterBack_ClearsForwardHistory()
        {
            var history = new FileExplorerNavigationHistory(storage);
            string first = Path.GetFullPath(@"C:\One");
            string second = Path.GetFullPath(@"C:\Two");
            string third = Path.GetFullPath(@"C:\Three");

            history.Commit(null, first, FileExplorerNavigationMode.Restore);
            history.Commit(first, second, FileExplorerNavigationMode.Standard);
            history.Commit(second, first, FileExplorerNavigationMode.Back);
            Assert.True(history.CanGoForward);

            history.Commit(first, third, FileExplorerNavigationMode.Standard);

            Assert.False(history.CanGoForward);
            Assert.Equal([first], history.BackPaths);
        }

        [Fact]
        public void StandardNavigation_ToSameNormalizedPath_DoesNotCreateEntry()
        {
            var history = new FileExplorerNavigationHistory(storage);
            string path = Path.GetFullPath(@"C:\Work");

            history.Commit(null, path, FileExplorerNavigationMode.Restore);
            history.Commit(
                path + Path.DirectorySeparatorChar,
                Path.Combine(path, "."),
                FileExplorerNavigationMode.Standard);

            Assert.False(history.CanGoBack);
            Assert.False(history.CanGoForward);
        }

        [Fact]
        public void StandardNavigation_ToCurrentPath_PreservesForwardHistory()
        {
            var history = new FileExplorerNavigationHistory(storage);
            string first = Path.GetFullPath(@"C:\One");
            string second = Path.GetFullPath(@"C:\Two");

            history.Commit(null, first, FileExplorerNavigationMode.Restore);
            history.Commit(first, second, FileExplorerNavigationMode.Standard);
            history.Commit(second, first, FileExplorerNavigationMode.Back);

            history.Commit(first, first + Path.DirectorySeparatorChar, FileExplorerNavigationMode.Standard);

            Assert.True(history.CanGoForward);
            Assert.Equal(second, history.ForwardPath);
        }
    }
}

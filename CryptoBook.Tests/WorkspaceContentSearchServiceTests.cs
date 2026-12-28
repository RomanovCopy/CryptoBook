using CryptoBook.DTO;
using CryptoBook.FileTemplates;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Security;
using CryptoBook.Services;
using CryptoBook.ViewModels;

using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows.Threading;

using Xunit;

namespace CryptoBook.Tests
{
    public sealed partial class WorkspaceContentSearchServiceTests: IDisposable
    {
        private readonly string testDirectory = Path.Combine(
            Path.GetTempPath(),
            "CryptoBook.ContentSearchTests",
            Guid.NewGuid().ToString("N"));
        private readonly string indexDirectory = Path.Combine(
            Path.GetTempPath(),
            "CryptoBook.ContentSearchIndexes",
            Guid.NewGuid().ToString("N"));
        private WorkspaceSearchIndex? serviceIndex;

        public WorkspaceContentSearchServiceTests()
        {
            Directory.CreateDirectory(testDirectory);
        }

        [Fact]
        public async Task SearchAsync_FindsTextRecursivelyAndBuildsSnippet()
        {
            string nested = Directory.CreateDirectory(
                Path.Combine(testDirectory, "Nested")).FullName;
            await File.WriteAllTextAsync(
                Path.Combine(nested, "notes.txt"),
                "Before\nSecret phrase\tafter and SECRET PHRASE again.");
            await File.WriteAllTextAsync(
                Path.Combine(testDirectory, "unrelated.txt"),
                "Nothing to find here.");
            WorkspaceContentSearchService service = CreateService(
                new NeverEncryptedValidator(),
                new ProcessorStub(),
                new KeyRequestStub(allowed: false));

            WorkspaceContentSearchOutcome outcome =
                await service.SearchAsync("secret phrase");

            WorkspaceContentSearchResult result =
                Assert.Single(outcome.Results);
            Assert.Equal("notes.txt", result.Name);
            Assert.Equal(
                Path.Combine("Nested", "notes.txt"),
                result.RelativePath);
            Assert.Equal(2, result.MatchCount);
            Assert.Contains("Secret phrase after", result.Snippet);
            Assert.False(result.IsEncrypted);
        }

        [Theory]
        [InlineData("ж")]
        [InlineData("жя")]
        [InlineData("🙂ж")]
        [InlineData("needle")]
        public async Task SearchAsync_CombinesBestPlainAndEncryptedMatchesWithinOneLimit(string query)
        {
            const string text = "🙂ЖЯ\nneedle\t🙂жя NEEDLE";
            foreach(string folder in new[] { "A", "B", "C" })
            {
                string directory = Directory.CreateDirectory(Path.Combine(testDirectory, folder)).FullName;
                await File.WriteAllTextAsync(Path.Combine(directory, "same.txt"), text);
            }
            await File.WriteAllTextAsync(Path.Combine(testDirectory, "z.txt"), text);
            string encrypted = Path.Combine(testDirectory, "first.cbook");
            await File.WriteAllBytesAsync(encrypted, [1]);
            var processor = new ProcessorStub(new Dictionary<string, string> { [encrypted] = text });
            var key = new KeyRequestStub(allowed: true);
            using var index = new WorkspaceSearchIndex(
                new ContainerValidator(), [new PlainTextDocumentTextExtractor()],
                new WorkspaceContentSearchOptions { MaxResults = 3, IndexDirectory = indexDirectory });
            var service = new WorkspaceContentSearchService(new WorkspaceStub(testDirectory), index, processor, key);

            for(int run = 1; run <= 2; run++)
            {
                WorkspaceContentSearchOutcome outcome = await service.SearchAsync(query);
                Assert.True(outcome.IsTruncated);
                Assert.Equal(["first.cbook", Path.Combine("A", "same.txt"), Path.Combine("B", "same.txt")],
                    outcome.Results.Select(result => result.RelativePath));
                Assert.True(outcome.Results[0].IsEncrypted);
                Assert.All(outcome.Results, result =>
                {
                    Assert.Equal(2, result.MatchCount);
                    Assert.Equal("🙂ЖЯ needle 🙂жя NEEDLE", result.Snippet);
                });
                Assert.Equal(run, key.RequestCount);
                Assert.Equal(run, processor.DecryptCount);
            }
        }

        [Fact]
        public async Task SearchAsync_ReadsOnlyCurrentTextAndRetainsIndependentSnippets()
        {
            string prefix = new string('я', 65_536);
            await File.WriteAllTextAsync(Path.Combine(testDirectory, "a.txt"), prefix + "Ж🙂ж");
            await File.WriteAllTextAsync(Path.Combine(testDirectory, "b.txt"), "Ж");
            await File.WriteAllTextAsync(Path.Combine(testDirectory, "c.txt"), "");
            await File.WriteAllTextAsync(Path.Combine(testDirectory, "d.txt"), "test");
            WorkspaceContentSearchService service = CreateService(
                new NeverEncryptedValidator(), new ProcessorStub(), new KeyRequestStub(allowed: false));

            var first = await service.SearchAsync("ж");
            var second = await service.SearchAsync("test");

            Assert.Collection(first.Results,
                large =>
                {
                    Assert.Equal(2, large.MatchCount);
                    Assert.Equal("…" + new string('я', 39) + "Ж🙂ж", large.Snippet);
                },
                small =>
                {
                    Assert.Equal(1, small.MatchCount);
                    Assert.Equal("Ж", small.Snippet);
                });
            Assert.Equal("test", Assert.Single(second.Results).Snippet);
        }

        [Fact]
        public async Task SearchAsync_TruncatesOnlyAfterAnExtraActualMatch()
        {
            await File.WriteAllTextAsync(Path.Combine(testDirectory, "a.txt"), "aAaAa");
            await File.WriteAllTextAsync(Path.Combine(testDirectory, "b.txt"), "no match");
            var clock = new SearchClock();
            using var index = new WorkspaceSearchIndex(
                new NeverEncryptedValidator(), [new PlainTextDocumentTextExtractor()],
                new WorkspaceContentSearchOptions { MaxResults = 1, IndexDirectory = indexDirectory }, clock);
            var service = new WorkspaceContentSearchService(new WorkspaceStub(testDirectory), index,
                new ProcessorStub(), new KeyRequestStub(allowed: false));

            WorkspaceContentSearchOutcome exact = await service.SearchAsync("aa");
            Assert.False(exact.IsTruncated);
            Assert.Equal(2, Assert.Single(exact.Results).MatchCount);

            await File.WriteAllTextAsync(Path.Combine(testDirectory, "z.txt"), "aa");
            // Проверяем лимит выдачи после сверки, независимо от скорости уведомления Windows.
            clock.AdvanceSeconds(60);
            WorkspaceContentSearchOutcome truncated = await service.SearchAsync("aa");
            Assert.True(truncated.IsTruncated);
            Assert.Equal("a.txt", Assert.Single(truncated.Results).Name);
        }

        [Fact]
        public void Matches_NeverExceedsLimitAndPreservesStableCultureOrder()
        {
            var options = new WorkspaceContentSearchOptions();
            var matches = new WorkspaceSearchMatches("x", options);
            var input = Enumerable.Range(0, 800).Reverse().Select(i => new
            {
                Name = i % 2 == 0 ? $"File{i / 8:D3}.txt" : $"file{i / 8:D3}.txt",
                RelativePath = $"{i % 8 / 2}/file{i / 8:D3}.txt",
                Path = $"full-{i}"
            }).ToArray();

            foreach(var item in input)
            {
                matches.AddIfMatched(item.Name, item.Path, item.RelativePath, "x", false, CancellationToken.None);
                Assert.True(matches.Results.Count <= options.MaxResults);
            }

            Assert.True(matches.IsTruncated);
            Assert.Equal(input.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.RelativePath, StringComparer.CurrentCultureIgnoreCase)
                .Take(options.MaxResults).Select(item => item.Path),
                matches.Results.Select(item => item.FullPath));
        }

        [WpfTheory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task SearchAsync_ExtractsVisibleTextFromRtfDocument(bool encrypted)
        {
            using var key = new MemoryKeyProvider(new Argon2idKeyDeriver());
            var processor = CreateProcessor(key);
            byte[] rtf = Encoding.ASCII.GetBytes(@"{\rtf1\ansi Visible \b needle\b0  text}");
            if(encrypted)
            {
                using var input = new MemoryStream(rtf);
                await processor.EncryptStreamAsync(input, ".rtf", Path.Combine(testDirectory, "formatted.cbook"));
            }
            else
                await File.WriteAllBytesAsync(Path.Combine(testDirectory, "formatted.rtf"), rtf);

            var dispatcher = new WpfDispatcherService(Dispatcher.CurrentDispatcher);
            var templateRegistry = new FileTemplateRegistry(
                [new RichTextFileTemplate()]);
            var handlerRegistry = new DocumentFormatHandlerRegistry(
                [new RtfDocumentFormatHandler(dispatcher)]);
            using var index = new WorkspaceSearchIndex(
                new SecureFileValidator(),
                [new FlowDocumentTextExtractor(
                    handlerRegistry,
                    templateRegistry,
                    dispatcher)],
                CreateOptions());
            var service = new WorkspaceContentSearchService(
                new WorkspaceStub(testDirectory),
                index,
                processor,
                new KeyRequestStub(allowed: true));

            WorkspaceContentSearchOutcome outcome =
                await service.SearchAsync("needle");

            WorkspaceContentSearchResult result =
                Assert.Single(outcome.Results);
            Assert.Equal(encrypted, result.IsEncrypted);
            Assert.Contains("Visible needle text", result.Snippet);
            if(encrypted)
            {
                var (_, indexed) = await index.SearchAsync(testDirectory, "needle");
                Assert.Empty(indexed.Results);
            }
        }

        [WpfFact]
        public async Task SearchAsync_RequestsKeyOnceAndSearchesEncryptedStreams()
        {
            string first = Path.Combine(testDirectory, "first.cbook");
            string second = Path.Combine(testDirectory, "second.cbook");
            await File.WriteAllBytesAsync(first, [1, 2, 3]);
            await File.WriteAllBytesAsync(second, [4, 5, 6]);
            var keyRequest = new KeyRequestStub(allowed: true);
            var processor = new ProcessorStub(new Dictionary<string, string>
            {
                [first] = "A hidden needle.",
                [second] = "Another NEEDLE."
            });
            WorkspaceContentSearchService service = CreateService(
                new AlwaysEncryptedValidator(),
                processor,
                keyRequest);

            WorkspaceContentSearchOutcome outcome =
                await service.SearchAsync("needle");

            Assert.Equal(2, outcome.Results.Count);
            Assert.All(outcome.Results, result => Assert.True(result.IsEncrypted));
            Assert.Equal(1, keyRequest.RequestCount);
            Assert.Equal(Environment.CurrentManagedThreadId, keyRequest.RequestThread);
            Assert.Equal(2, processor.DecryptCount);
            Assert.Equal(0, outcome.SkippedEncryptedFileCount);
        }

        [WpfTheory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task SearchAsync_SkipsInvalidPackageAndReturnsOtherFiles(bool encrypted)
        {
            var dispatcher = new WpfDispatcherService(Dispatcher.CurrentDispatcher);
            var handler = new XamlPackageDocumentFormatHandler(dispatcher);
            var templates = new FileTemplateRegistry([new XamlPackageFileTemplate()]);
            var formatHandlers = new DocumentFormatHandlerRegistry([handler]);
            using var index = new WorkspaceSearchIndex(new SecureFileValidator(),
                [new PlainTextDocumentTextExtractor(), new FlowDocumentTextExtractor(formatHandlers, templates, dispatcher)],
                CreateOptions());
            using var key = new MemoryKeyProvider(new Argon2idKeyDeriver());
            var processor = CreateProcessor(key);
            var search = new WorkspaceContentSearchService(
                new WorkspaceStub(testDirectory), index, processor, new KeyRequestStub(allowed: true));

            // A regular ZIP with a text entry is not a valid XamlPackage.
            using var invalid = new MemoryStream();
            using(var zip = new ZipArchive(invalid, ZipArchiveMode.Create, leaveOpen: true))
            using(var entry = zip.CreateEntry("Xaml/Document.xaml").Open())
                entry.Write("needle"u8);
            if(encrypted)
            {
                invalid.Position = 0;
                await processor.EncryptStreamAsync(invalid, ".XamlPackage", Path.Combine(testDirectory, "bad.cbook"));
            }
            else
            {
                await File.WriteAllBytesAsync(Path.Combine(testDirectory, "bad.XamlPackage"), invalid.ToArray());
            }
            await File.WriteAllTextAsync(Path.Combine(testDirectory, "valid.md"), "# The needle is here");

            WorkspaceContentSearchOutcome result = await search.SearchAsync("needle");

            Assert.Equal("valid.md", Assert.Single(result.Results).Name);
            Assert.Equal(encrypted ? 0 : 1, result.SkippedFileCount);
            Assert.Equal(encrypted ? 1 : 0, result.SkippedEncryptedFileCount);
        }

        [Fact]
        public async Task SearchAsync_WhenKeyEntryIsCancelled_SkipsEncryptedFiles()
        {
            await File.WriteAllBytesAsync(
                Path.Combine(testDirectory, "first.cbook"),
                [1]);
            await File.WriteAllBytesAsync(
                Path.Combine(testDirectory, "second.cbook"),
                [2]);
            var keyRequest = new KeyRequestStub(allowed: false);
            var processor = new ProcessorStub();
            WorkspaceContentSearchService service = CreateService(
                new AlwaysEncryptedValidator(),
                processor,
                keyRequest);

            WorkspaceContentSearchOutcome outcome =
                await service.SearchAsync("needle");

            Assert.Empty(outcome.Results);
            Assert.Equal(2, outcome.SkippedEncryptedFileCount);
            Assert.Equal(1, keyRequest.RequestCount);
            Assert.Equal(0, processor.DecryptCount);
        }

        [Fact]
        public async Task SearchAsync_MissingWorkspaceKeepsLocalizedError()
        {
            Directory.Delete(testDirectory);
            var service = CreateService(new NeverEncryptedValidator(), new ProcessorStub(),
                new KeyRequestStub(allowed: false));
            var exception = await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
                service.SearchAsync("needle"));
            Assert.Equal(LocalizationManager.Format("Workspace.DirectoryNotFound", testDirectory),
                exception.Message);
        }

        [WpfFact]
        public async Task SearchAsync_DispatcherCancelsDuringBlockedScanAndNextSearchSucceeds()
        {
            await File.WriteAllTextAsync(Path.Combine(testDirectory, "a.txt"), "needle");
            var dispatcher = Dispatcher.CurrentDispatcher;
            var extractor = new CountingTextExtractor();
            using var index = new WorkspaceSearchIndex(new NeverEncryptedValidator(), [extractor], CreateOptions());
            var service = new WorkspaceContentSearchService(new WorkspaceStub(testDirectory), index,
                new ProcessorStub(), new KeyRequestStub(allowed: false));
            var model = WorkspaceSearchModelTests.CreateModel(service);
            var viewModel = new WorkspaceSearchViewModel(model);
            var command = Assert.IsAssignableFrom<IAsyncCommand>(viewModel.Search);
            using var cancelled = new ManualResetEventSlim();
            bool cancelledDuringScan = false;
            extractor.OnVisit = () =>
            {
                _ = dispatcher.InvokeAsync(() =>
                {
                    viewModel.CancelSearch.Execute(null);
                    cancelled.Set();
                }, DispatcherPriority.Input);
                // Ограничиваем ожидание, чтобы при регрессии не заблокировать сам тест.
                cancelledDuringScan = cancelled.Wait(TimeSpan.FromSeconds(3));
            };

            await command.ExecuteAsync();
            Assert.True(cancelledDuringScan);
            Assert.Empty(model.CurrentFile);
            Assert.Equal(LocalizationManager.GetString("Workspace.ContentSearch.Cancelled"), model.SearchStatus);
            extractor.OnVisit = null;
            await command.ExecuteAsync();
            Assert.Single(model.SearchResults);
        }

        [Fact]
        public async Task SearchAsync_ObservesCancellation()
        {
            WorkspaceContentSearchService service = CreateService(
                new NeverEncryptedValidator(),
                new ProcessorStub(),
                new KeyRequestStub(allowed: false));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.SearchAsync(
                    "needle",
                    cancellationToken: cancellation.Token));
        }

        [Fact]
        public async Task SearchAsync_ReusesIndexAndReextractsOnlyChangedFile()
        {
            string first = Path.Combine(testDirectory, "first.txt");
            string second = Path.Combine(testDirectory, "second.txt");
            await File.WriteAllTextAsync(first, "needle one");
            await File.WriteAllTextAsync(second, "needle two");
            var clock = new SearchClock();
            var extractor = new CountingTextExtractor();
            var validator = new NeverEncryptedValidator();
            using var index = new WorkspaceSearchIndex(
                validator,
                [extractor],
                CreateOptions(),
                clock);
            var service = new WorkspaceContentSearchService(
                new WorkspaceStub(testDirectory),
                index,
                new ProcessorStub(),
                new KeyRequestStub(allowed: false));

            Assert.Equal(2, (await service.SearchAsync("needle")).Results.Count);
            Assert.Equal(2, extractor.ExtractCount);

            Assert.Equal(2, (await service.SearchAsync("needle")).Results.Count);
            Assert.Equal(2, extractor.ExtractCount);

            await File.WriteAllTextAsync(first, "changed needle content");
            clock.AdvanceSeconds(60);
            Assert.Equal(2, (await service.SearchAsync("needle")).Results.Count);
            Assert.Equal(3, extractor.ExtractCount);

            File.Delete(second);
            clock.AdvanceSeconds(60);
            Assert.Single((await service.SearchAsync("needle")).Results);
            Assert.Equal(3, extractor.ExtractCount);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public async Task SearchAsync_RetriesLockedFileOnNextScan(bool useClock, bool previouslyIndexed)
        {
            string path = Path.Combine(testDirectory, "locked.txt");
            await File.WriteAllTextAsync(Path.Combine(testDirectory, "stable.txt"), "unrelated");
            var clock = new SearchClock();
            var changes = new ManualChanges();
            var extractor = new CountingTextExtractor();
            var validator = new CountingValidator();
            using var index = new WorkspaceSearchIndex(validator, [extractor], CreateOptions(), clock, changes.Watch);
            var search = new WorkspaceContentSearchService(new WorkspaceStub(testDirectory), index,
                new ProcessorStub(), new KeyRequestStub(allowed: false));
            if(previouslyIndexed)
            {
                await File.WriteAllTextAsync(path, "old");
                Assert.Single((await search.SearchAsync("old")).Results);
                changes.Signal();
            }
            await File.WriteAllTextAsync(path, "current text");
            DateTime stamp = File.GetLastWriteTimeUtc(path);
            int extracted = previouslyIndexed ? 2 : 1;
            using(File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var blocked = await search.SearchAsync("old");
                Assert.Empty(blocked.Results);
                Assert.Equal(1, blocked.SkippedFileCount);
                Assert.Equal(extracted, extractor.ExtractCount);
                Assert.Equal(extracted + 1, validator.Checks);
            }

            clock.AdvanceSeconds(59);
            var cached = await search.SearchAsync("current");
            Assert.Empty(cached.Results);
            Assert.Equal(1, cached.SkippedFileCount);
            Assert.Equal(extracted + 1, validator.Checks);
            if(useClock) clock.AdvanceSeconds(1);
            else changes.Signal();
            var refreshed = await search.SearchAsync("current");
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
            Assert.Equal(0, refreshed.SkippedFileCount);
            Assert.Equal("locked.txt", Assert.Single(refreshed.Results).Name);
            changes.Signal();
            Assert.Single((await search.SearchAsync("current")).Results);
            Assert.Equal(extracted + 1, extractor.ExtractCount);
            Assert.Equal(extracted + 2, validator.Checks);
        }

        [Fact]
        public async Task SearchAsync_RemovesRetryOnDeletionAndSkipsUnchangedOversizedAndInvalidFiles()
        {
            var changes = new ManualChanges();
            var validator = new CountingValidator();
            var extractor = new CountingTextExtractor();
            using var index = new WorkspaceSearchIndex(validator, [extractor, new InvalidExtractor()],
                new WorkspaceContentSearchOptions { MaxFileSizeBytes = 16, IndexDirectory = indexDirectory },
                new SearchClock(), changes.Watch);
            string path = Path.Combine(testDirectory, "locked.txt");
            await File.WriteAllTextAsync(path, "current");
            await File.WriteAllBytesAsync(Path.Combine(testDirectory, "large.txt"), new byte[17]);
            await File.WriteAllBytesAsync(Path.Combine(testDirectory, "damaged.bad"), [1]);
            using(File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                for(int scan = 0; scan < 2; scan++)
                {
                    changes.Signal();
                    var (update, _) = await index.SearchAsync(testDirectory, "current");
                    Assert.Equal(3, update.SkippedFileCount);
                    Assert.Equal(3 + scan, validator.Checks);
                }
            }
            File.Delete(path);
            changes.Signal();
            var (afterDelete, matches) = await index.SearchAsync(testDirectory, "current");
            Assert.Equal(2, afterDelete.SkippedFileCount);
            Assert.Empty(matches.Results);
            Assert.Equal(4, validator.Checks);
            Assert.Equal(0, extractor.ExtractCount);
        }

        [Fact]
        public async Task SearchAsync_SkipsUnchangedTreeUntilOneMinuteAfterLastScan()
        {
            var clock = new SearchClock();
            var extractor = new CountingTextExtractor();
            using var index = new WorkspaceSearchIndex(
                new NeverEncryptedValidator(), [extractor], CreateOptions(), clock);
            await File.WriteAllTextAsync(Path.Combine(testDirectory, "a.txt"), "needle");
            int visits = 0;
            var progress = new SearchProgress(() => visits++);

            await index.SearchAsync(testDirectory, "needle", progress);
            Assert.Equal(1, visits);
            clock.AdvanceSeconds(59);
            var (_, warm) = await index.SearchAsync(testDirectory, "e", progress);
            Assert.Equal(3, Assert.Single(warm.Results).MatchCount);
            Assert.Equal(1, visits);

            clock.AdvanceSeconds(1);
            await index.SearchAsync(testDirectory, "n", progress);
            Assert.Equal(2, visits);
            Assert.Equal(1, extractor.ExtractCount);
        }

        [Fact]
        public async Task SearchAsync_TracksNestedChangesIncludingChangesDuringScan()
        {
            string nested = Directory.CreateDirectory(Path.Combine(testDirectory, "nested")).FullName;
            string first = Path.Combine(nested, "first.txt");
            string second = Path.Combine(nested, "second.txt");
            await File.WriteAllTextAsync(first, "needle");
            using var index = new WorkspaceSearchIndex(
                new NeverEncryptedValidator(), [new PlainTextDocumentTextExtractor()], CreateOptions(), new SearchClock());
            var progress = new SearchProgress(() => File.WriteAllText(second, "needle"));

            var (_, initial) = await index.SearchAsync(testDirectory, "needle", progress);
            Assert.Single(initial.Results);
            var added = await WaitForChangesAsync(results => results.Count == 2);
            Assert.Equal(2, added.Results.Count);

            string renamed = Path.Combine(testDirectory, "renamed");
            Directory.Move(nested, renamed);
            var moved = await WaitForChangesAsync(results =>
                results.Count == 2 && results.All(result => Path.GetDirectoryName(result.FullPath) == renamed));
            Assert.Equal(2, moved.Results.Count);
            Assert.All(moved.Results, result => Assert.Equal(renamed, Path.GetDirectoryName(result.FullPath)));

            File.Delete(Path.Combine(renamed, "first.txt"));
            await File.WriteAllTextAsync(Path.Combine(renamed, "second.txt"), "updated text");
            var changed = await WaitForChangesAsync(results => results.Count == 0);
            Assert.Empty(changed.Results);

            // Windows может доставить сигнал после записи. Часы индекса остановлены,
            // чтобы периодическая сверка не могла заменить уведомление в этом тесте.
            async Task<WorkspaceSearchMatches> WaitForChangesAsync(
                Func<IReadOnlyList<WorkspaceContentSearchResult>, bool> ready)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                while(true)
                {
                    var (_, matches) = await index.SearchAsync(testDirectory, "needle");
                    if(ready(matches.Results) || timeout.IsCancellationRequested)
                        return matches;
                    await Task.Delay(20);
                }
            }
        }

        [Fact]
        public async Task SearchAsync_RefreshesChangedRootBeforeNotificationArrives()
        {
            string first = Path.Combine(testDirectory, "a.txt");
            string second = Path.Combine(testDirectory, "z.txt");
            await File.WriteAllTextAsync(first, "needle");
            var changes = new ManualChanges();
            using var index = new WorkspaceSearchIndex(
                new NeverEncryptedValidator(), [new PlainTextDocumentTextExtractor()],
                CreateOptions(), new SearchClock(), changes.Watch);
            var (_, initial) = await index.SearchAsync(testDirectory, "needle");
            Assert.Single(initial.Results);

            // Задаём разные метки явно, даже если две записи уложились в один такт файловой системы.
            DateTime stamp = Directory.GetLastWriteTimeUtc(testDirectory);
            await File.WriteAllTextAsync(second, "needle");
            Directory.SetLastWriteTimeUtc(testDirectory, stamp.AddMinutes(-2));
            var (_, added) = await index.SearchAsync(testDirectory, "needle");
            Assert.Equal(["a.txt", "z.txt"], added.Results.Select(result => result.Name));

            File.Delete(first);
            Directory.SetLastWriteTimeUtc(testDirectory, stamp.AddMinutes(-1));
            var (_, removed) = await index.SearchAsync(testDirectory, "needle");
            Assert.Equal("z.txt", Assert.Single(removed.Results).Name);
        }

        [Fact]
        public async Task SearchAsync_RefreshesWhenChangeArrivesDuringCachedQuery()
        {
            await File.WriteAllTextAsync(Path.Combine(testDirectory, "a.txt"), "needle");
            DateTime stamp = Directory.GetLastWriteTimeUtc(testDirectory);
            var changes = new ManualChanges();
            using var index = new WorkspaceSearchIndex(
                new NeverEncryptedValidator(), [new PlainTextDocumentTextExtractor()],
                CreateOptions(), new SearchClock(), changes.Watch);
            var (_, initial) = await index.SearchAsync(testDirectory, "needle");
            Assert.Single(initial.Results);

            await File.WriteAllTextAsync(Path.Combine(testDirectory, "z.txt"), "needle");
            // Сверку должен вызвать только сигнал во время чтения кеша.
            Directory.SetLastWriteTimeUtc(testDirectory, stamp);
            changes.SignalAfterNextCheck();
            int visits = 0;
            var progress = new SearchProgress(() => visits++);
            var (_, updated) = await index.SearchAsync(testDirectory, "needle", progress);
            Assert.Equal(["a.txt", "z.txt"], updated.Results.Select(result => result.Name));
            Assert.Equal(2, visits);
            await index.SearchAsync(testDirectory, "needle", progress);
            Assert.Equal(2, visits);
        }

        [Fact]
        public async Task SearchAsync_CancelledRefreshIsRetriedWithoutAnotherChange()
        {
            string file = Path.Combine(testDirectory, "a.txt");
            await File.WriteAllTextAsync(file, "first");
            DateTime stamp = Directory.GetLastWriteTimeUtc(testDirectory);
            var changes = new ManualChanges();
            using var index = new WorkspaceSearchIndex(
                new NeverEncryptedValidator(), [new PlainTextDocumentTextExtractor()],
                CreateOptions(), new SearchClock(), changes.Watch);
            await index.SearchAsync(testDirectory, "first");
            await File.WriteAllTextAsync(file, "second");
            Directory.SetLastWriteTimeUtc(testDirectory, stamp);
            changes.Signal();
            using var cancellation = new CancellationTokenSource();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => index.SearchAsync(
                testDirectory, "second", new SearchProgress(cancellation.Cancel), cancellation.Token));
            Assert.True(cancellation.IsCancellationRequested);
            // Повтор должен запустить отменённую сверку без нового сигнала и без истечения минуты.
            int visits = 0;
            var (_, retried) = await index.SearchAsync(testDirectory, "second", new SearchProgress(() => visits++));
            Assert.Equal(1, visits);
            Assert.Equal("second", Assert.Single(retried.Results).Snippet);
        }

        [Fact]
        public async Task SearchAsync_ResetsIndexWhenWorkspaceIsReplacedOrSwitched()
        {
            string root = Directory.CreateDirectory(Path.Combine(testDirectory, "workspace")).FullName;
            string previous = Path.Combine(testDirectory, "previous");
            string file = Path.Combine(root, "notes.txt");
            await File.WriteAllTextAsync(file, "old");
            DateTime timestamp = File.GetLastWriteTimeUtc(file);
            using var index = new WorkspaceSearchIndex(
                new NeverEncryptedValidator(), [new PlainTextDocumentTextExtractor()], CreateOptions());
            await index.SearchAsync(root, "old");

            Directory.Move(root, previous);
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(file, "new");
            File.SetLastWriteTimeUtc(file, timestamp);
            var (_, replaced) = await index.SearchAsync(root, "new");
            Assert.Equal("new", Assert.Single(replaced.Results).Snippet);
            var (_, switched) = await index.SearchAsync(previous, "old");
            Assert.Equal("old", Assert.Single(switched.Results).Snippet);
        }

        [WpfFact]
        public async Task SearchAsync_RemovesLegacyDiskIndexAndKeepsNewIndexInMemory()
        {
            string invalid = Path.Combine(testDirectory, "legacy-cache.XAMLPACKAGE");
            using(ZipFile.Open(invalid, ZipArchiveMode.Create)) { }
            await File.WriteAllTextAsync(Path.Combine(testDirectory, "valid.md"), "needle in Markdown");
            var validator = new SecureFileValidator();
            var textExtractor = new CountingTextExtractor();
            WorkspaceContentSearchOptions options = CreateOptions();
            Directory.CreateDirectory(indexDirectory);
            string databasePath = Path.Combine(indexDirectory, new string('A', 32) + ".db");
            foreach(string suffix in new[] { "", "-wal", "-shm", "-journal" })
                await File.WriteAllTextAsync(databasePath + suffix, "old index data");
            string unrelatedPath = Path.Combine(indexDirectory, "notes.db");
            await File.WriteAllTextAsync(unrelatedPath, "unrelated data");

            var dispatcher = new WpfDispatcherService(Dispatcher.CurrentDispatcher);
            var formats = new DocumentFormatHandlerRegistry([new XamlPackageDocumentFormatHandler(dispatcher)]);
            var templates = new FileTemplateRegistry([new XamlPackageFileTemplate()]);
            using var currentIndex = new WorkspaceSearchIndex(validator,
                [textExtractor, new FlowDocumentTextExtractor(formats, templates, dispatcher)], options);
            var search = new WorkspaceContentSearchService(new WorkspaceStub(testDirectory), currentIndex,
                new ProcessorStub(), new KeyRequestStub(allowed: false));

            WorkspaceContentSearchOutcome result = await search.SearchAsync("needle");

            Assert.Equal("valid.md", Assert.Single(result.Results).Name);
            Assert.Equal(1, result.SkippedFileCount);
            Assert.Equal(1, textExtractor.ExtractCount);
            Assert.Equal(unrelatedPath, Assert.Single(Directory.EnumerateFiles(indexDirectory)));
        }

        private static SecureFileProcessor CreateProcessor(IKeyProvider key)
        {
            key.SetKey("Synthetic-Package-Test9+");
            return new SecureFileProcessor(
                new SecureFileV2Codec(key, new SecureFileV2Options
                {
                    KeyDerivation = new KeyDerivationParameters(1, 8 * 1024, 1, 32)
                }),
                new LegacySecureFileCodec(key));
        }

        private WorkspaceContentSearchService CreateService(
            ISecureFileValidator validator,
            ISecureFileProcessor processor,
            IEncryptionKeyRequestService keyRequest)
        {
            serviceIndex = new WorkspaceSearchIndex(
                validator,
                [new PlainTextDocumentTextExtractor()],
                CreateOptions());
            return new WorkspaceContentSearchService(
                new WorkspaceStub(testDirectory),
                serviceIndex,
                processor,
                keyRequest);
        }

        private WorkspaceContentSearchOptions CreateOptions() => new()
        {
            MaxResults = 20,
            MaxFileSizeBytes = 1024 * 1024,
            SnippetLength = 80,
            IndexDirectory = indexDirectory
        };

        public void Dispose()
        {
            serviceIndex?.Dispose();
            if(Directory.Exists(testDirectory))
                Directory.Delete(testDirectory, recursive: true);
            if(Directory.Exists(indexDirectory))
                Directory.Delete(indexDirectory, recursive: true);
        }

        private sealed class ManualChanges
        {
            private int version;
            private bool pending;

            public void Signal() => version++;
            public void SignalAfterNextCheck() => pending = true;
            public IWorkspaceChangeNotification Watch(string root) => new Notification(this, version);

            private sealed class Notification(ManualChanges source, int initialVersion): IWorkspaceChangeNotification
            {
                public bool IsUnchanged
                {
                    get
                    {
                        bool unchanged = source.version == initialVersion;
                        if(source.pending)
                        {
                            source.pending = false;
                            source.Signal();
                        }
                        return unchanged;
                    }
                }

                public void Dispose() { }
            }
        }

        private sealed class SearchClock: TimeProvider
        {
            private long seconds;
            public override long TimestampFrequency => 1;
            public override long GetTimestamp() => seconds;
            public void AdvanceSeconds(int value) => seconds += value;
        }

        private sealed class SearchProgress(Action report): IProgress<WorkspaceContentSearchProgress>
        {
            public void Report(WorkspaceContentSearchProgress value) => report();
        }

        private sealed class CountingTextExtractor: IDocumentTextExtractor
        {
            private readonly PlainTextDocumentTextExtractor inner = new();
            public int ExtractCount { get; private set; }
            public Action? OnVisit { get; set; }
            public bool CanExtract(string extension)
            {
                OnVisit?.Invoke();
                return inner.CanExtract(extension);
            }
            public async Task<string> ExtractAsync(
                Stream source,
                string extension,
                CancellationToken cancellationToken = default)
            {
                ExtractCount++;
                return await inner.ExtractAsync(
                    source,
                    extension,
                    cancellationToken);
            }
        }

        private sealed class WorkspaceStub(string directory): IWorkspaceService
        {
            public string WorkspaceDirectory => directory;
            public void SetWorkspaceDirectory(string path) =>
                throw new NotSupportedException();
            public Task<WorkspaceSearchOutcome> SearchFilesAsync(
                string query,
                int maxResults = 200,
                CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();
        }

        private sealed class CountingValidator: ISecureFileValidator
        {
            private readonly SecureFileValidator inner = new();
            public int Checks { get; private set; }
            public Task<bool> HasCryptoBookHeaderAsync(string filePath, CancellationToken cancellationToken = default)
            {
                Checks++;
                return inner.HasCryptoBookHeaderAsync(filePath, cancellationToken);
            }
        }

        private sealed class InvalidExtractor: IDocumentTextExtractor
        {
            public bool CanExtract(string extension) => extension == ".bad";
            public Task<string> ExtractAsync(Stream content, string extension, CancellationToken cancellationToken = default) =>
                throw new InvalidDataException();
        }

        private sealed class NeverEncryptedValidator: ISecureFileValidator
        {
            public Task<bool> HasCryptoBookHeaderAsync(
                string filePath,
                CancellationToken cancellationToken = default) =>
                Task.FromResult(false);
        }

        private sealed class ContainerValidator: ISecureFileValidator
        {
            public Task<bool> HasCryptoBookHeaderAsync(
                string filePath,
                CancellationToken cancellationToken = default) =>
                Task.FromResult(Path.GetExtension(filePath) == ".cbook");
        }

        private sealed class AlwaysEncryptedValidator: ISecureFileValidator
        {
            public Task<bool> HasCryptoBookHeaderAsync(
                string filePath,
                CancellationToken cancellationToken = default) =>
                Task.FromResult(true);
        }

        private sealed class KeyRequestStub(bool allowed):
            IEncryptionKeyRequestService
        {
            public int RequestCount { get; private set; }
            public int RequestThread { get; private set; }

            public bool EnsureKeyAvailable()
            {
                RequestCount++;
                RequestThread = Environment.CurrentManagedThreadId;
                return allowed;
            }
        }

        private sealed class ProcessorStub: ISecureFileProcessor
        {
            private readonly IReadOnlyDictionary<string, string> content;

            public ProcessorStub(
                IReadOnlyDictionary<string, string>? content = null)
            {
                this.content = content ?? new Dictionary<string, string>();
            }

            public int DecryptCount { get; private set; }

            public Task<DecryptedFileContent> DecryptFileContentAsync(
                string inputFile,
                IProgressReporter? progress = null,
                CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DecryptCount++;
                string text = content.TryGetValue(inputFile, out string? value)
                    ? value
                    : string.Empty;
                return Task.FromResult(new DecryptedFileContent(
                    new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)),
                    ".txt"));
            }

            public Task EncryptFileAsync(
                string inputFile,
                string outputFile,
                IProgressReporter? progress = null,
                CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();
            public Task EncryptStreamAsync(
                Stream input,
                string originalExtension,
                string outputFile,
                IProgressReporter? progress = null,
                CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();
            public Task DecryptFileAsyncToFile(
                string inputFile,
                string outputFile,
                IProgressReporter? progress = null,
                CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();
            public async Task<Stream> DecryptFileAsyncToStream(
                string inputFile,
                IProgressReporter? progress = null,
                CancellationToken cancellationToken = default) =>
                (await DecryptFileContentAsync(
                    inputFile,
                    progress,
                    cancellationToken)).Content;
        }
    }
}

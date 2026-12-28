using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Models;
using CryptoBook.ViewModels;

using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Threading;

using Xunit;

namespace CryptoBook.Tests
{
    public sealed class WorkspaceSearchModelTests
    {
        internal static WorkspaceSearchModel CreateModel(IWorkspaceContentSearchService service) =>
            new(service, new FileOpenServiceStub(),
                new DeleteServiceStub(WorkspaceDocumentDeleteResult.Cancel()),
                new NavigationServiceStub()) { SearchQuery = "needle" };

        [WpfFact]
        public async Task SearchAsync_PublishesOnlyLatestProgressOnDispatcherAndKeepsFinalStatus()
        {
            var service = new PendingSearch();
            var model = CreateModel(service);
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            var published = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool onDispatcher = true;
            model.PropertyChanged += (_, args) =>
            {
                onDispatcher &= dispatcher.CheckAccess();
                if(args.PropertyName == nameof(model.CurrentFile) && model.CurrentFile.Length > 0)
                    published.TrySetResult(model.CurrentFile);
            };

            Task search = model.SearchAsync(CancellationToken.None);
            // Диспетчер занят на время серии. Публиковать нужно только последний файл.
            for(int i = 1; i <= 500; i++)
                service.Progress.Report(new(i, $"{i}.txt"));
            Assert.Equal("500.txt", await published.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(LocalizationManager.Format("Workspace.ContentSearch.FilesProcessed", 500),
                model.SearchStatus);

            published = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await Task.Run(() => service.Progress.Report(new(501, "501.txt")));
            Assert.Equal("501.txt", await published.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(onDispatcher);
            service.Progress.Report(new(502, "pending.txt"));
            service.Finish();
            await search;
            service.Progress.Report(new(503, "late.txt"));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.False(model.IsSearching);
            Assert.Empty(model.CurrentFile);
            Assert.Single(model.SearchResults);
            Assert.Equal(LocalizationManager.Format("Workspace.ContentSearch.Results", 1), model.SearchStatus);
            Assert.True(onDispatcher);
        }

        [WpfTheory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task CancelOrClose_RejectsLateProgressAndResultsEvenDuringNextSearch(bool close)
        {
            var service = new PendingSearch();
            var model = CreateModel(service);
            var viewModel = new WorkspaceSearchViewModel(model);
            var command = Assert.IsAssignableFrom<IAsyncCommand>(viewModel.Search);
            Task search = command.ExecuteAsync();
            var oldProgress = service.Progress;
            oldProgress.Report(new(1, "pending.txt"));
            (close ? viewModel.ClosePage : viewModel.CancelSearch).Execute(null);
            Assert.True(service.Token.IsCancellationRequested);
            oldProgress.Report(new(2, "cancelled.txt"));
            // Служба могла уже завершить поиск к моменту обработки отмены в окне.
            service.Finish();
            await search;
            Assert.Empty(model.CurrentFile);
            Assert.Empty(model.SearchResults);
            Assert.Equal(close ? string.Empty : LocalizationManager.GetString("Workspace.ContentSearch.Cancelled"),
                model.SearchStatus);

            model.SearchQuery = "again";
            Task next = command.ExecuteAsync();
            var published = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            model.PropertyChanged += (_, args) =>
            {
                if(args.PropertyName == nameof(model.CurrentFile))
                    published.TrySetResult(model.CurrentFile);
            };
            service.Progress.Report(new(1, "new.txt"));
            oldProgress.Report(new(3, "old.txt"));
            Assert.Equal("new.txt", await published.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(LocalizationManager.Format("Workspace.ContentSearch.FilesProcessed", 1), model.SearchStatus);
            service.Finish();
            await next;
            Assert.Single(model.SearchResults);
        }

        [Fact]
        public async Task DeleteResultAsync_AfterSuccessfulDeletion_RemovesResult()
        {
            WorkspaceContentSearchResult result = CreateResult();
            var deleteService = new DeleteServiceStub(
                WorkspaceDocumentDeleteResult.Success());
            var model = new WorkspaceSearchModel(
                new SearchServiceStub(result),
                new FileOpenServiceStub(),
                deleteService,
                new NavigationServiceStub());
            model.SearchQuery = "needle";
            await model.SearchAsync(CancellationToken.None);

            await model.DeleteResultAsync(result, CancellationToken.None);

            Assert.Same(result, deleteService.RequestedDocument);
            Assert.Empty(model.SearchResults);
        }

        [Fact]
        public async Task DeleteResultAsync_WhenDeletionCancelled_KeepsResult()
        {
            WorkspaceContentSearchResult result = CreateResult();
            var model = new WorkspaceSearchModel(
                new SearchServiceStub(result),
                new FileOpenServiceStub(),
                new DeleteServiceStub(
                    WorkspaceDocumentDeleteResult.Cancel()),
                new NavigationServiceStub());
            model.SearchQuery = "needle";
            await model.SearchAsync(CancellationToken.None);

            await model.DeleteResultAsync(result, CancellationToken.None);

            Assert.Single(model.SearchResults);
        }

        [Fact]
        public async Task Close_ClearsStateAndRemovesSearchPage()
        {
            WorkspaceContentSearchResult result = CreateResult();
            var navigation = new NavigationServiceStub();
            var model = new WorkspaceSearchModel(
                new SearchServiceStub(result),
                new FileOpenServiceStub(),
                new DeleteServiceStub(
                    WorkspaceDocumentDeleteResult.Success()),
                navigation);
            model.SearchQuery = "needle";
            await model.SearchAsync(CancellationToken.None);

            model.Close();

            Assert.Empty(model.SearchResults);
            Assert.Equal("Home", navigation.NavigatedKey);
            Assert.Equal("WorkspaceSearch", navigation.RemovedKey);
            Assert.Equal(["Navigate:Home", "Remove:WorkspaceSearch"],
                navigation.Operations);
        }

        [Fact]
        public void ClosePageCommand_WithoutSearch_IsEnabledAndRemovesPage()
        {
            var navigation = new NavigationServiceStub();
            var model = new WorkspaceSearchModel(
                new SearchServiceStub(CreateResult()),
                new FileOpenServiceStub(),
                new DeleteServiceStub(
                    WorkspaceDocumentDeleteResult.Success()),
                navigation);
            var viewModel = new WorkspaceSearchViewModel(model);

            Assert.True(viewModel.ClosePage.CanExecute(null));
            viewModel.ClosePage.Execute(null);

            Assert.Equal("Home", navigation.NavigatedKey);
            Assert.Equal("WorkspaceSearch", navigation.RemovedKey);
        }

        [Fact]
        public async Task OpenResultAsync_WhenOpenedInternally_NavigatesToEditor()
        {
            WorkspaceContentSearchResult result = CreateResult();
            var navigation = new NavigationServiceStub();
            var model = new WorkspaceSearchModel(
                new SearchServiceStub(result),
                new FileOpenServiceStub(
                    WorkspaceFileOpenResult.InternalSuccess()),
                new DeleteServiceStub(
                    WorkspaceDocumentDeleteResult.Success()),
                navigation);

            await model.OpenResultAsync(result, CancellationToken.None);

            Assert.Equal("Home", navigation.NavigatedKey);
        }

        private static WorkspaceContentSearchResult CreateResult() =>
            new(
                "notes.txt",
                @"C:\Workspace\notes.txt",
                "notes.txt",
                "a needle here",
                1,
                false);

        private sealed class PendingSearch: IWorkspaceContentSearchService
        {
            private TaskCompletionSource<WorkspaceContentSearchOutcome> completion = null!;
            public IProgress<WorkspaceContentSearchProgress> Progress { get; private set; } = null!;
            public CancellationToken Token { get; private set; }

            public Task<WorkspaceContentSearchOutcome> SearchAsync(
                string query,
                IProgress<WorkspaceContentSearchProgress>? progress = null,
                CancellationToken cancellationToken = default)
            {
                Progress = progress!;
                Token = cancellationToken;
                completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                return completion.Task;
            }

            public void Finish() => completion.SetResult(new([CreateResult()], false, 0, 0, 0));
        }

        private sealed class SearchServiceStub(
            WorkspaceContentSearchResult result):
            IWorkspaceContentSearchService
        {
            public Task<WorkspaceContentSearchOutcome> SearchAsync(
                string query,
                IProgress<WorkspaceContentSearchProgress>? progress = null,
                CancellationToken cancellationToken = default) =>
                Task.FromResult(new WorkspaceContentSearchOutcome(
                    [result],
                    false,
                    0,
                    0,
                    0));
        }

        private sealed class DeleteServiceStub(
            WorkspaceDocumentDeleteResult result):
            IWorkspaceDocumentDeleteService
        {
            public WorkspaceContentSearchResult? RequestedDocument
            {
                get;
                private set;
            }

            public Task<WorkspaceDocumentDeleteResult> DeleteAsync(
                WorkspaceContentSearchResult document,
                CancellationToken cancellationToken = default)
            {
                RequestedDocument = document;
                return Task.FromResult(result);
            }
        }

        private sealed class FileOpenServiceStub(
            WorkspaceFileOpenResult? result = null):
            IWorkspaceFileOpenService
        {
            public Task<WorkspaceFileOpenResult> OpenAsync(
                string filePath,
                CancellationToken cancellationToken = default) =>
                result is null
                    ? throw new NotSupportedException()
                    : Task.FromResult(result.Value);
        }

        private sealed class NavigationServiceStub: IPageNavigationService
        {
            public event PropertyChangedEventHandler? PropertyChanged;
            public Page? CurrentPage => null;
            public string? CurrentKey => "WorkspaceSearch";
            public bool CanGoBack => false;
            public bool CanGoForward => false;
            public IReadOnlyList<string>? Keys => ["WorkspaceSearch"];
            public string? RemovedKey { get; private set; }
            public string? NavigatedKey { get; private set; }
            public List<string> Operations { get; } = [];

            public void Navigate(string key, object? args = null)
            {
                NavigatedKey = key;
                Operations.Add($"Navigate:{key}");
            }
            public void GoBack()
            {
            }
            public void GoForward()
            {
            }
            public void Remove(string key)
            {
                RemovedKey = key;
                Operations.Add($"Remove:{key}");
                PropertyChanged?.Invoke(
                    this,
                    new PropertyChangedEventArgs(nameof(Keys)));
            }
        }
    }
}

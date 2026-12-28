using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Security;
using CryptoBook.Services;
using CryptoBook.ViewModels;

using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;

using Xunit;

namespace CryptoBook.Tests;

public sealed partial class WorkspaceContentSearchServiceTests
{
    [WpfFact]
    public async Task SearchAsync_RefreshesWorkspaceThroughWpfCommand()
    {
        string? report = Environment.GetEnvironmentVariable("CRYPTOBOOK_SEARCH_QA_DIR");
        await RunWorkspaceSearchAsync(32, null);
        if(!string.IsNullOrWhiteSpace(report))
        {
            Directory.CreateDirectory(report);
            await RunWorkspaceSearchAsync(3_000, report);
            await RunWorkspaceSearchAsync(10_000, report);
        }
    }

    private async Task RunWorkspaceSearchAsync(int count, string? report)
    {
        string root = Directory.CreateDirectory(Path.Combine(testDirectory, $"search-{count}")).FullName;
        // Новый файл попадёт в обход после всех неизменённых файлов корня.
        string nested = Directory.CreateDirectory(Path.Combine(root, "nested")).FullName;
        for(int i = 0; i < count; i++)
            File.WriteAllText(Path.Combine(root, $"{i:D5}.txt"), i == 0 ? "needle" : "ordinary text");

        var clock = new SearchClock();
        var changes = new ManualChanges();
        var extractor = new CountingTextExtractor();
        using var index = new WorkspaceSearchIndex(new SecureFileValidator(), [extractor],
            CreateOptions(), clock, changes.Watch);
        var service = new WorkspaceContentSearchService(new WorkspaceStub(root), index,
            new ProcessorStub(), new KeyRequestStub(allowed: false));
        var model = WorkspaceSearchModelTests.CreateModel(service);
        var viewModel = new WorkspaceSearchViewModel(model);
        var command = Assert.IsAssignableFrom<IAsyncCommand>(viewModel.Search);
        var dispatcher = Dispatcher.CurrentDispatcher;
        int notifications = 0;
        model.PropertyChanged += (_, args) =>
        {
            if(args.PropertyName == nameof(model.CurrentFile) && model.CurrentFile.Length > 0)
                notifications++;
        };

        await MeasureAsync("cold", count, 1);
        await MeasureAsync("warm", 0, 1);
        clock.AdvanceSeconds(60);
        await MeasureAsync("minute", count, 1);
        string added = Path.Combine(nested, "added.txt");
        File.WriteAllText(added, "needle");
        changes.Signal();
        await MeasureAsync("added", count + 1, 2);
        Assert.Equal(count + 1, extractor.ExtractCount);
        if(report is not null)
        {
            File.Delete(added);
            changes.Signal();
            await MeasureAsync("cancel", count, 0, cancel: true);
        }

        async Task MeasureAsync(string scenario, int files, int results, bool cancel = false)
        {
            int visits = 0;
            notifications = 0;
            DispatcherOperation<TimeSpan>? input = null;
            DispatcherOperation<TimeSpan> QueueInput()
            {
                long queued = Stopwatch.GetTimestamp();
                return dispatcher.InvokeAsync(() =>
                {
                    TimeSpan delay = Stopwatch.GetElapsedTime(queued);
                    if(cancel)
                        viewModel.CancelSearch.Execute(null);
                    return delay;
                }, DispatcherPriority.Input);
            }

            extractor.OnVisit = () =>
            {
                if(++visits == 1 && cancel)
                    input = QueueInput();
            };
            if(!cancel)
                input = QueueInput();
            var watch = Stopwatch.StartNew();
            Task task = command.ExecuteAsync();
            double returnedMs = watch.Elapsed.TotalMilliseconds;
            await task;
            double totalMs = watch.Elapsed.TotalMilliseconds;
            Assert.NotNull(input);
            double inputMs = (await input.Task).TotalMilliseconds;
            bool cancelled = model.SearchStatus == LocalizationManager.GetString("Workspace.ContentSearch.Cancelled");
            if(report is not null)
            {
                File.AppendAllText(Path.Combine(report, "search.jsonl"), JsonSerializer.Serialize(new
                {
                    count, scenario, returnedMs, totalMs, inputMs, notifications, visits, cancelled
                }) + Environment.NewLine);
            }
            Assert.Empty(model.CurrentFile);
            Assert.False(model.IsSearching);
            Assert.Equal(cancel, cancelled);
            Assert.Equal(results, model.SearchResults.Count);
            if(!cancel)
                Assert.Equal(files, visits);
        }
    }
}

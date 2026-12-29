using Autofac;

using CryptoBook.Injections;
using CryptoBook.Interfaces;

using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace CryptoBook.Performance;

internal static partial class Program
{
    private static void RunBrowseScenarios(string runRoot)
    {
        string small = Path.Combine(runRoot, "catalog-1000");
        string large = Path.Combine(runRoot, "catalog-10000");
        string folders = Directory.CreateDirectory(Path.Combine(runRoot, "folders")).FullName;
        for(int i = 0; i < 1_000; i++)
            Directory.CreateDirectory(Path.Combine(folders, $"folder-{i:D4}"));
        string other = Directory.CreateDirectory(Path.Combine(runRoot, "other")).FullName;
        File.WriteAllText(Path.Combine(other, "one.txt"), "1");

        var app = Application.Current ?? new Application();
        using var container = new Startup().ConfigureServices(app);
        using var first = container.BeginLifetimeScope();
        using var second = container.BeginLifetimeScope();
        var manager = first.Resolve<IFileManagerService>();
        var otherManager = second.Resolve<IFileManagerService>();
        var flat = first.Resolve<IFileExplorerFlatViewService>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, source) =>
        {
            if(instrument.Meter.Name == "CryptoBook.Explorer")
                source.EnableMeasurementEvents(instrument);
        };
        long accessChecks = 0;
        TaskCompletionSource? firstProbe = null;
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
        {
            if(instrument.Name == "directory.access_checks" && Interlocked.Add(ref accessChecks, value) == 1)
                firstProbe?.TrySetResult();
        });
        int attributeChecks = 0;
        double attributesMs = 0, sortMs = 0, dispatcherMs = 0;
        listener.SetMeasurementEventCallback<double>((instrument, value, _, _) =>
        {
            if(instrument.Name == "flat.attributes")
            {
                attributeChecks++;
                attributesMs += value;
            }
            else if(instrument.Name == "flat.sort")
                sortMs += value;
            if(app.Dispatcher.CheckAccess())
                dispatcherMs += value;
        });
        listener.Start();

        // Run through a WPF synchronization context so the timings include dispatcher continuations.
        var frame = new DispatcherFrame();
        var run = app.Dispatcher.InvokeAsync(RunAsync).Task.Unwrap();
        run.GetAwaiter().OnCompleted(() => frame.Continue = false);
        Dispatcher.PushFrame(frame);
        run.GetAwaiter().GetResult();

        async Task RunAsync()
        {
            for(int sample = 0; sample <= 5; sample++)
            {
                await MeasureBrowseAsync(sample, "browse-1000", small, 1_000);
                await MeasureBrowseAsync(sample, "browse-10000", large, 10_000);
                await MeasureBrowseAsync(sample, "browse-folders", folders, 1_000);
                await MeasureBrowseAsync(sample, "browse-parallel", folders, 1_000, parallel: true);
                await MeasureBrowseAsync(sample, "flat-10000", large, 10_000, scan: true);
                await MeasureBrowseAsync(sample, "flat-folders", folders, 0, scan: true);
            }
        }

        async Task MeasureBrowseAsync(int sample, string scenario, string path, int expected,
            bool parallel = false, bool scan = false)
        {
            ForceGc();
            accessChecks = attributeChecks = 0;
            attributesMs = sortMs = dispatcherMs = 0;
            firstProbe = parallel ? new(TaskCreationOptions.RunContinuationsAsynchronously) : null;
            double? secondMs = null;
            bool? secondFinishedFirst = null;
            long before = GC.GetTotalAllocatedBytes(precise: true);
            long start = Stopwatch.GetTimestamp();
            int count;
            if(scan)
            {
                var result = await flat.ScanAsync(path, includeHidden: false);
                count = result.Files.Count;
                if(result.SkippedDirectoryCount != 0)
                    throw new InvalidOperationException("Unexpected skipped directory.");
            }
            else
            {
                var pending = manager.BrowseAsync(path);
                if(firstProbe is not null)
                {
                    await firstProbe.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    long secondStart = Stopwatch.GetTimestamp();
                    var items = await otherManager.BrowseAsync(other);
                    secondMs = Math.Round(Stopwatch.GetElapsedTime(secondStart).TotalMilliseconds, 3);
                    secondFinishedFirst = !pending.IsCompleted;
                    if(items.Count != 1)
                        throw new InvalidOperationException("Unexpected second folder contents.");
                }
                count = (await pending).Count;
            }
            TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
            long allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
            if(count != expected)
                throw new InvalidOperationException($"Unexpected item count in {scenario}: {count}.");
            if(sample > 0)
                WriteResult(scenario, elapsed, allocated, new
                {
                    sample, count, accessChecks, secondMs, secondFinishedFirst, attributeChecks,
                    attributesMs = Math.Round(attributesMs, 3),
                    sortMs = Math.Round(sortMs, 3),
                    dispatcherMs = Math.Round(dispatcherMs, 3)
                });
        }
    }
}

using CryptoBook.DTO;
using CryptoBook.Interfaces;
using CryptoBook.Services;

using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.IO;

namespace CryptoBook.Performance;

internal static partial class Program
{
    private static void RunJournalScenarios(string runRoot)
    {
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, source) =>
        {
            if(instrument.Meter.Name == "CryptoBook.LocalJournal")
                source.EnableMeasurementEvents(instrument);
        };
        long bytes = 0, flushes = 0;
        double writeMs = 0, flushMs = 0;
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => bytes += value);
        listener.SetMeasurementEventCallback<double>((instrument, value, _, _) =>
        {
            if(instrument.Name == "journal.flush")
            {
                flushMs += value;
                flushes++;
            }
            else writeMs += value;
        });
        listener.Start();

        foreach(int count in new[] { 2, 100, 500, 1_000 })
        foreach(string operation in new[] { "move", "rename" })
        foreach(string phase in new[] { "commit", "rollback", "restart" })
        {
            string root = Directory.CreateDirectory(Path.Combine(runRoot, Guid.NewGuid().ToString("N"))).FullName;
            bool rename = operation == "rename";
            string source = Path.Combine(root, "in"), target = rename ? source : Path.Combine(root, "to");
            if(phase == "restart")
            {
                // A separate writer exits after the final rename, before Complete or Rollback.
                var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "CryptoBook.Performance.exe"))
                {
                    WorkingDirectory = root,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    ArgumentList = { "journal-interrupt", operation, count.ToString() }
                };
                using Process process = Process.Start(info)!;
                process.WaitForExit();
                if(process.ExitCode != 42) throw new InvalidOperationException("Writer did not reach the last move.");
                VerifyFiles(true);
            }
            else CreateJournalFiles(root, count);

            using var cancel = new CancellationTokenSource();
            var timer = new Stopwatch();
            void Reset()
            {
                bytes = flushes = 0;
                writeMs = flushMs = 0;
                timer.Restart();
            }
            var progress = new JournalProgress(() =>
            {
                if(phase != "rollback") return;
                Reset();
                cancel.Cancel();
            });
            Reset();
            if(phase == "restart")
            {
                var result = progress.Coordinator.RestoreAsync(target).GetAwaiter().GetResult();
                if(!result.Success) throw new InvalidOperationException("Recovery failed.");
            }
            else ExecuteJournalBatch(root, rename, count, progress, cancel.Token);
            timer.Stop();
            if(flushes == 0 || phase == "rollback" && !cancel.IsCancellationRequested)
                throw new InvalidOperationException("Missing journal measurements.");
            VerifyFiles(phase == "commit");
            if(Directory.GetDirectories(source).Length + Directory.GetDirectories(target).Length != 0)
                throw new InvalidOperationException("Cleanup failed.");
            if(count > 2)
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                {
                    operation, count, phase, bytes, flushes,
                    writeMs = Math.Round(writeMs, 2), flushMs = Math.Round(flushMs, 2),
                    elapsedMs = Math.Round(timer.Elapsed.TotalMilliseconds, 2)
                }));

            void VerifyFiles(bool moved)
            {
                for(int i = 0; i < count; i++)
                {
                    string before = Path.Combine(source, $"a{i:D4}");
                    string after = Path.Combine(target, $"{(rename ? 'b' : 'a')}{i:D4}");
                    if(File.Exists(moved ? before : after) || File.ReadAllText(moved ? after : before) != $"{i:D4}")
                        throw new InvalidOperationException("Unexpected file after batch.");
                }
            }
        }
    }

    private static int InterruptJournal(string[] args)
    {
        if(args.Length != 3 || !int.TryParse(args[2], out int count) || count is < 1 or > 1000 ||
           !Guid.TryParseExact(Path.GetFileName(Environment.CurrentDirectory), "N", out _) ||
           Directory.EnumerateFileSystemEntries(Environment.CurrentDirectory).Any()) return 1;
        CreateJournalFiles(Environment.CurrentDirectory, count);
        ExecuteJournalBatch(Environment.CurrentDirectory, args[1] == "rename", count,
            new JournalProgress(() => Environment.Exit(42)), CancellationToken.None);
        return 1;
    }

    private static void CreateJournalFiles(string root, int count)
    {
        string source = Directory.CreateDirectory(Path.Combine(root, "in")).FullName;
        Directory.CreateDirectory(Path.Combine(root, "to"));
        for(int i = 0; i < count; i++)
            File.WriteAllText(Path.Combine(source, $"a{i:D4}"), $"{i:D4}");
    }

    private static void ExecuteJournalBatch(string root, bool rename, int count, JournalProgress progress, CancellationToken token)
    {
        string[] paths = Enumerable.Range(0, count).Select(i => Path.Combine(root, "in", $"a{i:D4}")).ToArray();
        if(rename)
        {
            var entries = paths.Select((path, i) => new BatchRenameEntry(path, $"b{i:D4}")).ToArray();
            var result = new BatchRenameService().RenameAsync(entries, progress, token).GetAwaiter().GetResult();
            if(!result.Success && (!result.Cancelled || result.Error is not null))
                throw new InvalidOperationException("Rename failed.");
        }
        else
        {
            var result = progress.Coordinator.TransferAsync(paths, Path.Combine(root, "to"), FileTransferKind.Move, token)
                .GetAwaiter().GetResult();
            if(!result.Success && (!result.Canceled || result.Failure is not null))
                throw new InvalidOperationException("Transfer failed.");
        }
    }

    private sealed class JournalProgress(Action finished) : IProgress<int>, IProgressReporter, IProgressDialogService, IFileConflictResolver
    {
        internal FileOperationCoordinator Coordinator => new(new FileManagerService([]), this, this);
        public void Report(int value) { if(value == 100) finished(); }
        public void Report(double? value, string? currentInfo = null) { if(value == 1) finished(); }
        public Task<T> RunAsync<T>(string operationName, Func<IProgressReporter, CancellationToken, Task<T>> operation) =>
            operation(this, CancellationToken.None);
        public Task<FileConflictDecision> ResolveAsync(string sourcePath, string destinationPath, bool isDirectory,
            CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected file conflict.");
    }
}

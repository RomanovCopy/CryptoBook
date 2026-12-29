using CryptoBook.Infrastructure;
using CryptoBook.Services;

using System.Diagnostics.Metrics;
using System.IO;
using System.Text.Json;

using Xunit;

namespace CryptoBook.Tests;

public sealed class LocalJournalFormatTests
{
    [Fact]
    public void DoublingTheBatchRoughlyDoublesJournalBytes()
    {
        long bytes = 0;
        int thread = Environment.CurrentManagedThreadId;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, source) =>
        {
            if(instrument.Meter.Name == "CryptoBook.LocalJournal" && instrument.Name == "journal.bytes")
                source.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) =>
        {
            if(Environment.CurrentManagedThreadId == thread) bytes += value;
        });
        listener.Start();

        (long forward, long reverse) = Measure(10);
        (long twiceForward, long twiceReverse) = Measure(20);
        Assert.InRange(twiceForward / (double)forward, 1.7, 2.2);
        Assert.InRange(twiceReverse / (double)reverse, 1.7, 2.2);

        (long, long) Measure(int count)
        {
            using var temp = new BatchRenameTests.TestDirectory();
            bytes = 0;
            using var journal = LocalOperationJournal.Create(temp.Path);
            for(int i = 0; i < count; i++)
            {
                string source = temp.File($"a{i:D4}", "data");
                string stage = journal.Allocate(source);
                journal.Move(source, stage);
                journal.Move(stage, Path.Combine(temp.Path, $"b{i:D4}"));
            }
            long written = bytes;
            Assert.Null(journal.Rollback());
            return (written, bytes - written);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void LegacySnapshotCanBeRecovered(bool committed, bool retained)
    {
        using var temp = new BatchRenameTests.TestDirectory();
        string source = temp.File("original", "data");
        string id = Guid.NewGuid().ToString("N");
        string folder = Directory.CreateDirectory(Path.Combine(temp.Path, LocalOperationJournal.Prefix + id)).FullName;
        string saved = Path.Combine(folder, "saved");
        var snapshot = new
        {
            Id = id, Folders = new[] { folder },
            Moves = new[] { new { From = source, To = saved, Identity = LocalOperationJournal.Identity(source) } },
            Committed = committed, Deleted = retained
        };
        File.WriteAllBytes(Path.Combine(folder, "journal.json"), JsonSerializer.SerializeToUtf8Bytes(snapshot));
        File.Move(source, saved);

        Assert.True(LocalOperationJournal.HasRecovery(temp.Path));
        Assert.Empty(LocalOperationJournal.Recover(temp.Path));
        Assert.Empty(LocalOperationJournal.Recover(temp.Path));
        Assert.False(Directory.Exists(folder));
        if(committed) Assert.False(File.Exists(source));
        else Assert.Equal("data", File.ReadAllText(source));
    }

    [Fact]
    public void UnknownVersionCannotAuthorizeCleanup()
    {
        using var temp = new BatchRenameTests.TestDirectory();
        string id = Guid.NewGuid().ToString("N");
        string folder = Directory.CreateDirectory(Path.Combine(temp.Path, LocalOperationJournal.Prefix + id)).FullName;
        string saved = Path.Combine(folder, "saved");
        File.WriteAllText(saved, "data");
        var snapshot = new
        {
            Version = 99, Id = id, Folders = new[] { folder },
            Moves = Array.Empty<object>(), Committed = true, Deleted = false
        };
        File.WriteAllBytes(Path.Combine(folder, "journal.json"), JsonSerializer.SerializeToUtf8Bytes(snapshot));

        Assert.NotEmpty(LocalOperationJournal.Recover(temp.Path));
        Assert.True(LocalOperationJournal.HasRecovery(temp.Path));
        Assert.Equal("data", File.ReadAllText(saved));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void FullDiskDuringMoveOrUndoStopsUntilRecovery(bool undo, bool failFlush)
    {
        using var temp = new BatchRenameTests.TestDirectory();
        string source = temp.File("original", "data");
        string target = Path.Combine(temp.Path, "target");
        bool fail = false;
        using(var journal = LocalOperationJournal.Create(temp.Path, path =>
            fail ? new DiskFullStream(path, failFlush) : File.OpenWrite(path)))
        {
            string staged = journal.Allocate(source);
            journal.Move(source, staged);
            if(undo) journal.Move(staged, target);
            fail = true;
            if(!undo)
            {
                var error = Assert.Throws<IOException>(() => journal.Move(staged, target));
                Assert.Equal(unchecked((int)0x80070070), error.HResult);
                Assert.Throws<IOException>(() => journal.Complete());
            }
            Assert.NotNull(journal.Rollback());
            Assert.False(journal.IsCommitted);
            Assert.False(File.Exists(source));
            Assert.False(File.Exists(target));
            Assert.Equal("data", File.ReadAllText(staged));

            string path = Path.Combine(Path.GetDirectoryName(staged)!, "journal.json");
            var log = LocalJournalStore.Open(path, out _);
            Assert.Equal(!failFlush, log.IncompleteTail);
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<LocalOperationJournal.State>(File.ReadAllBytes(path)));
        }
        Assert.True(LocalOperationJournal.HasRecovery(temp.Path));
        Assert.Empty(LocalOperationJournal.Recover(temp.Path));
        Assert.Empty(LocalOperationJournal.Recover(temp.Path));
        Assert.Equal("data", File.ReadAllText(source));
        Assert.Empty(Directory.GetDirectories(temp.Path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LostLastMoveWithAnUnexplainedBackupPreservesEvenTheTail(bool partial)
    {
        using var temp = new BatchRenameTests.TestDirectory();
        string source = temp.File("original", "data");
        string staged, path;
        using(var journal = LocalOperationJournal.Create(temp.Path))
        {
            staged = journal.Allocate(source);
            path = Path.Combine(Path.GetDirectoryName(staged)!, "journal.json");
            journal.Move(source, staged);
        }
        byte[] intact = File.ReadAllBytes(path);
        int end = partial ? intact.Length - 12 : Array.LastIndexOf(intact, (byte)'\n', intact.Length - 2) + 1;
        File.WriteAllBytes(path, intact[..end]);
        Assert.True(LocalOperationJournal.HasRecovery(temp.Path));
        var error = Assert.Single(LocalOperationJournal.Recover(temp.Path));
        Assert.Contains(LocalizationManager.GetString(partial ? "Explorer.IncompleteJournal" : "Explorer.InvalidJournal"), error);
        Assert.Equal(intact[..end], File.ReadAllBytes(path));
        Assert.Equal("data", File.ReadAllText(staged));
        File.WriteAllBytes(path, intact);
        Assert.Empty(LocalOperationJournal.Recover(temp.Path));
        Assert.Equal("data", File.ReadAllText(source));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrCorruptMiddleRecordPreventsAllRecovery(bool remove)
    {
        using var temp = new BatchRenameTests.TestDirectory();
        string source = temp.File("source", "original"), target = Path.Combine(temp.Path, "target");
        string path;
        using(var journal = LocalOperationJournal.Create(temp.Path))
        {
            string stage = journal.Allocate(source);
            path = Path.Combine(Path.GetDirectoryName(stage)!, "journal.json");
            journal.Move(source, stage);
            journal.Move(stage, target);
        }
        byte[] data = File.ReadAllBytes(path);
        int first = Array.IndexOf(data, (byte)'\n') + 1;
        int second = Array.IndexOf(data, (byte)'\n', first) + 1;
        int third = Array.IndexOf(data, (byte)'\n', second) + 1;
        if(remove) data = [.. data[..second], .. data[third..]];
        else data[third - 2] ^= 1;
        File.WriteAllBytes(path, data);
        Assert.True(LocalOperationJournal.HasRecovery(temp.Path));
        string error = Assert.Single(LocalOperationJournal.Recover(temp.Path));
        Assert.Contains(LocalizationManager.GetString("Explorer.InvalidJournal"), error);
        Assert.False(File.Exists(source));
        Assert.Equal("original", File.ReadAllText(target));
        Assert.Equal(data, File.ReadAllBytes(path));
    }

    [Fact]
    public void UndoRecordsCanSkipAnOccupiedMoveAndResumeAfterRestart()
    {
        using var temp = new BatchRenameTests.TestDirectory();
        string a = temp.File("a", "A"), b = temp.File("b", "B"), c = temp.File("c", "C");
        string saved;
        using(var journal = LocalOperationJournal.Create(temp.Path))
        {
            journal.Move(a, journal.Allocate(a));
            saved = journal.Allocate(b);
            journal.Move(b, saved);
            journal.Move(c, journal.Allocate(c));
            temp.File("b", "outside");
            Assert.NotNull(journal.Rollback());
        }
        Assert.Equal("A", File.ReadAllText(a));
        Assert.Equal("outside", File.ReadAllText(b));
        Assert.Equal("C", File.ReadAllText(c));
        LocalJournalStore.Open(Path.Combine(Path.GetDirectoryName(saved)!, "journal.json"), out var pending);
        Assert.Equal(b, Assert.Single(pending.Moves).From);
        File.Delete(b);
        Assert.Empty(LocalOperationJournal.Recover(temp.Path));
        Assert.Equal("B", File.ReadAllText(b));
    }

    private sealed class DiskFullStream(string path, bool failFlush)
        : FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read, 1)
    {
        private static IOException Full() => new("Disk full", unchecked((int)0x80070070));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            base.Write(failFlush ? buffer : buffer[..(buffer.Length / 2)]);
            if(!failFlush) throw Full();
        }

        public override void Flush(bool flushToDisk)
        {
            base.Flush(flushToDisk);
            if(failFlush && flushToDisk) throw Full();
        }
    }
}

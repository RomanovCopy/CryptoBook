using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace CryptoBook.Services;

// Aggregate only. Never include operation IDs or paths in the measurements.
internal static class LocalJournalMetrics
{
    private static readonly Meter Meter = new("CryptoBook.LocalJournal");
    private static readonly Counter<long> Bytes = Meter.CreateCounter<long>("journal.bytes", "By");
    private static readonly Histogram<double> WriteTime = Meter.CreateHistogram<double>("journal.write", "ms");
    private static readonly Histogram<double> FlushTime = Meter.CreateHistogram<double>("journal.flush", "ms");

    internal static void Record(long bytes, long start, long flush)
    {
        long end = Stopwatch.GetTimestamp();
        Bytes.Add(bytes);
        WriteTime.Record(Stopwatch.GetElapsedTime(start, flush).TotalMilliseconds);
        FlushTime.Record(Stopwatch.GetElapsedTime(flush, end).TotalMilliseconds);
    }
}

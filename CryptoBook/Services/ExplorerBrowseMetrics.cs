using System.Diagnostics.Metrics;

namespace CryptoBook.Services;

// Keep measurements aggregate-only. No paths or file names are recorded.
internal static class ExplorerBrowseMetrics
{
    private static readonly Meter Meter = new("CryptoBook.Explorer");
    internal static readonly Counter<long> AccessChecks = Meter.CreateCounter<long>("directory.access_checks");
    internal static readonly Histogram<double> Attributes = Meter.CreateHistogram<double>("flat.attributes", "ms");
    internal static readonly Histogram<double> Sort = Meter.CreateHistogram<double>("flat.sort", "ms");
}

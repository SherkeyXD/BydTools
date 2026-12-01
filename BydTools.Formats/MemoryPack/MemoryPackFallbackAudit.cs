using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace BydTools.Formats.MemoryPack;

/// <summary>
/// Controls strict schema-only decoding and optional fallback audit telemetry.
/// </summary>
public sealed record MemoryPackDecodeOptions(
    bool StrictSchema = false,
    MemoryPackFallbackAudit? Audit = null)
{
    public static MemoryPackDecodeOptions Default { get; } = new();
}

/// <summary>
/// Thread-safe counter tracking every legacy heuristic or hardcoded fallback
/// hit while decoding JsonData files, grouped by category and type/path key.
/// </summary>
public sealed class MemoryPackFallbackAudit
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, int>> _hits =
        new(StringComparer.Ordinal);

    public void Record(string category, string key)
    {
        var bucket = _hits.GetOrAdd(category, static _ => new ConcurrentDictionary<string, int>(StringComparer.Ordinal));
        bucket.AddOrUpdate(key, 1, static (_, count) => count + 1);
    }

    public int TotalHits => _hits.Values.Sum(static b => b.Values.Sum());

    public IReadOnlyList<(string Category, int Total, (string Key, int Count)[] Top)> Snapshot(int topPerCategory = 10)
    {
        var result = new List<(string Category, int Total, (string Key, int Count)[] Top)>(_hits.Count);
        foreach (var (category, bucket) in _hits)
        {
            int total = 0;
            var entries = new List<(string Key, int Count)>(bucket.Count);
            foreach (var (key, count) in bucket)
            {
                total += count;
                entries.Add((key, count));
            }

            entries.Sort(static (a, b) =>
            {
                int cmp = b.Count.CompareTo(a.Count);
                return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Key, b.Key);
            });
            result.Add((category, total, entries.Take(topPerCategory).ToArray()));
        }

        result.Sort(static (a, b) =>
        {
            int cmp = b.Total.CompareTo(a.Total);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Category, b.Category);
        });
        return result;
    }

    public string FormatSummary(int topPerCategory = 10)
    {
        var snapshot = Snapshot(topPerCategory);
        if (snapshot.Count == 0)
            return "MemoryPack fallback audit: 0 fallback hits (100% pure schema-driven).";

        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"MemoryPack fallback audit: {TotalHits} total fallback hit(s) across {snapshot.Count} category(ies):");
        foreach (var (category, total, top) in snapshot)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"  [{category}] {total} hit(s) ({_hits[category].Count} unique):");
            foreach (var (key, count) in top)
                sb.AppendLine(CultureInfo.InvariantCulture, $"    - {key}: {count}");
        }

        return sb.ToString().TrimEnd();
    }
}

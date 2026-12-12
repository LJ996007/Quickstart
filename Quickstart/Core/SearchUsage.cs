namespace Quickstart.Core;

using Quickstart.Models;

/// <summary>Recent targets are hints only. Results still have to come from the index or directory listing.</summary>
internal static class SearchUsage
{
    // Session updates and snapshots run on the UI thread. The STA worker publishes an immutable copy.
    private static readonly Dictionary<string, DateTime> Previewed = new(StringComparer.OrdinalIgnoreCase);
    private static volatile Dictionary<string, DateTime> _recent = new(StringComparer.OrdinalIgnoreCase);
    private static long _refreshAfter;
    private static volatile bool _reading;

    internal static void RecordPreview(string path)
    {
        Previewed[path] = DateTime.UtcNow;
        if (Previewed.Count > 200) Previewed.Remove(Previewed.MinBy(pair => pair.Value).Key);
    }

    internal static FileSearchRanking Snapshot(ConfigManager config, FileSearchTerms terms, string? folder)
    {
        var usage = new Dictionary<string, DateTime>(config.GetFolderBrowserUsage(), StringComparer.OrdinalIgnoreCase);
        foreach (var source in new[] { _recent, Previewed })
            foreach (var (path, time) in source)
                if (time > usage.GetValueOrDefault(path)) usage[path] = time;
        var frequency = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in config.Config.Entries)
            if (entry.Type is EntryType.File or EntryType.Folder && !string.IsNullOrWhiteSpace(entry.Path))
                frequency[Path.TrimEndingDirectorySeparator(entry.Path)] = entry.UseCount;
        return new FileSearchRanking(terms, usage, frequency, folder);
    }

    internal static void Refresh()
    {
        if (_reading || Environment.TickCount64 < _refreshAfter) return;
        _reading = true;
        _refreshAfter = Environment.TickCount64 + 30_000;
        var worker = new Thread(ReadRecent) { IsBackground = true, Name = "Quickstart.SearchUsage" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    private static void ReadRecent()
    {
        try
        {
            var entries = RecentHistorySource.ReadCandidates(Environment.GetFolderPath(Environment.SpecialFolder.Recent),
                RecentHistorySource.RustyFilesHistory);
            var targets = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries.Take(150))
            {
                // The directory enumeration already provided this timestamp. Unchanged
                // links share the launcher's cache and need no further file or COM access.
                var path = entry.IsShortcut ? ApplicationShortcuts.ReadTarget(entry.Path, entry.UsedUtc.Ticks) : entry.Path;
                if (Path.IsPathFullyQualified(path)) targets.TryAdd(Path.TrimEndingDirectorySeparator(path), entry.UsedUtc);
            }
            _recent = targets;
        }
        catch (Exception) { /* A missing or disabled shell must never interrupt search. */ }
        finally { _reading = false; }
    }
}

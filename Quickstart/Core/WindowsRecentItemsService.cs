namespace Quickstart.Core;

internal sealed record WindowsRecentItem(
    string Name,
    string DisplayPath,
    string LaunchPath,
    bool IsDirectory,
    DateTime LastUsedAt);

internal static class WindowsRecentItemsService
{
    private const int MaxItems = 20;
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(10);
    private static IReadOnlyList<WindowsRecentItem> _cachedItems = [];
    private static DateTime _cacheTimeUtc = DateTime.MinValue;
    private static bool _refreshing;
    private static bool _refreshAgain;
    public static event Action? Changed;

    // Both popup views use this snapshot on the WinForms thread. Only the worker
    // touches the Recent directory, which may be on a redirected user profile.
    public static IReadOnlyList<WindowsRecentItem> GetItems()
    {
        if (!_refreshing && DateTime.UtcNow - _cacheTimeUtc >= CacheDuration)
            Refresh();
        return _cachedItems;
    }

    internal static void Refresh()
    {
        if (_refreshing) { _refreshAgain = true; return; }
        _refreshing = true;
        _ = RefreshAsync();
    }

    private static async Task RefreshAsync()
    {
        try
        {
            do
            {
                _refreshAgain = false;
                var items = await Task.Run(LoadItems);
                _cacheTimeUtc = DateTime.UtcNow;
                if (_cachedItems.SequenceEqual(items)) continue;
                _cachedItems = items;
                Changed?.Invoke();
            } while (_refreshAgain);
        }
        finally { _refreshing = false; }
    }

    private static IReadOnlyList<WindowsRecentItem> LoadItems()
    {
        var candidates = RecentHistorySource.ReadCandidates(Environment.GetFolderPath(Environment.SpecialFolder.Recent), RecentHistorySource.RustyFilesHistory);
        return MergeItems(candidates);
    }

    internal static IReadOnlyList<WindowsRecentItem> MergeItems(RecentPath[] candidates)
    {
        var folders = candidates.Where(e => !e.IsShortcut).Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<WindowsRecentItem>();
        foreach (var entry in candidates)
        {
            // Keep ordinary shell shortcuts launchable even when their target cannot be resolved.
            var target = entry.IsShortcut && folders.Count > 0 ? WindowsRecentFolders.ReadShortcutTarget(entry.Path) : entry.Path;
            if (!seen.Add(target.Length == 0 ? entry.Path : target)) continue;
            if (!entry.IsShortcut || folders.Contains(target))
            {
                var folder = FolderDirectoryService.FromPath(target);
                items.Add(new(folder.Name, target, target, true, entry.UsedUtc.ToLocalTime()));
            }
            else
                items.Add(new(Path.GetFileNameWithoutExtension(entry.Path), entry.Path, entry.Path, false, entry.UsedUtc.ToLocalTime()));
            if (items.Count == MaxItems) break;
        }
        return items;
    }
}

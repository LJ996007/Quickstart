namespace Quickstart.UI;

using Quickstart.Core;
using Quickstart.Utils;

/// <summary>Only painted rows request shell icons. Painting always looks up the current row's path.</summary>
internal sealed class SearchResultIcons(ListView list) : IDisposable
{
    private const int Capacity = 256;
    private readonly Dictionary<string, Icon> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _insertionOrder = new();
    private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);
    private AsyncIconLoader? _loader;
    private int _generation;
    private bool _disposed;

    internal void NewPage()
    {
        Interlocked.Increment(ref _generation);
        _pending.Clear();
    }

    internal Icon? ForRow(FileSearchResult result)
    {
        var path = result.FullPath;
        if (_cache.TryGetValue(path, out var cached)) return cached;
        if (_disposed || !_pending.Add(path)) return null;
        var generation = _generation;
        _loader ??= new AsyncIconLoader("Quickstart.SearchIcons");
        _loader.Enqueue(() =>
        {
            if (generation != Volatile.Read(ref _generation)) return;
            var icon = IconExtractor.ReadItemIcon(path, result.IsFolder);
            try
            {
                // Invoke keeps ownership on the worker if the window is destroyed in flight.
                list.Invoke(() =>
                {
                    if (_disposed || generation != _generation) return;
                    _pending.Remove(path);
                    if (_cache.Count >= Capacity)
                    {
                        var oldest = _insertionOrder.Dequeue();
                        _cache.Remove(oldest, out var evicted);
                        evicted!.Dispose();
                    }
                    _insertionOrder.Enqueue(path);
                    _cache[path] = icon;
                    icon = null;
                    var cell = list.Items.Cast<ListViewItem>().FirstOrDefault(i =>
                        i.Tag is FileSearchResult row && StringComparer.OrdinalIgnoreCase.Equals(row.FullPath, path));
                    if (cell != null) list.Invalidate(cell.SubItems[0].Bounds);
                });
            }
            catch (InvalidOperationException) { /* Window or handle closed. */ }
            finally { icon?.Dispose(); }
        });
        return null;
    }

    public void Dispose()
    {
        _disposed = true;
        NewPage();
        _loader?.Dispose();
        foreach (var icon in _cache.Values) icon.Dispose();
        _cache.Clear();
    }
}

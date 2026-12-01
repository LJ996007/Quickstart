namespace Quickstart.UI;

using Quickstart.Core;

// A neighbouring file can be added or removed during preview. Keep the same
// file at the top; its old index is a fallback when that file was removed.
internal readonly record struct ListViewport(string? TopPath, int TopIndex, int SelectedIndex)
{
    public static ListViewport Capture(ListView list)
    {
        var top = list.IsHandleCreated && list.Items.Count > 0 ? list.TopItem : null;
        return new((top?.Tag as FileSearchResult)?.FullPath, top?.Index ?? 0,
            list.SelectedIndices.Count == 0 ? -1 : list.SelectedIndices[0]);
    }

    public void Restore(ListView list, string? selection = null)
    {
        if (list.Items.Count == 0) return;
        ListViewItem? Find(string? path) => list.Items.Cast<ListViewItem>().FirstOrDefault(item =>
            item.Tag is FileSearchResult result && string.Equals(result.FullPath, path, StringComparison.OrdinalIgnoreCase));
        if (selection != null)
        {
            var selected = Find(selection) ?? list.Items[Math.Clamp(SelectedIndex, 0, list.Items.Count - 1)];
            selected.Focused = selected.Selected = true;
        }
        list.TopItem = Find(TopPath) ?? list.Items[Math.Min(TopIndex, list.Items.Count - 1)];
    }
}

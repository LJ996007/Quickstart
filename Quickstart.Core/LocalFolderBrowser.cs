namespace Quickstart.Core;

/// <summary>Reads directories from disk, including files that have not entered the search index.</summary>
public static class LocalFolderBrowser
{
    public static Task<FileSearchPage> ReadAsync(string folder, string filter, int kind, uint offset,
        uint sort, CancellationToken token, string? selectedPath = null, bool includeSubfolders = false,
        IReadOnlyDictionary<string, DateTime>? lastUsed = null, FileSearchRanking? ranking = null)
        => Task.Run(() => Read(folder, filter, kind, offset, sort, token, selectedPath, includeSubfolders, lastUsed, ranking), token);

    private static FileSearchPage Read(string folder, string filter, int kind, uint offset,
        uint sort, CancellationToken token, string? selectedPath, bool includeSubfolders, IReadOnlyDictionary<string, DateTime>? lastUsed,
        FileSearchRanking? ranking)
    {
        token.ThrowIfCancellationRequested();
        var items = new List<FileSearchResult>();
        var directory = new DirectoryInfo(folder);
        var terms = new FileSearchTerms(filter);
        var rootStart = directory.Parent?.FullName.Length ?? 0;
        // Root errors must reach the caller; silently ignoring them would look like an empty folder.
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false
        };
        var pending = new Stack<DirectoryInfo>();
        pending.Push(directory);
        while (pending.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var entry in current.EnumerateFileSystemInfos("*", options))
                {
                    token.ThrowIfCancellationRequested();
                    var matches = terms.Text.Length == 0 || terms.MatchesLocal(entry.Name, entry.FullName.AsSpan(rootStart));
                    if (!matches && (!includeSubfolders || entry is not DirectoryInfo)) continue;
                    try
                    {
                        // Directory enumeration already supplies attributes, size and write time.
                        // Refresh would add a disk or network round trip for every matching row.
                        if (!entry.Exists) continue;
                        var isFolder = (entry.Attributes & FileAttributes.Directory) != 0;
                        // Search a link by its name, but don't follow it into a cycle or another tree.
                        if (includeSubfolders && isFolder && entry is DirectoryInfo child &&
                            ((entry.Attributes & FileAttributes.ReparsePoint) == 0 || child.LinkTarget == null))
                            pending.Push(child);
                        if (!matches || (kind == 1 && isFolder) || (kind == 2 && !isFolder)) continue;
                        items.Add(new FileSearchResult(entry.FullName, isFolder,
                            isFolder ? null : (entry as FileInfo ?? new FileInfo(entry.FullName)).Length, entry.LastWriteTime));
                    }
                    catch (IOException) { /* A child may disappear while being enumerated. */ }
                    catch (UnauthorizedAccessException) { /* One unreadable entry must not hide its siblings. */ }
                }
            }
            catch (IOException) when (current != directory) { /* Continue with the remaining directories. */ }
            catch (UnauthorizedAccessException) when (current != directory) { /* Continue with accessible directories. */ }
        }

        token.ThrowIfCancellationRequested();
        var byKind = items.OrderByDescending(item => item.IsFolder);
        var ordered = ranking != null ? ranking.Order(items) : lastUsed != null
            ? items.OrderByDescending(item => lastUsed.GetValueOrDefault(item.FullPath)).ThenByDescending(item => item.ModifiedAt)
            : sort switch
        {
            14 => byKind.ThenByDescending(item => item.ModifiedAt),
            6 => byKind.ThenByDescending(item => item.Size),
            _ => byKind
        };
        var sorted = ordered.ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.FullPath, StringComparer.Ordinal).ToArray();
        token.ThrowIfCancellationRequested();
        var total = (uint)sorted.Length;
        // Up/back/refresh must keep the selected child visible even if its sorted position moved pages.
        if (selectedPath != null)
        {
            var selectedIndex = Array.FindIndex(sorted, item =>
                string.Equals(item.FullPath, selectedPath, StringComparison.OrdinalIgnoreCase));
            if (selectedIndex >= 0)
                offset = (uint)(selectedIndex / EverythingIpcProtocol.PageSize * EverythingIpcProtocol.PageSize);
        }
        if (offset >= total)
            offset = total == 0 ? 0 : (total - 1) / EverythingIpcProtocol.PageSize * EverythingIpcProtocol.PageSize;
        return new FileSearchPage(total, offset,
            sorted.Skip((int)offset).Take(EverythingIpcProtocol.PageSize).ToArray());
    }
}

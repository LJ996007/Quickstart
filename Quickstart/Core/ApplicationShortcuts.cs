namespace Quickstart.Core;

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

/// <summary>Application launchers supplement the first page of smart search results.</summary>
internal static class ApplicationShortcuts
{
    private static readonly object CacheLock = new();
    private static string[] _standardPaths = [];
    private static long _refreshAfter;
    private static readonly Dictionary<string, (long Stamp, string Target)> Targets = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string[] MaintenanceNames = ["卸载", "安装程序", "unins", "uninstall", "setup", "installer"];

    internal static bool IsNameQuery(string query) => query.Length is > 0 and <= 128 &&
        query.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.');

    internal sealed record Match(FileSearchResult Link, string Target, int Rank, bool StandardLocation);

    internal static Task<Match[]> FindAsync(string query, IEnumerable<string>? indexed, CancellationToken token) =>
        Task.Run(() => Find(query, indexed, token), token);

    private static Match[] Find(string query, IEnumerable<string>? indexed, CancellationToken token)
    {
        var entries = new List<Match>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Consider(string path)
        {
            token.ThrowIfCancellationRequested();
            var name = Path.GetFileNameWithoutExtension(path);
            if (!name.Contains(query, StringComparison.OrdinalIgnoreCase) || !seen.Add(path)) return;
            var target = ReadTarget(path);
            if (!Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase)
                || target.StartsWith(@"\\", StringComparison.Ordinal) || IsMaintenance(name)
                || IsMaintenance(Path.GetFileNameWithoutExtension(target)) || !File.Exists(target)) return;
            var rank = name.Equals(query, StringComparison.OrdinalIgnoreCase) ? 0 :
                name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 1 : 2;
            entries.Add(new(new(path, false, null, null), target, rank, indexed == null));
        }

        foreach (var path in indexed ?? StandardPaths()) Consider(path);
        return entries.ToArray();
    }

    private static string[] StandardPaths()
    {
        lock (CacheLock)
            if (Environment.TickCount64 < _refreshAfter) return _standardPaths;
        var paths = new List<string>();
        foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms,
            Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory })
        {
            var root = Environment.GetFolderPath(folder);
            if (!Directory.Exists(root)) continue;
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
                RecurseSubdirectories = folder is Environment.SpecialFolder.Programs or Environment.SpecialFolder.CommonPrograms };
            try
            {
                paths.AddRange(Directory.EnumerateFiles(root, "*.lnk", options));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        lock (CacheLock)
        {
            _refreshAfter = Environment.TickCount64 + 30_000;
            return _standardPaths = paths.ToArray();
        }
    }

    // GetPath is the first IShellLinkW method. Loading the link as a file avoids starting
    // WScript or resolving a missing target interactively on the user's desktop.
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count, IntPtr findData, uint flags);
    }
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    internal static string ReadTarget(string path, long? knownWriteTicks = null)
    {
        object? link = null;
        try
        {
            var stamp = knownWriteTicks ?? File.GetLastWriteTimeUtc(path).Ticks;
            lock (CacheLock)
                if (Targets.TryGetValue(path, out var hit) && hit.Stamp == stamp) return hit.Target;
            link = new ShellLink();
            ((IPersistFile)link).Load(path, 0);
            var buffer = new StringBuilder(1024);
            var target = ((IShellLinkW)link).GetPath(buffer, buffer.Capacity, IntPtr.Zero, 0) == 0 ? buffer.ToString() : "";
            lock (CacheLock)
            {
                if (Targets.Count >= 512) Targets.Clear();
                Targets[path] = (stamp, target);
            }
            return target;
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException) { return ""; }
        finally { if (link != null) Marshal.FinalReleaseComObject(link); }
    }

    internal static FileSearchResult[] Rank(IEnumerable<Match> entries) => entries
        .OrderBy(x => x.Rank).ThenByDescending(x => x.StandardLocation).ThenBy(x => x.Link.Name.Length)
        .ThenBy(x => x.Link.FullPath, StringComparer.OrdinalIgnoreCase)
        .DistinctBy(x => x.Target, StringComparer.OrdinalIgnoreCase).Take(8).Select(x => x.Link).ToArray();

    private static bool IsMaintenance(string name) =>
        MaintenanceNames
            .Any(term => name.Contains(term, StringComparison.OrdinalIgnoreCase));
}

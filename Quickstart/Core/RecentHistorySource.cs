namespace Quickstart.Core;

using System.Text.Json;

internal readonly record struct RecentPath(string Path, DateTime UsedUtc, bool IsShortcut = false);

internal static class RecentHistorySource
{
    internal static string RustyFilesHistory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "rustyfiles", "folder_history.json");

    internal static IReadOnlyList<RecentPath> ReadRustyFilesFolders(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 4 * 1024 * 1024) return [];
            using var json = JsonDocument.Parse(stream);
            if (json.RootElement.ValueKind != JsonValueKind.Array) return [];
            var visits = new List<RecentPath>();
            foreach (var item in json.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String ||
                    !item.TryGetProperty("last_ms", out var time) || time.ValueKind != JsonValueKind.Number ||
                    !time.TryGetInt64(out var ms) || ms <= 0 || ms > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()) continue;
                var folder = FolderDirectoryService.NormalizePath(path.GetString());
                if (folder.Length > 0) visits.Add(new(folder, DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime));
            }
            return visits;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    internal static RecentPath[] ReadCandidates(string recentDirectory, string rustyFilesHistory)
    {
        var entries = ReadRustyFilesFolders(rustyFilesHistory).ToList();
        if (!string.IsNullOrWhiteSpace(recentDirectory))
        {
            try
            {
                foreach (var link in new DirectoryInfo(recentDirectory).EnumerateFiles("*.lnk"))
                    entries.Add(new(link.FullName, link.LastWriteTimeUtc, IsShortcut: true));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return entries.OrderByDescending(entry => entry.UsedUtc).ToArray();
    }
}

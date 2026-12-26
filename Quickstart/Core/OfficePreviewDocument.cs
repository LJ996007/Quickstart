namespace Quickstart.Core;

using System.IO.Compression;

/// <summary>A bounded, immutable snapshot. No renderer receives an arbitrary local path.</summary>
public sealed record OfficePreviewDocument(string Token, string Kind, string Name, byte[] Bytes)
{
    public const long MaxFileBytes = 64L * 1024 * 1024;
    private const int MaxCacheEntries = 6;
    private const long MaxCacheTotalBytes = 32L * 1024 * 1024;

    private sealed record CacheEntry(string FullPath, long Length, long LastWriteTicks, OfficePreviewDocument Document);
    private static readonly object CacheLock = new();
    private static readonly LinkedList<CacheEntry> Cache = new();
    private static long _cacheTotalBytes;

    public string ResourcePath => $"/document/{Token}.{Kind}";

    public static bool IsSupported(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".docx" or ".xlsx" or ".xlsm" or ".xls" or ".pdf" or ".md" or ".markdown" or
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".ico";

    internal static bool IsImageKind(string kind) => kind is "png" or "jpg" or "jpeg" or "gif" or "bmp" or "webp" or "ico";
    public bool IsImage => IsImageKind(Kind);
    public string ContentType => Kind switch
    {
        "pdf" => "application/pdf", "md" or "markdown" => "text/plain; charset=utf-8",
        "jpg" or "jpeg" => "image/jpeg", "ico" => "image/x-icon",
        _ when IsImage => "image/" + Kind, _ => "application/octet-stream"
    };

    private static OfficePreviewDocument? TryGetCached(string fullPath, long length, long lastWriteTicks)
    {
        lock (CacheLock)
        {
            for (var node = Cache.First; node != null; node = node.Next)
            {
                if (!string.Equals(node.Value.FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (node.Value.Length == length && node.Value.LastWriteTicks == lastWriteTicks)
                {
                    Cache.Remove(node);
                    Cache.AddFirst(node);
                    // Fresh token preserves strict per-request token isolation in the WebView.
                    return node.Value.Document with { Token = Guid.NewGuid().ToString("N") };
                }
                _cacheTotalBytes -= node.Value.Document.Bytes.Length;
                Cache.Remove(node);
                break;
            }
        }
        return null;
    }

    private static void StoreCached(string fullPath, long length, long lastWriteTicks, OfficePreviewDocument document)
    {
        if (document.Bytes.Length > MaxCacheTotalBytes / 2)
            return;
        lock (CacheLock)
        {
            for (var node = Cache.First; node != null; node = node.Next)
            {
                if (string.Equals(node.Value.FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    _cacheTotalBytes -= node.Value.Document.Bytes.Length;
                    Cache.Remove(node);
                    break;
                }
            }
            Cache.AddFirst(new CacheEntry(fullPath, length, lastWriteTicks, document));
            _cacheTotalBytes += document.Bytes.Length;
            while (Cache.Count > MaxCacheEntries || _cacheTotalBytes > MaxCacheTotalBytes)
            {
                var last = Cache.Last;
                if (last == null) break;
                _cacheTotalBytes -= last.Value.Document.Bytes.Length;
                Cache.RemoveLast();
            }
        }
    }

    public static async Task<OfficePreviewDocument> ReadAsync(string path, CancellationToken token)
    {
        if (!IsSupported(path)) throw new NotSupportedException("此文件类型暂不支持预览。");
        var fullPath = Path.GetFullPath(path);
        var info = new FileInfo(fullPath);
        if (info.Exists && info.Length <= MaxFileBytes)
        {
            var cached = TryGetCached(fullPath, info.Length, info.LastWriteTimeUtc.Ticks);
            if (cached != null) return cached;
        }
        await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > MaxFileBytes) throw new InvalidDataException("文件超过 64 MB，请用默认程序打开。");
        var bytes = new byte[checked((int)stream.Length)];
        await stream.ReadExactlyAsync(bytes, token);
        var kind = Path.GetExtension(fullPath)[1..].ToLowerInvariant();
        // A 200 response for a non-PDF also completes navigation in the native viewer.
        if (kind == "pdf" && bytes.AsSpan(0, Math.Min(bytes.Length, 1024)).IndexOf("%PDF-"u8) < 0)
            throw new InvalidDataException("文件不是有效的 PDF。");
        if (kind is "docx" or "xlsx" or "xlsm")
        {
            using var zip = new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read);
            if (zip.Entries.Count > 20000) throw new InvalidDataException("文档结构过大，请用默认程序打开。");
            long expanded = 0;
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                expanded += entry.Length;
                if (expanded > 256L * 1024 * 1024) throw new InvalidDataException("文档解压后过大，请用默认程序打开。");
            }
            if (zip.GetEntry(kind == "docx" ? "word/document.xml" : "xl/workbook.xml") == null)
                throw new InvalidDataException("文件格式不正确，请用默认程序打开。");
        }
        token.ThrowIfCancellationRequested();
        var document = new OfficePreviewDocument(Guid.NewGuid().ToString("N"), kind, Path.GetFileName(fullPath), bytes);
        if (info.Exists)
            StoreCached(fullPath, bytes.Length, info.LastWriteTimeUtc.Ticks, document);
        return document;
    }
}

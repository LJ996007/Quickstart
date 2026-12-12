namespace Quickstart.Core;

/// <summary>Plain words may span the project directory and file name. Leave Everything expressions intact.</summary>
public sealed class FileSearchTerms
{
    public string Text { get; }
    public string[] Words { get; }
    public bool IsPlain { get; }
    public bool IsProjectNumber { get; }
    private readonly string?[] _padded;

    public FileSearchTerms(string text)
    {
        Text = text.Trim();
        Words = Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        IsPlain = Words.Length > 0 && Text.IndexOfAny([':', '"', '<', '>', '|', '!', '*', '?', '\\', '/']) < 0;
        IsProjectNumber = IsNumber(Text);
        // A project recorded as 2026 + 0150 is also commonly typed as 2026 + 150.
        _padded = Words.Select(word => word.Length == 7 && word.StartsWith("20", StringComparison.Ordinal)
            && word.All(char.IsAsciiDigit) ? word.Insert(4, "0") : null).ToArray();
    }

    internal static bool IsNumber(string word) => word.Length is >= 5 and <= 40 &&
        word.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') && word.Count(char.IsAsciiDigit) >= 5;

    internal bool ContainsWord(ReadOnlySpan<char> value, int i) =>
        value.Contains(Words[i], StringComparison.OrdinalIgnoreCase)
        || (_padded[i] is { } padded && value.Contains(padded, StringComparison.OrdinalIgnoreCase));

    public string EverythingQuery(int kind)
    {
        var expression = Text;
        if (IsPlain && (Words.Length > 1 || IsProjectNumber))
        {
            var names = new List<string>();
            var paths = new List<string>();
            for (var i = 0; i < Words.Length; i++)
            {
                names.Add(Words[i]);
                if (_padded[i] is { } padded)
                {
                    names.Add(padded);
                    paths.Add($"<path:{Words[i]}|path:{padded}>");
                }
                else paths.Add("path:" + Words[i]);
            }
            // At least one word must describe the result itself. Otherwise a matching
            // ancestor would flood the list with all its unrelated descendants.
            var expanded = IsProjectNumber ? paths[0] : $"<{string.Join('|', names)}> {string.Join(' ', paths)}";
            if (expanded.Length <= 8176) expression = expanded;
        }
        return kind switch { 1 => $"file: <{expression}>", 2 => $"folder: <{expression}>", _ => expression };
    }

    public bool MatchesLocal(string name, ReadOnlySpan<char> withinFolder)
    {
        if (IsProjectNumber) return ContainsWord(withinFolder, 0);
        if (Words.Length <= 1) return name.Contains(Text, StringComparison.OrdinalIgnoreCase);
        var nameHit = false;
        for (var i = 0; i < Words.Length; i++)
        {
            if (ContainsWord(name, i)) nameHit = true;
            else if (!ContainsWord(withinFolder, i)) return false;
        }
        return nameHit;
    }
}

/// <summary>A per-query snapshot. Scoring never stats files or resolves shortcuts on the UI thread.</summary>
public sealed class FileSearchRanking(FileSearchTerms terms, IReadOnlyDictionary<string, DateTime> usage,
    IReadOnlyDictionary<string, long>? frequency = null, string? currentFolder = null)
{
    private readonly DateTime _now = DateTime.UtcNow;
    private static readonly HashSet<string> Documents = new(StringComparer.OrdinalIgnoreCase)
    {
        ".doc", ".docx", ".docm", ".xlsx", ".xls", ".xlsm", ".pdf", ".ppt", ".pptx", ".wps", ".et", ".csv"
    };

    public IOrderedEnumerable<FileSearchResult> Order(IEnumerable<FileSearchResult> items) =>
        items.OrderByDescending(Score).ThenByDescending(item => usage.GetValueOrDefault(item.FullPath))
            .ThenByDescending(item => item.ModifiedAt);

    private int Score(FileSearchResult item)
    {
        var path = item.FullPath;
        var name = item.Name;
        var extension = item.IsFolder ? "" : Path.GetExtension(name);
        var stem = item.IsFolder ? name : Path.GetFileNameWithoutExtension(name);
        var parent = Path.GetDirectoryName(path);
        var score = 0;
        if (name.Equals(terms.Text, StringComparison.OrdinalIgnoreCase)) score += item.IsFolder ? 100 : 600;
        else if (stem.Equals(terms.Text, StringComparison.OrdinalIgnoreCase)) score += 320;
        else if (name.StartsWith(terms.Text, StringComparison.OrdinalIgnoreCase)) score += 30;
        for (var i = 0; i < terms.Words.Length; i++)
        {
            if (!terms.ContainsWord(name, i)) continue;
            score += 16;
            if (FileSearchTerms.IsNumber(terms.Words[i])) score += 85;
        }
        if (Documents.Contains(extension)) score += 55;
        if (usage.TryGetValue(path, out var used)) score += AgeScore(used, 170, 130, 90, 45);
        if (frequency?.TryGetValue(path, out var count) == true)
            score += 10 + (int)Math.Min(40, 8 * Math.Log2(1d + Math.Max(0, count)));
        if (parent != null)
        {
            if (parent.Equals(currentFolder, StringComparison.OrdinalIgnoreCase)) score += 35;
            if (usage.TryGetValue(parent, out var visited)) score += AgeScore(visited, 40, 28, 16, 5);
        }
        if (item.ModifiedAt is { } modified) score += AgeScore(modified.ToUniversalTime(), 70, 54, 35, 0);
        if (name.StartsWith("~$", StringComparison.Ordinal) || name.StartsWith(".~", StringComparison.Ordinal)
            || extension.Equals(".tmp", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\Cache\", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\artifacts\debug\", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\node_modules\", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\Temp\", StringComparison.OrdinalIgnoreCase)) score -= 500;
        return score;
    }

    private int AgeScore(DateTime utc, int today, int week, int month, int older) =>
        (_now - utc).TotalDays switch { <= 1 => today, <= 7 => week, <= 30 => month, _ => older };
}

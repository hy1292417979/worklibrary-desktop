namespace WorkLibrary.Core;

/// <summary>A navigation destination and the view state needed to return to it.</summary>
public sealed record BrowseLocation(
    string Relative = "",
    string View = "files",
    string Query = "",
    int Offset = 0,
    string Year = "全部年份",
    string Type = "全部业务",
    string Status = "全部状态",
    string? CategoryProjectId = null,
    bool SearchCurrentFolder = false);

/// <summary>One history per tab. Typing, filtering and paging update the current destination.</summary>
public sealed class BrowseHistory
{
    private readonly List<BrowseLocation> entries = [];
    private int position = -1;
    public BrowseLocation? Current => position >= 0 ? entries[position] : null;
    public bool CanGoBack => position > 0;
    public bool CanGoForward => position >= 0 && position < entries.Count - 1;

    public void Visit(BrowseLocation location)
    {
        var current = Current;
        if (current == location) return;
        if (current != null && SameDestination(current, location))
        {
            entries[position] = location;
            return;
        }
        if (CanGoForward) entries.RemoveRange(position + 1, entries.Count - position - 1);
        entries.Add(location);
        position = entries.Count - 1;
        if (entries.Count > 100) { entries.RemoveAt(0); position--; }
    }

    public BrowseLocation? Back() => CanGoBack ? entries[--position] : null;
    public BrowseLocation? Forward() => CanGoForward ? entries[++position] : null;

    public void ReplaceCurrent(BrowseLocation location)
    {
        if (position < 0) Visit(location);
        else entries[position] = location;
    }

    private static bool SameDestination(BrowseLocation left, BrowseLocation right) =>
        left.View == right.View &&
        left.Relative.Equals(right.Relative, StringComparison.OrdinalIgnoreCase) &&
        left.CategoryProjectId == right.CategoryProjectId;
}

public static class BrowseAddress
{
    /// <summary>Resolve a pasted absolute path or a path relative to the current folder.</summary>
    public static string ResolveRelative(string root, string currentRelative, string input)
    {
        var text = input.Trim().Trim('"');
        if (text.Length == 0) throw new ArgumentException("请输入文件夹路径，也可以粘贴完整路径。");
        var full = Path.GetFullPath(Path.IsPathRooted(text) ? text : Path.Combine(PathRules.Resolve(root, currentRelative), text));
        var relative = PathRules.Relative(root, full);
        try { PathRules.Resolve(root, relative); }
        catch (ArgumentException) { throw new ArgumentException("这个文件夹不在当前资料库内。请先在左上角选择对应的资料库。"); }
        if (!Directory.Exists(full)) throw new ArgumentException(File.Exists(full) ? "这里需要文件夹路径，请输入这个文件所在的目录。" : "找不到这个文件夹，请检查路径是否正确。");
        var cursor = full;
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        while (!cursor.TrimEnd(Path.DirectorySeparatorChar).Equals(rootFull, StringComparison.OrdinalIgnoreCase))
        {
            if ((File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("这个路径包含目录链接，请打开资料库内的实际文件夹。");
            cursor = Path.GetDirectoryName(cursor) ?? rootFull;
        }
        return relative;
    }
}

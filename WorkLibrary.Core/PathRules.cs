namespace WorkLibrary.Core;

public static class PathRules
{
    public static string NormalizeRelative(string path) => path.Replace('/', '\\').TrimEnd('\\');
    public static string Resolve(string root, string relative)
    {
        var canonicalRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (Path.IsPathRooted(relative) || relative.IndexOf(':') >= 0) throw new ArgumentException("必须使用资料库内的相对路径。");
        var full = Path.GetFullPath(Path.Combine(canonicalRoot, relative));
        if (!full.Equals(canonicalRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) && !full.StartsWith(canonicalRoot, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("路径超出资料库范围。");
        return full;
    }
    public static bool IsUnder(string child, string parent) => child.Equals(parent, StringComparison.OrdinalIgnoreCase) || child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    public static string Relative(string root, string path) { var relative=NormalizeRelative(Path.GetRelativePath(root,path));return relative=="."?"":relative; }
    public static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') || name.EndsWith(' ') || name is "." or "..") throw new ArgumentException("名称包含 Windows 不支持的字符或结尾。");
        var stem = name.Split('.')[0].ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && stem[3] is >= '1' and <= '9')) throw new ArgumentException("这是 Windows 保留名称。");
    }
}

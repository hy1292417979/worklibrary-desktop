namespace WorkLibrary.Core;

/// <summary>Builds library-relative clipboard requests; execution still requires FileOperationService preview.</summary>
public static class ClipboardTransfer
{
    public static IReadOnlyList<FileRequest> BuildRequests(string root, string destinationRelative,
        IEnumerable<string> sourcePaths, bool cut)
    {
        var destination = PathRules.Resolve(root, destinationRelative);
        if (!Directory.Exists(destination)) throw new DirectoryNotFoundException("粘贴目标文件夹不存在。");
        var requests = new List<FileRequest>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in sourcePaths)
        {
            if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("剪贴板中包含无效文件路径。");
            var full = Path.GetFullPath(path);
            var sourceRelative = PathRules.Relative(root, full);
            try { PathRules.Resolve(root, sourceRelative); }
            catch (ArgumentException)
            { throw new ArgumentException("剪贴板包含当前资料库以外的文件。请在 Windows 资源管理器中打开目标文件夹后粘贴；本次未复制或移动任何文件。"); }
            if (sourceRelative.Length == 0) throw new ArgumentException("不能复制或移动整个资料库根目录。");
            if (!seen.Add(full)) continue;
            if (!File.Exists(full) && !Directory.Exists(full)) throw new FileNotFoundException("剪贴板中的资料已不存在，请重新选择。", full);
            var name = Path.GetFileName(full);
            var target = Path.Combine(destination, name);
            // Explorer-style copy in the same folder creates a copy instead of targeting the source itself.
            if (!cut && full.Equals(target, StringComparison.OrdinalIgnoreCase))
            {
                var extension = Directory.Exists(full) ? "" : Path.GetExtension(name);
                name = name[..(name.Length - extension.Length)] + " - 副本" + extension;
            }
            requests.Add(new(cut ? FileAction.Move : FileAction.Copy, sourceRelative,
                PathRules.Relative(root, Path.Combine(destination, name))));
        }
        if (requests.Count == 0) throw new ArgumentException("剪贴板中没有可粘贴的文件。");
        return requests;
    }
}

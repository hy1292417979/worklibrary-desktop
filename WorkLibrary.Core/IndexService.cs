using System.Runtime.InteropServices;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace WorkLibrary.Core;

/// <summary>Indexes filesystem attributes only; file contents are never read.</summary>
public sealed class IndexService
{
    private readonly WorkspaceStore _store;
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private static readonly EnumerationOptions Enumeration = new() { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0, ReturnSpecialDirectories = false };
    private static readonly Regex YearName = new(@"^\s*(?<year>(?:19|20|21)\d{2})\s*(?:年\s*(?:项目)?)?\s*$", RegexOptions.Compiled);
    private static readonly Regex ArchiveName = new(@"^\s*(?<year>(?:19|20|21)\d{2})\s*年\s*(?<month>1[0-2]|0?[1-9])\s*月\s*", RegexOptions.Compiled);
    private static readonly Regex BusinessPrefix = new(@"\G\s*(?:\[(?<type>[^\[\]【】\r\n]+)\]|【(?<type>[^\[\]【】\r\n]+)】)", RegexOptions.Compiled);

    public IndexService(WorkspaceStore store) => _store = store;

    public async Task<ScanReport> ScanAsync(LibraryInfo library, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        try { await _scanGate.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { return new ScanReport(0, true, Array.Empty<string>()); }
        try { return await Task.Run(() => Scan(library, progress, cancellationToken)).ConfigureAwait(false); }
        finally { _scanGate.Release(); }
    }

    public async Task<ScanReport> RefreshAsync(LibraryInfo library, IReadOnlyList<string> changedRelativePaths, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        try { await _scanGate.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { return new ScanReport(0, true, Array.Empty<string>()); }
        try { return await Task.Run(() => Refresh(library, changedRelativePaths, progress, cancellationToken)).ConfigureAwait(false); }
        finally { _scanGate.Release(); }
    }

    private ScanReport Refresh(LibraryInfo library, IReadOnlyList<string> changedRelativePaths, IProgress<ScanProgress>? progress, CancellationToken token)
    {
        var paths = changedRelativePaths.Select(path => PathRules.Relative(library.RootPath, PathRules.Resolve(library.RootPath, path)))
            .Select(path => path == "." ? "" : path).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(path => path.Length).ToList();
        if (paths.Contains("")) return Scan(library, progress, token);
        paths = paths.Where(path => !paths.Any(parent => parent.Length < path.Length && PathRules.IsUnder(path, parent))).ToList();
        if (!Directory.Exists(library.RootPath)) return new ScanReport(0, false, new[] { "资料库暂时离线，已有索引和管理信息已保留。" });
        var run = Guid.NewGuid().ToString("N");
        var errors = new List<string>();
        var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directoryScopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var disappeared = new List<string>();
        var batch = new List<FileEntry>(512);
        var pending = new Stack<string>(paths.AsEnumerable().Reverse());
        long processed = 0;
        void Flush()
        {
            if (batch.Count == 0) return;
            _store.UpsertBatch(batch, run);
            batch.Clear();
        }
        void Error(string relative, Exception error)
        {
            blocked.Add(relative);
            errors.Add(relative + "：" + error.Message);
        }
        try
        {
            while (pending.Count != 0)
            {
                token.ThrowIfCancellationRequested();
                var relative = pending.Pop();
                var full = PathRules.Resolve(library.RootPath, relative);
                try
                {
                    if (HasReparseAncestor(library.RootPath, relative))
                    {
                        blocked.Add(relative);
                        errors.Add(relative + "：目录链接范围未扫描。");
                        continue;
                    }
                    FileSystemInfo info = (File.GetAttributes(full) & FileAttributes.Directory) != 0 ? new DirectoryInfo(full) : new FileInfo(full);
                    var attributes = info.Attributes;
                    var directory = (attributes & FileAttributes.Directory) != 0;
                    var reparse = (attributes & FileAttributes.ReparsePoint) != 0;
                    batch.Add(new FileEntry(library.Id, relative, info.Name, directory, directory ? 0 : ((FileInfo)info).Length, FileTimestamps.ReadModifiedUtc(info), false, reparse ? null : FileIdentity.Read(full)));
                    processed++;
                    if (batch.Count >= 512) Flush();
                    if (processed % 200 == 0) progress?.Report(new ScanProgress(processed, relative, errors.Count));
                    if (!directory) continue;
                    if (reparse) { blocked.Add(relative); continue; }
                    directoryScopes.Add(relative);
                    try
                    {
                        foreach (var child in ((DirectoryInfo)info).EnumerateFileSystemInfos("*", Enumeration))
                        {
                            token.ThrowIfCancellationRequested();
                            pending.Push(PathRules.Relative(library.RootPath, child.FullName));
                        }
                    }
                    catch (Exception error) when (IsFileError(error)) { Error(relative, error); }
                }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { disappeared.Add(relative); }
                catch (Exception error) when (IsFileError(error)) { Error(relative, error); }
            }
            Flush();
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(library.RootPath) || !_store.IsCurrentRoot(library)) return new ScanReport(processed, false, errors.Append("资料库位置已变化或离线，请在当前资料库位置重新扫描。").ToList());
            foreach (var relative in disappeared)
                if (!blocked.Any(path => PathRules.IsUnder(relative, path)) && KnownAbsent(PathRules.Resolve(library.RootPath, relative))) _store.MarkPathMissing(library.Id, relative);
            _store.CompleteRefresh(library, run, directoryScopes, blocked);
            progress?.Report(new ScanProgress(processed, "更新完成", errors.Count, true));
            return new ScanReport(processed, false, errors);
        }
        catch (OperationCanceledException)
        {
            Flush();
            return new ScanReport(processed, true, errors);
        }
    }

    internal static bool KnownAbsent(string path)
    {
        try { _ = File.GetAttributes(path); return false; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (Exception error) when (IsFileError(error)) { return false; }
    }
    private static bool HasReparseAncestor(string root, string relative)
    {
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return true;
        var parts = PathRules.NormalizeRelative(relative).Split('\\');
        var current = root;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            current = Path.Combine(current, parts[i]);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
        }
        return false;
    }

    private ScanReport Scan(LibraryInfo library, IProgress<ScanProgress>? progress, CancellationToken token)
    {
        var run = Guid.NewGuid().ToString("N");
        var errors = new List<string>();
        var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batch = new List<FileEntry>(512);
        long processed = 0;
        var root = new DirectoryInfo(Path.GetFullPath(library.RootPath));
        void ReportError(string relative, Exception error)
        {
            protectedPaths.Add(relative);
            errors.Add($"{(relative == "" ? library.RootPath : relative)}：{error.Message}");
        }
        void Flush()
        {
            if (batch.Count == 0) return;
            _store.UpsertBatch(batch, run);
            batch.Clear();
        }
        try
        {
            token.ThrowIfCancellationRequested();
            root.Refresh();
            if (!root.Exists) return new ScanReport(0, false, new[] { "资料库暂时离线或目录不可访问，已有索引和管理信息已保留。" });
            if ((root.Attributes & FileAttributes.ReparsePoint) != 0) return new ScanReport(0, false, new[] { "资料库根目录是目录链接，请选择实际工作资料文件夹。" });
            var pending = new Stack<DirectoryInfo>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var directory = pending.Pop();
                var relativeDirectory = directory.FullName.Equals(root.FullName, StringComparison.OrdinalIgnoreCase) ? "" : PathRules.Relative(root.FullName, directory.FullName);
                try
                {
                    directory.Refresh();
                    // Recheck at descent time: another application may have changed a folder to a link.
                    if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        protectedPaths.Add(relativeDirectory);
                        continue;
                    }
                    foreach (var info in directory.EnumerateFileSystemInfos("*", Enumeration))
                    {
                        token.ThrowIfCancellationRequested();
                        var relative = PathRules.Relative(root.FullName, info.FullName);
                        try
                        {
                            info.Refresh();
                            var attributes = info.Attributes;
                            var isDirectory = (attributes & FileAttributes.Directory) != 0;
                            var reparse = (attributes & FileAttributes.ReparsePoint) != 0;
                            batch.Add(new FileEntry(library.Id, relative, info.Name, isDirectory, isDirectory ? 0 : ((FileInfo)info).Length, FileTimestamps.ReadModifiedUtc(info), false, reparse ? null : FileIdentity.Read(info.FullName)));
                            processed++;
                            if (isDirectory && !reparse) pending.Push(new DirectoryInfo(info.FullName));
                            if (reparse && isDirectory) protectedPaths.Add(relative);
                            if (batch.Count >= 512) Flush();
                            if (processed % 200 == 0) progress?.Report(new ScanProgress(processed, relative, errors.Count));
                        }
                        catch (Exception error) when (IsFileError(error)) { ReportError(relative, error); }
                    }
                }
                catch (Exception error) when (IsFileError(error)) { ReportError(relativeDirectory, error); }
            }
            Flush();
            token.ThrowIfCancellationRequested();
            // Losing the root midway must not turn the whole library into deleted files.
            if (!Directory.Exists(root.FullName)) return new ScanReport(processed, false, errors.Append("资料库在扫描过程中离线，未标记任何未扫描文件为缺失。").ToList());
            _store.CompleteScan(library, run, protectedPaths);
            progress?.Report(new ScanProgress(processed, "扫描完成", errors.Count, true));
            return new ScanReport(processed, false, errors);
        }
        catch (OperationCanceledException)
        {
            Flush();
            progress?.Report(new ScanProgress(processed, "扫描已取消", errors.Count));
            return new ScanReport(processed, true, errors);
        }
        catch (Exception error) when (IsFileError(error))
        {
            Flush();
            errors.Add(error.Message);
            return new ScanReport(processed, false, errors);
        }
    }

    public List<ProjectCandidate> DiscoverProjects(LibraryInfo library)
    {
        if (string.IsNullOrWhiteSpace(library.TechnicalRelativePath)) return new List<ProjectCandidate>();
        var technical = new DirectoryInfo(PathRules.Resolve(library.RootPath, library.TechnicalRelativePath));
        if (!technical.Exists) throw new DirectoryNotFoundException("技术工作目录暂时不可用。");
        if ((technical.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("技术工作目录是目录链接，请选择实际资料目录。");
        var candidates = new List<ProjectCandidate>();
        void AddCandidate(FileSystemInfo info, int? containingYear)
        {
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) return;
            var archive = ArchiveName.Match(info.Name);
            var year = containingYear ?? (archive.Success ? int.Parse(archive.Groups["year"].Value) : (int?)null);
            int? month = archive.Success && int.Parse(archive.Groups["year"].Value) == year ? int.Parse(archive.Groups["month"].Value) : null;
            var name = month.HasValue ? info.Name[archive.Length..].TrimStart(' ', '　') : info.Name;
            var types=new List<string>();var prefixEnd=0;
            while(BusinessPrefix.Match(name,prefixEnd) is { Success:true } prefix)
            {
                var type=prefix.Groups["type"].Value.Trim();if(type.Length==0)break;
                if(!types.Contains(type,StringComparer.OrdinalIgnoreCase))types.Add(type);
                prefixEnd=prefix.Index+prefix.Length;
            }
            candidates.Add(new ProjectCandidate(PathRules.Relative(library.RootPath, info.FullName), string.IsNullOrWhiteSpace(name) ? info.Name : name, year, month, info is FileInfo, string.Join(",",types)));
        }
        foreach (var info in technical.EnumerateFileSystemInfos("*", Enumeration))
        {
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            var yearMatch = YearName.Match(info.Name);
            if (info is DirectoryInfo yearDirectory && yearMatch.Success)
            {
                var year = int.Parse(yearMatch.Groups["year"].Value);
                foreach (var child in yearDirectory.EnumerateFileSystemInfos("*", Enumeration)) AddCandidate(child, year);
            }
            else AddCandidate(info, null);
        }
        return candidates.OrderByDescending(p => p.Year).ThenByDescending(p => p.Month).ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<FileEntry> ReadDirectory(LibraryInfo library, string rel, int offset = 0, int limit = 300, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var full = PathRules.Resolve(library.RootPath, rel);
        var directory = new DirectoryInfo(full);
        if (!directory.Exists) throw new DirectoryNotFoundException("目录暂时不可用。");
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("目录链接不在资料库浏览范围内，请打开实际文件夹。");
        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1, 10000);
        var required = (long)offset + limit;
        var comparer = Comparer<FileEntry>.Create((left, right) =>
        {
            var compare = right.IsDirectory.CompareTo(left.IsDirectory);
            if (compare == 0) compare = StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
            if (compare == 0) compare = StringComparer.Ordinal.Compare(left.RelativePath, right.RelativePath);
            return compare;
        });
        var page = new SortedSet<FileEntry>(comparer);
        foreach (var info in directory.EnumerateFileSystemInfos("*", Enumeration))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isDirectory = (info.Attributes & FileAttributes.Directory) != 0;
            long size = 0;
            try { if (!isDirectory) size = ((FileInfo)info).Length; }
            catch (Exception error) when (IsFileError(error)) { /* The entry still remains visible and can be opened externally. */ }
            page.Add(new FileEntry(library.Id, PathRules.Relative(library.RootPath, info.FullName), info.Name, isDirectory, size, FileTimestamps.ReadModifiedUtc(info)));
            if (page.Count > required) page.Remove(page.Max!);
        }
        return page.Skip(offset).Take(limit).ToList();
    }
    private static bool IsFileError(Exception error) => error is IOException or UnauthorizedAccessException or SecurityException;
}

internal static class FileIdentity
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation;
        public System.Runtime.InteropServices.ComTypes.FILETIME Access;
        public System.Runtime.InteropServices.ComTypes.FILETIME Write;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);

    public static string? Read(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (!path.StartsWith(@"\\?\", StringComparison.Ordinal))
            path = path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
        using var handle = CreateFileW(path, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) || info.Links > 1) return null;
        // Creation time prevents recycled NTFS IDs being mistaken for old project files.
        return $"{info.VolumeSerial:X8}:{info.IndexHigh:X8}{info.IndexLow:X8}:{info.Creation.dwHighDateTime:X8}{info.Creation.dwLowDateTime:X8}";
    }
}

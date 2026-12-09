using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WorkLibrary.Core;

/// <summary>All file mutations pass through a library-relative, non-overwriting preflight.</summary>
public sealed class FileOperationService
{
    private readonly string _root;

    public FileOperationService(string rootPath)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        if (!Directory.Exists(_root)) throw new DirectoryNotFoundException("资料库目录不可用。");
        CheckNoReparseAncestors(_root);
    }

    public List<FilePreview> Preview(IReadOnlyList<FileRequest> requests, ConflictPolicy policy)
    {
        var result = new List<FilePreview>(requests.Count);
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var request in requests.Where(r => r.Action is FileAction.Move or FileAction.Rename))
        {
            try { batchSources.Add(PathRules.Resolve(_root, request.SourceRelativePath)); }
            catch (Exception ex) when (IsExpected(ex)) { }
        }
        foreach (var request in requests)
        {
            string source = "", destination = "";
            try
            {
                source = request.Action == FileAction.CreateDirectory ? "" : ResolveChecked(request.SourceRelativePath);
                destination = request.Action == FileAction.Recycle ? "" : ResolveChecked(request.DestinationRelativePath);
                var key = $"{request.Action}\0{source}\0{destination}";
                if (!seen.Add(key))
                {
                    result.Add(new(request, source, destination, false, "跳过：重复选择。"));
                    continue;
                }
                if (request.Action != FileAction.CreateDirectory)
                {
                    if (Equal(source, _root)) throw new IOException("不能对资料库根目录执行文件操作。");
                    if (!Exists(source)) throw new FileNotFoundException("源文件或文件夹不存在。", source);
                }
                if (request.Action != FileAction.Recycle)
                {
                    if (Equal(destination, _root)) throw new IOException("目标不能是资料库根目录。");
                    ValidateDestination(destination);
                    if (request.Action != FileAction.CreateDirectory)
                    {
                        if (Equal(source, destination)) throw new IOException("源位置与目标位置相同。");
                        if (Directory.Exists(source) && IsUnder(destination, source)) throw new IOException("不能把文件夹放入自身或子目录。");
                        if (request.Action is FileAction.Move or FileAction.Rename && batchSources.Contains(destination))
                            throw new IOException("目标也是本批次的源位置，不能执行交换或循环改名，请分批操作。");
                    }
                    if (Exists(destination) || destinations.Contains(destination))
                    {
                        if (policy == ConflictPolicy.Skip)
                        {
                            result.Add(new(request, source, destination, false, "跳过：目标名称已存在。"));
                            continue;
                        }
                        destination = GetUnusedDestination(destination, request.Action == FileAction.CreateDirectory || Directory.Exists(source), destinations);
                    }
                    destinations.Add(destination);
                }
                var normalized = request with
                {
                    SourceRelativePath = source.Length == 0 ? "" : PathRules.Relative(_root, source),
                    DestinationRelativePath = destination.Length == 0 ? "" : PathRules.Relative(_root, destination)
                };
                result.Add(new(normalized, source, destination, true,
                    request.Action == FileAction.Recycle ? "移入 Windows 回收站。" : "可以执行。"));
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                result.Add(new(request, source, destination, false, ex.Message));
            }
        }

        // A containing selected folder already covers its descendants; performing both would
        // fail after a move, or leave surprising extra copies at the destination.
        for (var i = 0; i < result.Count; i++)
        {
            var current = result[i];
            if (!current.CanExecute || current.Request.Action == FileAction.CreateDirectory) continue;
            for (var j = 0; j < result.Count; j++)
            {
                if (i == j) continue;
                var other = result[j];
                if (!other.CanExecute || !Directory.Exists(other.SourceFullPath)) continue;
                if (other.Request.Action == current.Request.Action && !Equal(current.SourceFullPath, other.SourceFullPath) && IsUnder(current.SourceFullPath, other.SourceFullPath))
                {
                    result[i] = current with { CanExecute = false, Message = "跳过：已选择包含此项的上级文件夹。" };
                    break;
                }
            }
        }

        // Disallow mixed destructive actions on one source and destinations that are batch
        // sources. This rules out rename swaps, cycles and deleting a destination beforehand.
        var destructive = result.Where(p => p.CanExecute && p.Request.Action is FileAction.Move or FileAction.Rename or FileAction.Recycle).ToList();
        for (var i = 0; i < result.Count; i++)
        {
            var current = result[i];
            if (!current.CanExecute) continue;
            if (current.SourceFullPath.Length > 0 && destructive.Any(p => !ReferenceEquals(p, current) &&
                (Equal(p.SourceFullPath, current.SourceFullPath) || IsUnder(current.SourceFullPath, p.SourceFullPath) || IsUnder(p.SourceFullPath, current.SourceFullPath))))
            {
                result[i] = current with { CanExecute = false, Message = "同一批次的源位置存在重叠或相互影响，请分批操作。" };
                continue;
            }
            if (current.DestinationFullPath.Length > 0 && destructive.Any(p => IsUnder(current.DestinationFullPath, p.SourceFullPath)))
                result[i] = current with { CanExecute = false, Message = "目标位于本批次将移动、改名或删除的源位置中，请分批操作。" };
        }
        return result;
    }

    public async Task<List<FileResult>> ExecuteAsync(IReadOnlyList<FileRequest> requests, ConflictPolicy policy,
        IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        // Resolve the batch once; execution never silently switches to an unreviewed filename.
        var previews = await Task.Run(() => Preview(requests, policy), CancellationToken.None).ConfigureAwait(false);
        var results = new List<FileResult>(requests.Count);
        for (var i = 0; i < previews.Count; i++)
        {
            var preview = previews[i];
            if (cancellationToken.IsCancellationRequested)
            {
                results.Add(new(preview.Request, false, true, preview.Request.DestinationRelativePath, "已取消，未执行。"));
                progress?.Report(new(i + 1, previews.Count, preview.Request.SourceRelativePath));
                continue;
            }
            if (!preview.CanExecute)
            {
                results.Add(new(preview.Request, false, preview.Message.StartsWith("跳过", StringComparison.Ordinal), preview.Request.DestinationRelativePath, preview.Message));
                progress?.Report(new(i + 1, previews.Count, preview.Request.SourceRelativePath));
                continue;
            }
            progress?.Report(new(i, previews.Count, preview.Request.Action == FileAction.CreateDirectory ? preview.Request.DestinationRelativePath : preview.Request.SourceRelativePath));
            try
            {
                // Repeat all path and collision checks immediately before the actual mutation.
                var checkedItem = Preview([preview.Request], ConflictPolicy.Skip)[0];
                if (!checkedItem.CanExecute)
                {
                    results.Add(new(preview.Request, false, checkedItem.Message.StartsWith("跳过", StringComparison.Ordinal), preview.Request.DestinationRelativePath, checkedItem.Message));
                    continue;
                }
                string message;
                switch (preview.Request.Action)
                {
                    case FileAction.CreateDirectory:
                        await Task.Run(() =>
                        {
                            using var parents = Native.PinDirectories(Path.GetDirectoryName(preview.DestinationFullPath)!);
                            CreateDirectoryExclusive(preview.DestinationFullPath);
                        }, cancellationToken).ConfigureAwait(false);
                        message = "文件夹已创建。";
                        break;
                    case FileAction.Copy:
                        var skipped = await CopyAsync(preview.SourceFullPath, preview.DestinationFullPath, cancellationToken).ConfigureAwait(false);
                        message = skipped == 0 ? "已复制。" : $"已复制；跳过 {skipped} 个目录链接或符号链接。";
                        break;
                    case FileAction.Move:
                    case FileAction.Rename:
                        await MoveAsync(preview.SourceFullPath, preview.DestinationFullPath, cancellationToken).ConfigureAwait(false);
                        message = preview.Request.Action == FileAction.Rename ? "已重命名。" : "已移动。";
                        break;
                    case FileAction.Recycle:
                        await RecycleOnlyAsync(preview.SourceFullPath, cancellationToken).ConfigureAwait(false);
                        message = "已移入 Windows 回收站。";
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(preview.Request.Action));
                }
                results.Add(new(preview.Request, true, false, preview.Request.DestinationRelativePath, message));
            }
            catch (OperationCanceledException ex)
            {
                results.Add(new(preview.Request, false, true, preview.Request.DestinationRelativePath,
                    ex is FileOperationCancellation ? ex.Message : "已取消；当前未完成的副本已尝试清理。"));
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                results.Add(new(preview.Request, false, false, preview.Request.DestinationRelativePath, ex.Message));
            }
            finally
            {
                progress?.Report(new(i + 1, previews.Count, preview.Request.SourceRelativePath));
            }
        }
        return results;
    }

    public static List<FileRequest> BuildRename(IReadOnlyList<FileEntry> entries, string find, string replacement,
        string prefix, string suffix, bool numbered, int start = 1, bool preserveExtensions = true)
    {
        if (numbered && start < 0) throw new ArgumentOutOfRangeException(nameof(start), "编号起点不能小于零。");
        var requests = new List<FileRequest>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var ext = preserveExtensions && !entry.IsDirectory ? Path.GetExtension(entry.Name) : "";
            var stem = ext.Length == 0 ? entry.Name : entry.Name[..^ext.Length];
            if (!string.IsNullOrEmpty(find)) stem = stem.Replace(find, replacement ?? "", StringComparison.OrdinalIgnoreCase);
            var number = numbered ? checked(start + i).ToString("D3") + " " : "";
            var name = prefix + number + stem + suffix + ext;
            PathRules.ValidateName(name);
            var parent = Path.GetDirectoryName(entry.RelativePath) ?? "";
            requests.Add(new(FileAction.Rename, entry.RelativePath, PathRules.NormalizeRelative(Path.Combine(parent, name))));
        }
        return requests;
    }

    private string ResolveChecked(string relative)
    {
        var full = PathRules.Resolve(_root, relative);
        CheckNoReparseAncestors(full);
        return full;
    }

    private void ValidateDestination(string destination)
    {
        var relative = Path.GetRelativePath(_root, destination);
        foreach (var name in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) PathRules.ValidateName(name);
        var parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent)) throw new DirectoryNotFoundException("目标上级文件夹不存在，请先创建。");
        CheckNoReparseAncestors(parent);
    }

    private static void CheckNoReparseAncestors(string fullPath)
    {
        for (var current = fullPath; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("目录链接或符号链接不能用于文件操作，以免越过资料库边界。");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
    private static bool Equal(string a, string b) => string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    private static bool IsUnder(string child, string parent) => Equal(child, parent) || child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    private static bool IsExpected(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or Win32Exception or COMException or InvalidOperationException;

    private static string GetUnusedDestination(string path, bool directory, HashSet<string> reserved)
    {
        var parent = Path.GetDirectoryName(path)!;
        var name = Path.GetFileName(path);
        var ext = directory ? "" : Path.GetExtension(name);
        var stem = ext.Length == 0 ? name : name[..^ext.Length];
        for (var i = 1; ; i++)
        {
            var candidate = Path.Combine(parent, $"{stem} (副本 {i}){ext}");
            if (!Exists(candidate) && !reserved.Contains(candidate)) return candidate;
        }
    }

    private static void CreateDirectoryExclusive(string path)
    {
        if (!Native.CreateDirectory(path, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法创建文件夹；目标可能已存在或无写入权限。");
    }

    private sealed record CopyNode(string Path, bool Directory, string Identity);

    private async Task<int> CopyAsync(string source, string destination, CancellationToken token)
    {
        var created = new List<CopyNode>();
        try
        {
            return await CopyRecursiveAsync(source, destination, created, token).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            // Delete only this operation's exclusive creations, never a pre-existing target
            // or unrecognized file later inserted by another program. Never recursive delete.
            for (var i = created.Count - 1; i >= 0; i--)
            {
                var node = created[i];
                try
                {
                    CheckNoReparseAncestors(node.Path);
                    if (!Exists(node.Path) || node.Identity.Length == 0 || Native.Identity(node.Path, node.Directory) != node.Identity) continue;
                    if (node.Directory) Directory.Delete(node.Path, false);
                    else
                    {
                        var attributes = File.GetAttributes(node.Path);
                        if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(node.Path, attributes & ~FileAttributes.ReadOnly);
                        File.Delete(node.Path);
                    }
                }
                catch (Exception ex) when (IsExpected(ex)) { }
            }
            // A locked partial copy or a new foreign child can prevent cleanup. Surface the
            // retained location rather than suggesting that rollback was complete.
            var retained = false;
            try { retained = Exists(destination); }
            catch (Exception ex) when (IsExpected(ex)) { retained = true; }
            if (retained)
            {
                var detail = $"当前副本未完全清理，请检查：{destination}。源资料未删除。";
                if (error is OperationCanceledException) throw new FileOperationCancellation("已取消；" + detail, token);
                throw new IOException(error.Message + " " + detail, error);
            }
            throw;
        }
    }

    private async Task<int> CopyRecursiveAsync(string source, string destination, List<CopyNode> created, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CheckNoReparseAncestors(source);
        CheckNoReparseAncestors(destination);
        var attributes = File.GetAttributes(source);
        // Keep parent directories from being replaced by links while a copy is opening paths.
        using var sourceParents = Native.PinDirectories((attributes & FileAttributes.Directory) != 0 ? source : Path.GetDirectoryName(source)!);
        using var destinationParents = Native.PinDirectories(Path.GetDirectoryName(destination)!);
        if ((attributes & FileAttributes.Directory) == 0)
        {
            await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            CheckNoReparseAncestors(source);
            await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                created.Add(new(destination, false, Native.Identity(output.SafeFileHandle)));
                await input.CopyToAsync(output, 1024 * 1024, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
                // Update the exclusively owned handle, not a path that could be replaced
                // between stream close and metadata writes by another program.
                File.SetCreationTimeUtc(output.SafeFileHandle, File.GetCreationTimeUtc(input.SafeFileHandle));
                File.SetLastWriteTimeUtc(output.SafeFileHandle, File.GetLastWriteTimeUtc(input.SafeFileHandle));
                File.SetAttributes(output.SafeFileHandle, attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System |
                    FileAttributes.Archive | FileAttributes.Normal | FileAttributes.NotContentIndexed | FileAttributes.Temporary));
            }
            return 0;
        }
        CreateDirectoryExclusive(destination);
        created.Add(new(destination, true, Native.Identity(destination, true)));
        using var destinationFolder = Native.PinDirectories(destination);
        var skipped = 0;
        foreach (var item in Directory.EnumerateFileSystemEntries(source))
        {
            token.ThrowIfCancellationRequested();
            CheckNoReparseAncestors(source);
            if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
            skipped += await CopyRecursiveAsync(item, Path.Combine(destination, Path.GetFileName(item)), created, token).ConfigureAwait(false);
        }
        Directory.SetCreationTimeUtc(destination, Directory.GetCreationTimeUtc(source));
        Directory.SetLastWriteTimeUtc(destination, Directory.GetLastWriteTimeUtc(source));
        return skipped;
    }

    private async Task MoveAsync(string source, string destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CheckNoReparseAncestors(source);
        CheckNoReparseAncestors(destination);
        // MoveFileEx without MOVEFILE_COPY_ALLOWED/REPLACE_EXISTING is atomic on a volume
        // and cannot overwrite an item that appeared after the preview.
        if (Native.MoveFile(source, destination, 0)) return;
        var error = Marshal.GetLastWin32Error();
        if (error != 17) throw new Win32Exception(error, "移动未完成；源文件仍在原位置。");

        var before = await Task.Run(() => Snapshot(source, token), token).ConfigureAwait(false);
        var skipped = await CopyAsync(source, destination, token).ConfigureAwait(false);
        if (skipped > 0) throw new IOException("副本已保留，但源目录含有链接，未删除源目录。");
        List<SnapshotNode> after;
        try { after = await Task.Run(() => Snapshot(source, token), token).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw new FileOperationCancellation("已取消；副本已完整保留，源资料未删除。", token); }
        if (!before.SequenceEqual(after)) throw new IOException("副本已保留，但源资料在复制时发生变化，未删除源资料。");

        // Cross-volume deletion starts only after complete copy and snapshot verification.
        // Explicit items + non-recursive directory deletes protect newly arrived source files.
        try
        {
            foreach (var item in before.OrderByDescending(p => p.Relative.Length))
            {
                var path = item.Relative.Length == 0 ? source : Path.Combine(source, item.Relative);
                CheckNoReparseAncestors(path);
                if (Native.Identity(path, item.Directory) != item.Identity) throw new IOException("源资料被替换，已停止清理源位置。");
                if (item.Directory) Directory.Delete(path, false);
                else File.Delete(path);
            }
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            throw new IOException("副本完整保留；部分源资料清理失败，请核对两处目录。" + ex.Message, ex);
        }
    }

    private sealed record SnapshotNode(string Relative, bool Directory, long Length, long Modified, string Identity);
    private sealed class FileOperationCancellation(string message, CancellationToken token) : OperationCanceledException(message, token);
    private static List<SnapshotNode> Snapshot(string source, CancellationToken token)
    {
        var list = new List<SnapshotNode>();
        var stack = new Stack<string>();
        stack.Push(source);
        while (stack.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var path = stack.Pop();
            CheckNoReparseAncestors(path);
            var directory = Directory.Exists(path);
            var info = directory ? (FileSystemInfo)new DirectoryInfo(path) : new FileInfo(path);
            var identity = Native.Identity(path, directory);
            if (identity.Length == 0) throw new IOException("无法核对源资料身份，已停止跨卷移动。");
            list.Add(new(Equal(path, source) ? "" : Path.GetRelativePath(source, path), directory,
                directory ? 0 : ((FileInfo)info).Length, info.LastWriteTimeUtc.Ticks, identity));
            if (directory)
                foreach (var item in Directory.EnumerateFileSystemEntries(path)) stack.Push(item);
        }
        return list.OrderBy(p => p.Relative, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static Task RecycleOnlyAsync(string source, CancellationToken token)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            IFileOperation? operation = null;
            IShellItem? item = null;
            try
            {
                token.ThrowIfCancellationRequested();
                CheckNoReparseAncestors(source);
                var drive = new DriveInfo(Path.GetPathRoot(source)!);
                if (drive.DriveType != DriveType.Fixed) throw new IOException("此位置不支持本软件的回收站删除；原资料已保留。");
                operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"))!)!;
                // No Yes-to-All flag. Early failure never converts a refused recycle into a
                // permanent delete, and the sink rejects any delete lacking recycle intent.
                Marshal.ThrowExceptionForHR(operation.SetOperationFlags(0x00080000 | 0x20000000 | 0x00100000 | 0x00000400 | 0x00000004 | 0x00004000));
                var iid = typeof(IShellItem).GUID;
                Marshal.ThrowExceptionForHR(Native.SHCreateItemFromParsingName(source, IntPtr.Zero, ref iid, out item));
                var sink = new RecycleSink(token);
                Marshal.ThrowExceptionForHR(operation.DeleteItem(item, sink));
                var performed = operation.PerformOperations();
                var abortedResult = operation.GetAnyOperationsAborted(out var aborted);
                // A cancellation arriving after the shell committed the recycle cannot undo
                // it. Record that completed item as success, then cancel the remaining batch.
                if (sink.Recycled && sink.ItemResult >= 0 && !Exists(source))
                {
                    completion.TrySetResult();
                    return;
                }
                if (sink.Cancelled || token.IsCancellationRequested && !sink.Recycled) throw new OperationCanceledException(token);
                if (performed < 0) Marshal.ThrowExceptionForHR(performed);
                if (abortedResult < 0) Marshal.ThrowExceptionForHR(abortedResult);
                if (aborted || !sink.Recycled || sink.ItemResult < 0 || Exists(source))
                    throw new IOException("未能确认资料已进入回收站；操作停止，请核对原位置。" + (sink.ItemResult < 0 ? $" (0x{sink.ItemResult:X8})" : ""));
                completion.TrySetResult();
            }
            catch (OperationCanceledException) { completion.TrySetCanceled(token.IsCancellationRequested ? token : new CancellationToken(true)); }
            catch (Exception ex) { completion.TrySetException(ex); }
            finally
            {
                if (item is not null) Marshal.FinalReleaseComObject(item);
                if (operation is not null) Marshal.FinalReleaseComObject(operation);
            }
        }) { IsBackground = true, Name = "WorkLibrary recycle" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static class Native
    {
        [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreateDirectoryNative(string path, IntPtr security);
        [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] private static extern bool MoveFileNative(string source, string destination, uint flags);
        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation info);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        internal static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);
        [StructLayout(LayoutKind.Sequential)]
        private struct ByHandleFileInformation
        {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }
        internal static bool CreateDirectory(string path, IntPtr security) => CreateDirectoryNative(ExtendedPath(path), security);
        internal static bool MoveFile(string source, string destination, uint flags) => MoveFileNative(ExtendedPath(source), ExtendedPath(destination), flags);
        private static string ExtendedPath(string path) => path.StartsWith("\\\\?\\", StringComparison.Ordinal) ? path : path.StartsWith("\\\\", StringComparison.Ordinal) ? "\\\\?\\UNC\\" + path[2..] : "\\\\?\\" + path;
        internal static string Identity(SafeFileHandle handle) => GetFileInformationByHandle(handle, out var info) ? $"{info.Volume:X8}:{info.IndexHigh:X8}{info.IndexLow:X8}" : "";
        internal static string Identity(string path, bool directory)
        {
            using var handle = CreateFile(ExtendedPath(path), 0x80, 7, IntPtr.Zero, 3, directory ? 0x02000000u : 0u, IntPtr.Zero);
            return handle.IsInvalid ? "" : Identity(handle);
        }

        internal static IDisposable PinDirectories(string directory)
        {
            var pins = new DirectoryPins();
            try
            {
                for (var current = directory; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
                {
                    // OPEN_REPARSE_POINT observes a link itself rather than following it.
                    var handle = CreateFile(ExtendedPath(current), 0x80, 3, IntPtr.Zero, 3, 0x02000000u | 0x00200000u, IntPtr.Zero);
                    if (handle.IsInvalid)
                    {
                        var error = Marshal.GetLastWin32Error();
                        handle.Dispose();
                        throw new Win32Exception(error, "无法锁定目录位置，文件操作已停止。");
                    }
                    pins.Handles.Add(handle);
                    if (!GetFileInformationByHandle(handle, out var info) || (info.Attributes & (uint)FileAttributes.ReparsePoint) != 0)
                        throw new IOException("目录位置包含链接，文件操作已停止。");
                }
                return pins;
            }
            catch { pins.Dispose(); throw; }
        }

        private sealed class DirectoryPins : IDisposable
        {
            internal List<SafeFileHandle> Handles { get; } = [];
            public void Dispose() { foreach (var handle in Handles) handle.Dispose(); }
        }
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint type, out IntPtr name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(IFileOperationProgressSink sink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOperationFlags(uint flags);
        [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        [PreserveSig] int SetProgressDialog(IntPtr dialog);
        [PreserveSig] int SetProperties(IntPtr properties);
        [PreserveSig] int SetOwnerWindow(uint window);
        [PreserveSig] int ApplyPropertiesToItem(IShellItem item);
        [PreserveSig] int ApplyPropertiesToItems([MarshalAs(UnmanagedType.IUnknown)] object items);
        [PreserveSig] int RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink sink);
        [PreserveSig] int RenameItems([MarshalAs(UnmanagedType.IUnknown)] object items, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink sink);
        [PreserveSig] int MoveItems([MarshalAs(UnmanagedType.IUnknown)] object items, IShellItem destination);
        [PreserveSig] int CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink sink);
        [PreserveSig] int CopyItems([MarshalAs(UnmanagedType.IUnknown)] object items, IShellItem destination);
        [PreserveSig] int DeleteItem(IShellItem item, IFileOperationProgressSink sink);
        [PreserveSig] int DeleteItems([MarshalAs(UnmanagedType.IUnknown)] object items);
        [PreserveSig] int NewItem(IShellItem destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string template, IFileOperationProgressSink sink);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown), ComVisible(true)]
    private interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        [PreserveSig] int PreMoveItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostMoveItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        [PreserveSig] int PreCopyItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostCopyItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        [PreserveSig] int PreDeleteItem(uint flags, IShellItem item);
        [PreserveSig] int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created);
        [PreserveSig] int PreNewItem(uint flags, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostNewItem(uint flags, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string template, uint attributes, int result, IShellItem? created);
        [PreserveSig] int UpdateProgress(uint total, uint completed);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class RecycleSink(CancellationToken token) : IFileOperationProgressSink
    {
        private const int Abort = unchecked((int)0x80004004);
        public bool Recycled { get; private set; }
        public bool Cancelled { get; private set; }
        public int ItemResult { get; private set; } = Abort;
        private int Check() { if (!token.IsCancellationRequested) return 0; Cancelled = true; return Abort; }
        public int StartOperations() => Check();
        public int FinishOperations(int result) => 0;
        public int PreDeleteItem(uint flags, IShellItem item) => (flags & 0x80) == 0 ? Abort : Check();
        public int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created)
        {
            ItemResult = result;
            Recycled = result >= 0 && created is not null;
            return Recycled ? 0 : Abort;
        }
        public int UpdateProgress(uint total, uint completed) => Check();
        public int PreRenameItem(uint flags, IShellItem item, string name) => Abort;
        public int PostRenameItem(uint flags, IShellItem item, string name, int result, IShellItem? created) => 0;
        public int PreMoveItem(uint flags, IShellItem item, IShellItem destination, string name) => Abort;
        public int PostMoveItem(uint flags, IShellItem item, IShellItem destination, string name, int result, IShellItem? created) => 0;
        public int PreCopyItem(uint flags, IShellItem item, IShellItem destination, string name) => Abort;
        public int PostCopyItem(uint flags, IShellItem item, IShellItem destination, string name, int result, IShellItem? created) => 0;
        public int PreNewItem(uint flags, IShellItem destination, string name) => Abort;
        public int PostNewItem(uint flags, IShellItem destination, string name, string template, uint attributes, int result, IShellItem? created) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }
}

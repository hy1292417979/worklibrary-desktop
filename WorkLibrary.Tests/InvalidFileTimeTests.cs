using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using WorkLibrary.Core;

internal static class InvalidFileTimeTests
{
    public static async Task Run(string directory, Action<bool, string> check)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("此回归测试需要真实 Windows 文件系统。");
        var root = Path.Combine(directory, "异常时间资料库");
        Directory.CreateDirectory(root);
        const string badFile = "异常时间资料.txt";
        const string normalFile = "正常时间资料.txt";
        const string badFolder = "异常时间项目";
        var badChild = Path.Combine(badFolder, "异常时间成果.txt");
        var normalChild = Path.Combine(badFolder, "正常时间成果.txt");
        var normalTimestamp = new DateTime(2026, 10, 7, 8, 9, 10, DateTimeKind.Utc);
        string Full(string relative) => PathRules.Resolve(root, relative);
        var bodies = new Dictionary<string, string>();
        var rawTimes = new Dictionary<string, long>();
        void Put(string relative)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
            var body = "invalid FILETIME regression fixture: " + relative;
            File.WriteAllText(Full(relative), body);
            bodies.Add(relative, body);
        }
        void Invalid(string relative, long value)
        {
            WriteTime(Full(relative), value);
            rawTimes[relative] = ReadTime(Full(relative));
            check(rawTimes[relative] == value, "原生测试文件时间必须按指定值写入：" + relative);
        }
        void Unknown(FileEntry entry, string context)
        {
            check(entry.ModifiedUtc == DateTime.MinValue && entry.ModifiedText == "—" && !entry.Missing,
                context + "：异常时间必须显示未知，条目可用且不能误判缺失。");
        }
        void Normal(FileEntry entry, string context)
        {
            check(entry.ModifiedUtc == normalTimestamp && entry.ModifiedText == normalTimestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm") && !entry.Missing,
                context + "：正常时间及本地显示格式必须保持正确。");
        }
        foreach (var relative in new[] { badFile, normalFile, badChild, normalChild }) Put(relative);
        File.SetLastWriteTimeUtc(Full(normalFile), normalTimestamp);
        File.SetLastWriteTimeUtc(Full(normalChild), normalTimestamp);
        rawTimes[normalFile] = ReadTime(Full(normalFile));
        rawTimes[normalChild] = ReadTime(Full(normalChild));
        Invalid(badFile, long.MaxValue - 1);
        Invalid(badChild, DateTime.MaxValue.ToFileTimeUtc() + 10_000_000);
        // Set directory times after children are created, since adding children changes directory metadata.
        Invalid(badFolder, long.MaxValue - 2);
        Invalid("", long.MaxValue - 3);
        check(ThrowsInvalidTime(() => new FileInfo(Full(badFile)).LastWriteTimeUtc), "真实文件应复现截图中的 fileTime 超出范围错误。");
        check(ThrowsInvalidTime(() => new DirectoryInfo(Full(badFolder)).LastWriteTimeUtc), "真实目录应复现同样的 fileTime 超出范围错误。");

        var database = Path.Combine(directory, "management", "worklibrary.sqlite");
        string libraryId, projectId, categoryId, fileProjectId;
        using (var store = new WorkspaceStore(database))
        {
            var library = store.AddLibrary(root); libraryId = library.Id;
            var index = new IndexService(store);
            var entries = IndexService.ReadDirectory(library, "");
            check(entries.Count == 3, "实际目录浏览必须保留全部异常时间文件和目录。");
            Unknown(entries.Single(e => e.RelativePath == badFile), "浏览异常文件");
            Unknown(entries.Single(e => e.RelativePath == badFolder), "浏览异常目录");
            Normal(entries.Single(e => e.RelativePath == normalFile), "浏览正常文件");
            var children = IndexService.ReadDirectory(library, badFolder);
            check(children.Count == 2, "打开异常时间目录必须保留其子文件。");
            Unknown(children.Single(e => e.RelativePath == badChild), "浏览目录内异常文件");
            Normal(children.Single(e => e.RelativePath == normalChild), "浏览目录内正常文件");

            // Saving favorites before any scan exercises live path resolution and identity capture.
            foreach (var relative in new[] { badFile, badFolder, badChild, normalFile, "" })
                store.SaveMetadata(new EntryMetadata(library.Id, relative, "保留标签", "保留备注", true));
            void Favorites(string context)
            {
                var favorites = store.ListFavorites(library.Id);
                check(favorites.Count == 5 && favorites.All(e => !e.Missing), context + "：异常时间收藏不能变为缺失。");
                foreach (var relative in new[] { badFile, badFolder, badChild, "" })
                    Unknown(favorites.Single(e => e.RelativePath == relative), context + "收藏 " + relative);
                Normal(favorites.Single(e => e.RelativePath == normalFile), context + "正常收藏");
                check(favorites.Single(e => e.RelativePath == badFile).Length == new FileInfo(Full(badFile)).Length,
                    context + "：异常时间文件大小仍应读取正确。");
                check(favorites.Single(e => e.RelativePath == badFolder).IsDirectory && favorites.Single(e => e.RelativePath == "").IsDirectory,
                    context + "：异常时间目录和根目录的真实类型必须保留。");
            }
            Favorites("未扫描");
            projectId = Guid.NewGuid().ToString("N");
            fileProjectId = Guid.NewGuid().ToString("N");
            store.SaveProject(new ProjectInfo(projectId, library.Id, badFolder, "异常时间项目", 2026, 10,
                "管线探测", "进行中", "测试客户", Notes: "项目保留备注"));
            store.SaveProject(new ProjectInfo(fileProjectId, library.Id, badFile, "异常时间文件项目", 2026, 10,
                "联合测绘", Notes: "文件项目保留备注", IsFile: true));
            categoryId = store.GetCategories(projectId).First().Id;
            store.AddLink(categoryId, badChild);
            store.AddLink(categoryId, normalChild);
            void Management(string context)
            {
                var project = store.GetProjects(library.Id).Single(p => p.Id == projectId);
                check(!project.Missing && project.Types == "管线探测" && project.Customer == "测试客户" && project.Notes == "项目保留备注",
                    context + "：目录项目及分类信息不能丢失或误判缺失。");
                var fileProject = store.GetProjects(library.Id).Single(p => p.Id == fileProjectId);
                check(!fileProject.Missing && fileProject.IsFile && fileProject.Notes == "文件项目保留备注",
                    context + "：异常时间文件项目必须保留。");
                check(store.GetLinks(categoryId).Select(l => l.RelativePath).Order().SequenceEqual(new[] { badChild, normalChild }.Order()),
                    context + "：虚拟分类关联必须保留。");
                check(store.GetMetadata(library.Id, badChild) is { Favorite: true, Tags: "保留标签", Notes: "保留备注" },
                    context + "：收藏标签备注必须保留。");
            }

            var scan = await index.ScanAsync(library, null, CancellationToken.None);
            check(!scan.Cancelled && scan.Errors.Count == 0 && scan.Processed == 5, "全库扫描应完成，异常目录的全部子项也必须建立索引。");
            var indexed = store.SearchEntries(library.Id, "");
            check(indexed.Count == 5 && indexed.All(e => !e.Missing), "全库索引不得跳过异常时间条目。");
            foreach (var relative in new[] { badFile, badFolder, badChild })
                Unknown(indexed.Single(e => e.RelativePath == relative), "全库索引 " + relative);
            Normal(indexed.Single(e => e.RelativePath == normalChild), "全库正常索引");
            Favorites("全库扫描后");
            Management("全库扫描后");

            const string addedFolder = "新增异常时间目录";
            var addedChild = Path.Combine(addedFolder, "新增异常时间资料.txt");
            Put(addedChild);
            Invalid(addedChild, long.MaxValue - 4);
            Invalid(addedFolder, long.MaxValue - 5);
            // Adding the folder changes the root time; restore the test's abnormal root value.
            Invalid("", long.MaxValue - 3);
            var refresh = await index.RefreshAsync(library, [badFile, badFolder, addedFolder], null, CancellationToken.None);
            check(!refresh.Cancelled && refresh.Errors.Count == 0 && refresh.Processed == 6,
                "增量刷新必须读取已索引异常时间条目并递归读取新增异常时间目录。");
            indexed = store.SearchEntries(library.Id, "");
            check(indexed.Count == 7 && indexed.All(e => !e.Missing), "增量刷新不能把异常目录内仍存在的条目标记缺失。");
            foreach (var relative in new[] { badFile, badFolder, badChild, addedFolder, addedChild })
                Unknown(indexed.Single(e => e.RelativePath == relative), "增量索引 " + relative);
            Normal(indexed.Single(e => e.RelativePath == normalChild), "增量正常索引");
            Favorites("增量刷新后");
            Management("增量刷新后");

            // An existing valid entry becoming invalid must not retain a stale displayed date.
            WriteTime(Full(normalFile), long.MaxValue - 6);
            var becameInvalid = await index.RefreshAsync(library, [normalFile], null, CancellationToken.None);
            check(!becameInvalid.Cancelled && becameInvalid.Errors.Count == 0 && becameInvalid.Processed == 1,
                "已有正常时间文件变为异常时间时，增量刷新应成功。");
            Unknown(store.ListEntries(library.Id, "").Single(e => e.RelativePath == normalFile), "正常时间变异常后的索引");
            Unknown(store.ListFavorites(library.Id).Single(e => e.RelativePath == normalFile), "正常时间变异常后的收藏");
            File.SetLastWriteTimeUtc(Full(normalFile), normalTimestamp);
            await index.RefreshAsync(library, [normalFile], null, CancellationToken.None);
            Normal(store.ListEntries(library.Id, "").Single(e => e.RelativePath == normalFile), "恢复正常时间后的索引");
        }

        using (var reopened = new WorkspaceStore(database))
        {
            var library = reopened.ListLibraries().Single();
            check(library.Id == libraryId, "异常时间测试库应正常重新打开。");
            var favorites = reopened.ListFavorites(library.Id);
            check(favorites.Count == 5 && favorites.All(e => !e.Missing), "重启后收藏应保持可用且不丢失。");
            foreach (var relative in new[] { badFile, badFolder, badChild, "" })
                Unknown(favorites.Single(e => e.RelativePath == relative), "重启后收藏 " + relative);
            Normal(favorites.Single(e => e.RelativePath == normalFile), "重启后正常收藏");
            check(reopened.GetProjects(library.Id).Count == 2 && reopened.GetProjects(library.Id).All(p => !p.Missing),
                "重启后异常时间文件与目录项目不应被误判缺失。");
            check(reopened.GetLinks(categoryId).Count == 2 && reopened.GetCategories(projectId).Count == 4,
                "重启后项目虚拟分类及关联必须保留。");
            check(reopened.GetProjects(library.Id).Single(p => p.Id == fileProjectId).IsFile,
                "重启后异常时间文件项目类型不能丢失。");
        }
        foreach (var pair in rawTimes)
            check(ReadTime(Full(pair.Key)) == pair.Value, "浏览、扫描、刷新、收藏不得改变原始 NTFS 修改时间：" + pair.Key);
        foreach (var pair in bodies)
            check(File.ReadAllText(Full(pair.Key)) == pair.Value, "浏览、扫描、刷新、收藏不得修改测试资料正文：" + pair.Key);
    }

    private static bool ThrowsInvalidTime(Func<DateTime> read)
    {
        try { _ = read(); return false; }
        catch (ArgumentOutOfRangeException error) when (error.ParamName == "fileTime")
        {
            Console.WriteLine("REPRO真实NTFS: " + error.Message);
            return true;
        }
    }

    private static void WriteTime(string path, long value)
    {
        using var handle = CreateFileW(path, 0x100, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), "不能打开测试副本设置文件时间。");
        var time = new NativeFileTime { Low = (uint)value, High = (uint)((ulong)value >> 32) };
        if (!SetFileTime(handle, IntPtr.Zero, IntPtr.Zero, ref time))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "不能给测试副本设置异常文件时间。");
    }

    private static long ReadTime(string path)
    {
        using var handle = CreateFileW(path, 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileTime(handle, IntPtr.Zero, IntPtr.Zero, out var time))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "不能读取测试副本的原生文件时间。");
        return (long)(((ulong)time.High << 32) | time.Low);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFileTime { public uint Low, High; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileTime(SafeFileHandle handle, IntPtr creation, IntPtr access, ref NativeFileTime write);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileTime(SafeFileHandle handle, IntPtr creation, IntPtr access, out NativeFileTime write);
}

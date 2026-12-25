using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace WorkLibrary.Setup;

internal static class ApplicationUpdate
{
    private const string Launcher = "WorkLibrary.App.exe";

    internal static void Apply(string executable, bool installed)
    {
        if (!Path.IsPathFullyQualified(executable) ||
            !string.Equals(Path.GetFileName(executable), Launcher, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请传入正在更新的工作资料管理主程序完整路径。");
        executable = Path.GetFullPath(executable);
        var root = Path.GetDirectoryName(executable)!;
        var defaultRoot = Path.Combine(SetupForm.ProductRoot, "Application");
        if (installed != root.Equals(defaultRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("软件位置与发行线不匹配。");

        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())));
        using var mutex = new Mutex(true, @"Local\WorkLibrary.Update." + id, out var acquired);
        if (!acquired) throw new IOException("该目录正在更新。");
        try
        {
            CheckTarget(root, executable);
            var current = FileVersionInfo.GetVersionInfo(executable);
            if (current.ProductName != "工作资料管理" ||
                !string.Equals(current.OriginalFilename, "WorkLibrary.App.dll", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("目标文件不是工作资料管理主程序。");
            if (!Version.TryParse(current.FileVersion, out var version)) throw new InvalidDataException("无法读取当前版本。");
            if (version > typeof(ApplicationUpdate).Assembly.GetName().Version!) throw new InvalidDataException("目标已安装较新的版本。");
            using (var exclusive = new FileStream(executable, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            UpdateFiles(root);
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static void UpdateFiles(string root)
    {
        var transaction = Path.Combine(root, ".worklibrary-update-" + Guid.NewGuid().ToString("N"));
        var staged = Path.Combine(transaction, "new");
        var backups = Path.Combine(transaction, "previous");
        Directory.CreateDirectory(staged);
        var changed = new Stack<(string Target, string? Backup)>();
        bool keepBackups = false;
        try
        {
            SetupForm.ExtractPayload(staged);
            // Commit the launcher last, so a retry can finish an interrupted update.
            var files = Directory.GetFiles(staged, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(staged, file))
                .OrderBy(file => file.Equals(Launcher, StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach (var relative in files)
            {
                var target = Path.Combine(root, relative);
                CheckTarget(root, target);
                var source = Path.Combine(staged, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target))
                {
                    var backup = Path.Combine(backups, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Replace(source, target, backup);
                    changed.Push((target, backup));
                }
                else
                {
                    File.Move(source, target);
                    changed.Push((target, null));
                }
            }
        }
        catch
        {
            keepBackups = true;
            while (changed.TryPop(out var file))
            {
                if (file.Backup == null) File.Delete(file.Target);
                else File.Replace(file.Backup, file.Target, null);
            }
            keepBackups = false;
            throw;
        }
        finally
        {
            if (!keepBackups) Directory.Delete(transaction, recursive: true);
        }
    }

    private static void CheckTarget(string root, string file)
    {
        for (var path = file; ; path = Path.GetDirectoryName(path)!)
        {
            // GetAttributes also identifies dangling links, which Exists can miss.
            try
            {
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("更新目标包含文件系统链接：" + path);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (path.Equals(root, StringComparison.OrdinalIgnoreCase)) break;
        }
    }
}

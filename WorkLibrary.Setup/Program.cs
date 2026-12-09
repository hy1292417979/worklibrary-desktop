using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;

namespace WorkLibrary.Setup;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--verify-payload")
        {
            try { SetupForm.VerifyPayload(args[1]); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if ((args.Length == 2 && args[0] == "--update-portable") || (args.Length == 1 && args[0] == "--update-installed"))
        {
            try
            {
                var installed = args[0] == "--update-installed";
                var executable = installed ? Path.Combine(SetupForm.ProductRoot, "Application", "WorkLibrary.App.exe") : args[1];
                ApplicationUpdate.Apply(executable, installed);
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.Message);
                try
                {
                    Directory.CreateDirectory(SetupForm.ProductRoot);
                    File.AppendAllText(Path.Combine(SetupForm.ProductRoot, "update-errors.log"), $"{DateTime.Now:g} {error}{Environment.NewLine}");
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                return 1;
            }
        }
        if (args.Length > 0) return 2;
        ApplicationConfiguration.Initialize();
        Application.Run(new SetupForm());
        return 0;
    }
}

internal sealed class SetupForm : Form
{
    internal static string ProductRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WorkLibrary");
    private readonly string productRoot = ProductRoot;
    private readonly Label status = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee, Visible = false };
    private readonly CheckBox launch = new() { Text = "安装完成后打开软件", Checked = true, AutoSize = true };
    private readonly Button install = new() { Text = "安装", Width = 105, Height = 36 };
    private readonly Button close = new() { Text = "关闭", Width = 90, Height = 36 };
    private bool installing;
    private bool installed;

    public SetupForm()
    {
        Text = "工作资料管理 · 安装";
        using(var iconStream=Assembly.GetExecutingAssembly().GetManifestResourceStream("WorkLibrary.Setup.App.ico"))
        {
            if(iconStream is not null)Icon=new System.Drawing.Icon(iconStream,32,32);
        }
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(560, 300);
        MinimumSize = MaximumSize = Size;
        MaximizeBox = false;
        Font = new Font("Microsoft YaHei UI", 10);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), RowCount = 6, ColumnCount = 1 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 65));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
        layout.Controls.Add(new Label { Text = "工作资料管理", Font = new Font(Font.FontFamily, 17, FontStyle.Bold), AutoSize = true }, 0, 0);
        layout.Controls.Add(new Label { Text = "安装到当前用户，无需管理员权限。\n首次启动后，在软件中选择你的工作资料文件夹。", AutoSize = true }, 0, 1);
        status.Text = "安装位置：\n" + Path.Combine(productRoot, "Application");
        layout.Controls.Add(status, 0, 2);
        layout.Controls.Add(progress, 0, 3);
        layout.Controls.Add(launch, 0, 4);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        actions.Controls.Add(close);
        actions.Controls.Add(install);
        layout.Controls.Add(actions, 0, 5);
        Controls.Add(layout);
        install.Click += async (_, _) => await InstallAsync();
        close.Click += (_, _) => Close();
        FormClosing += (_, e) => { if (installing) e.Cancel = true; };
    }

    private async Task InstallAsync()
    {
        if (installed) { OpenApplication(); return; }
        installing = true;
        install.Enabled = close.Enabled = launch.Enabled = false;
        progress.Visible = true;
        status.Text = "正在检查并安装，请稍候……";
        try
        {
            var result = await Task.Run(InstallPayload);
            installed = true;
            install.Text = "打开软件";
            status.Text = "安装完成。" + (result is null ? "\n已创建桌面快捷方式。" : "\n" + result);
            if (launch.Checked) OpenApplication();
        }
        catch (Exception error)
        {
            status.Text = "安装未完成：\n" + error.Message;
            MessageBox.Show(this, error.Message, "安装未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            installing = false;
            install.Enabled = close.Enabled = launch.Enabled = true;
            progress.Visible = false;
        }
    }

    private string? InstallPayload()
    {
        var applicationDirectory = Path.GetFullPath(Path.Combine(productRoot, "Application"));
        var executablePath = Path.Combine(applicationDirectory, "WorkLibrary.App.exe");
        if (File.Exists(executablePath))
        {
            ApplicationUpdate.Apply(executablePath, installed: true);
            return InstallShortcut(executablePath);
        }
        foreach (var process in Process.GetProcessesByName("WorkLibrary.App"))
        {
            using (process)
            {
                string? executable;
                try { executable = process.MainModule?.FileName; }
                catch { throw new InvalidOperationException("检测到工作资料管理正在运行，请关闭软件后重新安装。"); }
                if (executable is not null && IsInside(executable, applicationDirectory))
                    throw new InvalidOperationException("工作资料管理正在运行，请关闭软件后再点击安装。");
            }
        }
        Directory.CreateDirectory(productRoot);
        var staging = Path.GetFullPath(Path.Combine(productRoot, ".setup-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(staging);
        ExtractPayload(staging);
        string? previous = null;
        try
        {
            if (Directory.Exists(applicationDirectory))
            {
                previous = Path.Combine(productRoot, ".previous-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]);
                Directory.Move(applicationDirectory, previous);
            }
            Directory.Move(staging, applicationDirectory);
        }
        catch
        {
            if (previous is not null && !Directory.Exists(applicationDirectory) && Directory.Exists(previous)) Directory.Move(previous, applicationDirectory);
            throw;
        }
        return InstallShortcut(executablePath);
    }

    private static string? InstallShortcut(string executable)
    {
        try { CreateShortcut(executable); }
        catch { return "桌面快捷方式未能创建，可从安装位置打开 WorkLibrary.App.exe。"; }
        return null;
    }

    internal static void VerifyPayload(string target)
    {
        var destination = Path.GetFullPath(target);
        if (destination.Equals(Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("测试解压目录不能为磁盘根目录。");
        if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any()) throw new IOException("测试解压目录必须不存在或为空。");
        Directory.CreateDirectory(destination);
        ExtractPayload(destination);
        File.WriteAllText(Path.Combine(destination, "payload-verification.txt"), "Embedded installer payload extracted and validated. WorkLibrary.App.exe present. No installation or shortcut changes were performed.");
    }

    internal static void ExtractPayload(string staging)
    {
        using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("WorkLibrary.Setup.Payload.zip")
            ?? throw new InvalidOperationException("安装包中没有应用文件，请使用完整的正式安装包。");
        using (var archive = new ZipArchive(payload, ZipArchiveMode.Read))
        {
            foreach (var entry in archive.Entries)
            {
                var entryPath = Path.GetFullPath(Path.Combine(staging, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                if (!IsInside(entryPath, staging)) throw new InvalidDataException("安装包包含无效路径。");
                if (string.IsNullOrEmpty(entry.Name)) { Directory.CreateDirectory(entryPath); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(entryPath)!);
                using var source = entry.Open();
                using var destination = new FileStream(entryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                source.CopyTo(destination);
            }
        }
        if (!File.Exists(Path.Combine(staging, "WorkLibrary.App.exe"))) throw new InvalidDataException("安装包中缺少主程序。");
        if (!File.Exists(Path.Combine(staging, "Updater", "MxToolsUpdate.exe"))) throw new InvalidDataException("安装包中缺少更新组件。");
    }

    private static bool IsInside(string candidate, string directory) => candidate.StartsWith(directory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void CreateShortcut(string executable)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows 快捷方式服务不可用。");
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic? shortcut = null;
        try
        {
            shortcut = shell.CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "工作资料管理.lnk"));
            shortcut.TargetPath = executable;
            shortcut.WorkingDirectory = Path.GetDirectoryName(executable);
            shortcut.Description = "工作资料管理";
            shortcut.IconLocation = executable + ",0";
            shortcut.Save();
        }
        finally
        {
            if (shortcut is not null) Marshal.FinalReleaseComObject(shortcut);
            Marshal.FinalReleaseComObject(shell);
        }
    }

    private void OpenApplication()
    {
        try { Process.Start(new ProcessStartInfo(Path.Combine(productRoot, "Application", "WorkLibrary.App.exe")) { UseShellExecute = true }); }
        catch (Exception error) { MessageBox.Show(this, "安装已完成，但打开软件失败：" + error.Message, "打开软件", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }
}

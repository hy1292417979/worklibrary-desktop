using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace WorkLibrary.App;

internal static class UpdateClient
{
    internal static string Version => typeof(App).Assembly.GetName().Version!.ToString(3);
    private static string UserDirectory => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static bool Installed => string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
        Path.Combine(UserDirectory, "WorkLibrary", "Application"), StringComparison.OrdinalIgnoreCase);
    internal static string EditionName => Installed ? "安装版" : "免安装版";

    internal static void CheckOnStartup()
    {
        try { Start("auto"); }
        catch (Exception error) { Trace.TraceWarning("工作资料管理自动更新：" + error.Message); }
    }

    internal static void Start(string action)
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "Updater", "MxToolsUpdate.exe");
        var helper = File.Exists(bundled) ? bundled : Path.Combine(UserDirectory, "MxTools", "UpdateClient", "MxToolsUpdate.exe");
        if (!File.Exists(helper)) throw new FileNotFoundException("缺少更新组件，请重新解压或安装完整发行包。", helper);
        var start = new ProcessStartInfo(helper) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(helper)! };
        foreach (var arg in new[] { action, "--app", "worklibrary", "--line", Installed ? "installed" : "portable",
            "--current-version", Version, "--wait-pid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture) })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("更新组件启动失败。");
    }

}

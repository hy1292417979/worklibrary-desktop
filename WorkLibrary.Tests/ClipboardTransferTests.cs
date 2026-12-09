using WorkLibrary.Core;

internal static class ClipboardTransferTests
{
    internal static async Task Run(string directory, Action<bool, string> check)
    {
        var root = Path.Combine(directory, "资料库");
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "source");
        var destination = Path.Combine(root, "target");
        Directory.CreateDirectory(source); Directory.CreateDirectory(destination);
        var original = Path.Combine(source, "成果.txt");
        File.WriteAllText(original, "原始成果正文");
        var engine = new FileOperationService(root);
        var copy = ClipboardTransfer.BuildRequests(root, "target", [original, original], false);
        check(copy.Count == 1 && copy[0].Action == FileAction.Copy, "复制计划应去重且使用复制操作。");
        check(engine.Preview(copy, ConflictPolicy.KeepBoth).Single().CanExecute, "合法剪贴板复制必须通过现有预检。");
        var copied = await engine.ExecuteAsync(copy, ConflictPolicy.KeepBoth);
        check(copied.Single().Success && File.ReadAllText(original) == "原始成果正文", "复制后原文件必须保留。");
        check(File.ReadAllText(Path.Combine(destination, "成果.txt")) == "原始成果正文", "复制内容应保持一致。");
        var sameFolder = ClipboardTransfer.BuildRequests(root, "source", [original], false);
        check(!sameFolder[0].SourceRelativePath.Equals(sameFolder[0].DestinationRelativePath, StringComparison.OrdinalIgnoreCase), "同目录复制不能覆盖自身。");
        await engine.ExecuteAsync(sameFolder, ConflictPolicy.KeepBoth);
        await engine.ExecuteAsync(sameFolder, ConflictPolicy.KeepBoth);
        check(Directory.GetFiles(source).Length == 3, "连续同目录复制应分别保留副本。");
        var foreign = Path.Combine(directory, "外部资料.txt"); File.WriteAllText(foreign, "外部正文");
        var rejected = false;
        try { ClipboardTransfer.BuildRequests(root, "target", [original, foreign], true); }
        catch (ArgumentException) { rejected = true; }
        check(rejected && File.Exists(original) && File.Exists(foreign), "包含外部文件的剪切应整体拒绝，不能部分移动。");
        rejected = false;
        try { ClipboardTransfer.BuildRequests(root, "..", [original], false); }
        catch (ArgumentException) { rejected = true; }
        check(rejected, "粘贴目标不能越过资料库边界。");
        rejected = false;
        try { ClipboardTransfer.BuildRequests(root, "target", [root], false); }
        catch (ArgumentException) { rejected = true; }
        check(rejected, "整个资料库根目录不能成为复制源。");
        var intoSelf = ClipboardTransfer.BuildRequests(root, "source", [source], true);
        check(!engine.Preview(intoSelf, ConflictPolicy.KeepBoth).Single().CanExecute, "目录移动到自身后代必须由文件服务拒绝。");
        var move = ClipboardTransfer.BuildRequests(root, "target", [original], true);
        var moved = await engine.ExecuteAsync(move, ConflictPolicy.KeepBoth);
        check(moved.Single().Success && !File.Exists(original), "确认后的剪切应移动原文件。");
        check(Directory.GetFiles(destination).Length == 2, "移动遇到同名文件应保留两份。");
        var preferencesPath = Path.Combine(directory, "old-preferences.json");
        File.WriteAllText(preferencesPath, "{\"Hotkeys\":{\"Classify\":\"Ctrl+C\"}}");
        var preferences = new PreferencesStore(preferencesPath).Load();
        check(preferences.Hotkeys["Classify"] == "Ctrl+C" && preferences.Hotkeys["Copy"] == "", "旧自定义快捷键优先，新增默认不能造成启动冲突。");
        check(preferences.Hotkeys["Paste"] == "Ctrl+V", "未冲突的新快捷键应补入旧设置。");
    }
}

using WorkLibrary.Core;

internal static class BrowseHistoryTests
{
    public static Task Run(string directory, Action<bool, string> check)
    {
        var firstTab = new BrowseHistory();
        firstTab.Visit(new());
        firstTab.Visit(new("项目甲"));
        firstTab.Visit(new("项目甲", Offset: 300));
        firstTab.Visit(new("项目甲", "search", "合"));
        firstTab.Visit(new("项目甲", "search", "合同", SearchCurrentFolder: true));
        check(firstTab.Current is { SearchCurrentFolder: true }, "搜索历史应保留当前文件夹范围。");
        check(firstTab.Back() is { Relative: "项目甲", View: "files", Offset: 300 }, "搜索输入应合并历史，后退直接返回原文件夹及页码。");
        check(firstTab.Back() is { Relative.Length: 0 }, "后退应回到资料库根目录。");
        check(firstTab.Back() == null, "历史起点不能继续后退。");
        check(firstTab.Forward() is { Relative: "项目甲", Offset: 300 }, "前进应恢复文件夹页码。");
        firstTab.Visit(new("项目乙"));
        check(!firstTab.CanGoForward, "返回后进入新目录，应舍弃原来的前进分支。");
        var secondTab = new BrowseHistory();
        secondTab.Visit(new("另一个目录"));
        check(!secondTab.CanGoBack && firstTab.CanGoBack, "不同标签页的导航历史必须独立。");
        firstTab.Visit(new("", "projects", Year: "2026", Type: "测绘", Status: "进行中"));
        firstTab.Visit(new("", "projects", "学校", Year: "2025", Type: "测绘", Status: "已完成"));
        firstTab.Visit(new("项目乙", "category", CategoryProjectId: "project-b"));
        check(firstTab.Back() is { View: "projects", Query: "学校", Year: "2025", Status: "已完成" }, "从资料分类后退应恢复项目搜索与筛选。");
        check(firstTab.Forward() is { View: "category", CategoryProjectId: "project-b" }, "分类历史应保留项目身份。");
        firstTab.ReplaceCurrent(firstTab.Current! with { View = "projects", CategoryProjectId = null });
        check(firstTab.Back() is { View: "projects", Query: "学校" }, "失效项目应能替换为可用位置，不能困在无效历史中。");
        for (var i = 0; i < 150; i++) secondTab.Visit(new("目录" + i));
        var backCount = 0;
        while (secondTab.Back() != null) backCount++;
        check(backCount == 99, "历史应限制在最近100个位置。");

        var root = Path.Combine(directory, "资料库");
        var nested = Path.Combine(root, "项目甲", "成果");
        Directory.CreateDirectory(nested);
        check(BrowseAddress.ResolveRelative(root, "", nested) == Path.Combine("项目甲", "成果"), "粘贴完整路径应打开对应的资料库内目录。");
        check(BrowseAddress.ResolveRelative(root, "项目甲", "成果") == Path.Combine("项目甲", "成果"), "相对地址应以当前文件夹为起点。");
        check(BrowseAddress.ResolveRelative(root, "项目甲", "..") == "", "上级地址应能回到资料库根目录。");
        check(Throws(() => BrowseAddress.ResolveRelative(root, "", "..")), "地址栏不能跳出当前资料库。");
        check(Throws(() => BrowseAddress.ResolveRelative(root, "", Path.Combine(directory, "资料库2"))), "同名前缀目录不能通过资料库边界检查。");
        check(Throws(() => BrowseAddress.ResolveRelative(root, "", "不存在")), "地址栏应拒绝不存在的目录。");
        File.WriteAllText(Path.Combine(root, "说明.txt"), "测试文件");
        check(Throws(() => BrowseAddress.ResolveRelative(root, "", "说明.txt")), "地址栏应提示用户输入文件夹而不是文件。");
        return Task.CompletedTask;
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }
}

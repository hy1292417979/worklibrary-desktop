using System.Diagnostics;
using Microsoft.Data.Sqlite;
using WorkLibrary.Core;

internal static class Program
{
    private static int assertions;
    private static int skipped = 0;
    private static async Task<int> Main(string[] args)
    {
        var baseDirectory = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "WorkLibrary-tests-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(baseDirectory);
        var tests = new List<(string Name, Func<string, Task> Run)>
        {
            ("标签页导航历史与地址边界", directory => BrowseHistoryTests.Run(directory, Check)),
            ("搜索范围与分页", directory => SearchScopeTests.Run(directory, Check)),
            ("路径边界与 Windows 名称", TestPaths),
            ("扫描、项目识别、持久化与分类", TestPersistence),
            ("取消扫描与离线资料库", TestCancellation),
            ("资料库搬家、外部改名与子树关联", TestRebaseAndRename),
            ("管理数据库备份与恢复", TestBackup),
            ("复制、移动、重命名及冲突防护", TestFileOperations),
            ("剪贴板复制移动与边界保护", directory => ClipboardTransferTests.Run(directory, Check)),
            ("批量改名与部分失败", TestBatchRename),
            ("Windows 回收站删除测试副本", TestRecycle),
            ("自定义项目子文件夹模板", TestFolderTemplates),
            ("目录链接与通配字符子树防护", TestLinksAndPrefixes),
            ("长路径、只读文件、占用与执行取消", TestLongPathAndLocks),
            ("目录变化增量索引与可靠改名", TestIncrementalRefresh),
            ("个人设置与快捷键持久化", TestPreferences),
            ("文件与非年度目录项目及旧数据库升级", TestProjectKindsAndMigration),
            ("搜索方式与缓存刷新", TestSearchEngines),
            ("普通目录及文件项目操作目标", TestActionTargets),
            ("未扫描收藏与关联保留", TestUnindexedFavorites),
            ("标签备注搜索即时更新与去重", TestMetadataSearch),
            ("文件信息时间显示", TestDisplayText),
            ("异常文件时间的浏览扫描与收藏", directory => InvalidFileTimeTests.Run(directory, Check)),
            ("项目批量移除及原资料保护", directory => ProjectRemovalTests.Run(directory, Check)),
            ("合成年度项目目录与分类建议", TestSyntheticProjectDiscovery)
        };
        var onlyArgument = args.FirstOrDefault(value => value.StartsWith("--only=", StringComparison.Ordinal));
        if (onlyArgument != null) tests = tests.Where(test => test.Name.Contains(onlyArgument[7..], StringComparison.Ordinal)).ToList();
        if (args.Contains("--skip-recycle", StringComparer.Ordinal)) tests = tests.Where(test => test.Name != "Windows 回收站删除测试副本").ToList();
        if (args.Contains("--stress", StringComparer.OrdinalIgnoreCase)) tests.Add(("十万文件索引压力验证", TestStress));
        var failures = new List<string>();
        foreach (var (name, test) in tests)
        {
            var directory = Path.Combine(baseDirectory, "case-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var stopwatch = Stopwatch.StartNew();
            try { await test(directory); Console.WriteLine($"PASS {name} ({stopwatch.ElapsedMilliseconds} ms)"); }
            catch (Exception error) { failures.Add(name); Console.WriteLine($"FAIL {name}: {error}"); }
        }
        Console.WriteLine($"SUMMARY {tests.Count - failures.Count}/{tests.Count} tests passed; {assertions} assertions; {skipped} optional checks skipped.");
        if (failures.Count != 0) { Console.WriteLine("Fixtures retained: " + baseDirectory); return 1; }
        // Only remove the exact test fixture created by this invocation.
        var parent = Path.GetFullPath(Path.GetDirectoryName(baseDirectory)!).TrimEnd(Path.DirectorySeparatorChar);
        if (parent.Equals(Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(baseDirectory).StartsWith("WorkLibrary-tests-", StringComparison.Ordinal))
            Directory.Delete(baseDirectory, true);
        return 0;
    }

    private static void Check(bool condition, string message)
    {
        assertions++;
        if (!condition) throw new InvalidOperationException(message);
    }

    private static Task TestDisplayText(string directory)
    {
        var unknown = new FileEntry("test", "缺失资料.txt", "缺失资料.txt", false, 0, DateTime.MinValue, Missing: true);
        Check(unknown.ModifiedText == "—", "未知时间应显示横线，不能显示0001年。");
        var timestamp = new DateTime(2026, 10, 7, 8, 9, 0, DateTimeKind.Utc);
        var known = unknown with { ModifiedUtc = timestamp, Missing = false };
        Check(known.ModifiedText == timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), "已知时间应保留本地时间格式。");
        Check((known with { Missing = true }).ModifiedText == known.ModifiedText, "路径缺失时仍保留已知修改时间。");
        return Task.CompletedTask;
    }

    private static Task TestSyntheticProjectDiscovery(string directory)
    {
        using var store = Store(directory);
        var root = Path.Combine(directory, "合成工作资料");
        Directory.CreateDirectory(root);
        var library = store.AddLibrary(root) with { TechnicalRelativePath = "技术工作" };
        store.UpdateLibrary(library);
        const string a = @"技术工作\2026年项目\2026年1月 [管线探测] 合成样例甲";
        const string b = @"技术工作\2026年项目\2026年02月【土方测绘】合成样例丙";
        const string multiple = @"技术工作\2026年项目\2026年3月 [管线探测]【联合测绘】[管线探测]综合项目";
        const string unknown = @"技术工作\2026年项目\2026年4月 【未配置标签】示例待分类项目";
        const string literal = @"技术工作\2026年项目\2026年5月 [联合测验报价]合成样例乙";
        const string noMonth = @"技术工作\2026年项目\不带年月的项目";
        const string conflict = @"技术工作\2026年项目\2025年6月 [基坑沉降]冲突项目";
        const string invalid = @"技术工作\2026年项目\2026年13月 项目待核对";
        const string internalLabel = @"技术工作\2026年项目\2026年7月 项目内部[复核]说明";
        const string datedFile = @"技术工作\2026年项目\2026年8月 [基坑沉降]成果.pdf";
        const string direct = @"技术工作\[联合测绘]独立项目";
        const string directFile = @"技术工作\【基坑沉降】单文件项目.docx";
        const string punctuation = @"技术工作\2026年项目\2026年10月 [管线探测] 合同编号_-";
        var malformedNames=new[]{"[]空标记","[  ] [后续]空标记","[管线探测未闭合","[管线[内部]]嵌套标记","[管线探测】错配标记","【土方[测绘】嵌套标记"};
        foreach(var path in new[]{a,b,multiple,unknown,literal,noMonth,conflict,invalid,internalLabel,direct})
            Put(root, path + @"\00原始资料\第二层\记录.txt", "保留项目正文");
        Put(root, datedFile, "PDF fixture");
        Put(root, directFile, "single file fixture");
        Put(root, @"技术工作\2018年项目\历史无月份项目\资料.txt");
        Put(root, @"技术工作\2025年\2025年9月 旧年度规则项目\资料.txt");
        Put(root, @"技术工作\2024\2024年10月 纯年份规则项目\资料.txt");
        Put(root, @"技术工作\2017年项目.zip", "archive is an ordinary file");
        Put(root, @"管理工作\管理资料.txt");
        Put(root, punctuation + @"\资料.txt");
        foreach(var name in malformedNames)Put(root, @"技术工作\2026年项目\2026年9月 " + name + @"\资料.txt");
        var originals = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(p=>p,p=>(Body:File.ReadAllText(p),Modified:File.GetLastWriteTimeUtc(p)));
        var originalDirectories = Directory.GetDirectories(root, "*", SearchOption.AllDirectories).Order().ToArray();
        var index = new IndexService(store);
        var candidates = index.DiscoverProjects(library);
        Check(candidates.Any(c=>c.RelativePath==a), "2026年项目应当是年度容器，必须发现内部真实项目。");
        Check(!candidates.Any(c=>c.RelativePath==@"技术工作\2026年项目"), "年度容器本身不应当被识别成项目。");
        ProjectCandidate Candidate(string path) => candidates.Single(c=>c.RelativePath==path);
        Check(Candidate(a).Year==2026&&Candidate(a).Month==1, "截图格式必须提取正确的归档年月。");
        Check(Candidate(a).DisplayName=="[管线探测] 合成样例甲", "软件显示名称去掉年月，但保留业务标记。");
        Check(Candidate(a).SuggestedTypes=="管线探测", "半角方括号业务前缀应生成类型建议。");
        Check(Candidate(b).Month==2&&Candidate(b).SuggestedTypes=="土方测绘", "中文括号与两位月份均应识别，保留自定义类型。");
        Check(Candidate(multiple).SuggestedTypes=="管线探测,联合测绘", "连续标记应支持多类型且去重。");
        Check(Candidate(unknown).SuggestedTypes=="未配置标签", "未知标记应原样建议，不擅自映射。");
        Check(Candidate(literal).SuggestedTypes=="联合测验报价", "不能凭相似文字更改真实业务标记。");
        Check(Candidate(noMonth).Year==2026&&Candidate(noMonth).Month==null&&Candidate(noMonth).DisplayName=="不带年月的项目", "普通名项目只继承年度，不猜月份。");
        Check(Candidate(conflict).Year==2026&&Candidate(conflict).Month==null&&Candidate(conflict).DisplayName=="2025年6月 [基坑沉降]冲突项目", "矛盾年月应保留原名与原有年度优先规则，不臆测月份。");
        Check(Candidate(conflict).SuggestedTypes=="", "不移除矛盾年月时，不猜后面的标记。");
        Check(Candidate(invalid).Month==null&&Candidate(invalid).DisplayName=="2026年13月 项目待核对", "无效月份应原样保留。");
        Check(Candidate(internalLabel).SuggestedTypes=="", "名称中间的括号不应当被误作业务前缀。");
        Check(Candidate(datedFile).IsFile&&Candidate(datedFile).Year==2026&&Candidate(datedFile).Month==8&&Candidate(datedFile).SuggestedTypes=="基坑沉降", "年度下单文件项目同样提取年月和建议。");
        Check(Candidate(direct).Year==null&&Candidate(direct).SuggestedTypes=="联合测绘", "技术目录下独立名项目仍可纳入。");
        Check(Candidate(directFile).IsFile&&Candidate(directFile).SuggestedTypes=="基坑沉降", "技术目录下独立文件项目仍可纳入。");
        Check(Candidate(punctuation).DisplayName=="[管线探测] 合同编号_-", "仅去掉年月前缀，不得删掉有效名称末尾的符号。");
        Check(Candidate(@"技术工作\2018年项目\历史无月份项目").Year==2018, "截图历年容器应识别。");
        Check(Candidate(@"技术工作\2025年\2025年9月 旧年度规则项目").Month==9, "已有年字目录规则应兼容。");
        Check(Candidate(@"技术工作\2024\2024年10月 纯年份规则项目").Year==2024, "已有纯年份目录规则应兼容。");
        Check(Candidate(@"技术工作\2017年项目.zip").IsFile&&Candidate(@"技术工作\2017年项目.zip").Year==null, "年度压缩包是文件候选，不当成年度容器、不解压。");
        Check(!candidates.Any(c=>c.RelativePath.Contains("00原始资料")), "项目资料层不应递归纳入为项目。");
        Check(!candidates.Any(c=>c.RelativePath.StartsWith("管理工作")), "其他工作类别不应进入技术项目候选。");
        foreach(var name in malformedNames)
        {
            var malformed=Candidate(@"技术工作\2026年项目\2026年9月 " + name);
            Check(malformed.SuggestedTypes==""&&malformed.DisplayName==name, "异常业务标记不得误提取类型或吞掉项目名：" + name);
        }
        Check(store.GetProjects(library.Id).Count==0, "识别只生成建议，不自动建立项目档案。");
        Check(originalDirectories.SequenceEqual(Directory.GetDirectories(root,"*",SearchOption.AllDirectories).Order()), "识别不得移动或创建源目录。");
        foreach(var pair in originals)
            Check(File.ReadAllText(pair.Key)==pair.Value.Body&&File.GetLastWriteTimeUtc(pair.Key)==pair.Value.Modified, "识别不得修改项目正文或修改时间。");
        return Task.CompletedTask;
    }

    private static async Task TestUnindexedFavorites(string directory)
    {
        var database = Path.Combine(directory, "management", "worklibrary.sqlite");
        var root = Path.Combine(directory, "资料库"); Directory.CreateDirectory(root);
        var folder = "未扫描目录_%";
        Directory.CreateDirectory(PathRules.Resolve(root, folder));
        var leaf = folder + @"\新资料.txt"; Put(root, leaf, "收藏测试正文");
        string libraryId;
        using (var store = new WorkspaceStore(database))
        {
            var library = store.AddLibrary(root); libraryId = library.Id;
            store.SaveMetadata(new EntryMetadata(library.Id, leaf.Replace('\\', '/'), "原有标签", "原有备注", true));
            Check(store.GetMetadata(library.Id, leaf).Favorite, "收藏元数据必须保存成功。");
            Check(store.GetMetadata(library.Id, leaf).Notes == "原有备注", "规范化后的路径必须读回同一收藏。");
            var favorites = store.ListFavorites(library.Id);
            Check(favorites.Count == 1 && favorites[0].RelativePath == leaf, "首次扫描之前添加收藏必须立即显示。");
            Check(!favorites[0].IsDirectory && !favorites[0].Missing && favorites[0].Length == new FileInfo(PathRules.Resolve(root, leaf)).Length, "未扫描文件收藏必须具有实际类型大小和可用状态。");
            store.SaveMetadata(new EntryMetadata(library.Id, folder, Favorite: true));
            store.SaveMetadata(new EntryMetadata(library.Id, "", Notes: "根目录备注", Favorite: true));
            Check(store.ListFavorites(library.Id).Count == 3 && store.ListFavorites(library.Id).Single(e => e.RelativePath == folder).IsDirectory, "目录和资料库根目录均可收藏。");
            var external = "从未扫描_外部改名.txt"; Put(root, external, "externalrenamefixture");
            store.SaveMetadata(new EntryMetadata(library.Id, external, Notes: "未扫描外部改名备注", Favorite: true));
            var externalDestination = "改名后的未扫描资料.txt";
            File.Move(PathRules.Resolve(root, external), PathRules.Resolve(root, externalDestination));
            Check(store.ReconcileExternalRename(library.Id, external, externalDestination), "未扫描收藏也必须保存标识以关联外部可靠改名。");
            Check(store.ListFavorites(library.Id).Any(e => e.RelativePath == externalDestination) && store.GetMetadata(library.Id, externalDestination).Notes == "未扫描外部改名备注", "未扫描外部改名的收藏备注必须保留。");
            store.SaveMetadata(store.GetMetadata(library.Id, externalDestination) with { Favorite = false });
            var missingMetadataOnly = "从未索引且不可用的收藏.txt";
            store.SaveMetadata(new EntryMetadata(library.Id, missingMetadataOnly, Notes: "离线关联", Favorite: true));
            Check(store.ListFavorites(library.Id).Single(e => e.RelativePath == missingMetadataOnly).Missing, "没有索引也没有磁盘条目的收藏必须保留并标记不可用。");
            store.SaveMetadata(store.GetMetadata(library.Id, missingMetadataOnly) with { Favorite = false });
        }
        using (var store = new WorkspaceStore(database))
        {
            var library = store.ListLibraries().Single();
            Check(store.ListFavorites(libraryId).Count == 3, "未扫描收藏必须在重启后保留。");
            var index = new IndexService(store);
            await index.ScanAsync(library, null, CancellationToken.None);
            var moved = "改名后的目录_%";
            Directory.Move(PathRules.Resolve(root, folder), PathRules.Resolve(root, moved));
            store.ApplyPathChange(libraryId, folder, moved);
            var movedLeaf = moved + @"\新资料.txt";
            Check(store.GetMetadata(libraryId, movedLeaf).Notes == "原有备注" && store.ListFavorites(libraryId).Any(e => e.RelativePath == movedLeaf), "移动改名后收藏标签备注必须一起保留。");
            File.Delete(PathRules.Resolve(root, movedLeaf));
            var unavailable = store.ListFavorites(libraryId).Single(e => e.RelativePath == movedLeaf);
            Check(unavailable.Missing, "收藏文件删除后必须仍可见并标记不可用，不等待全库扫描。");
            await index.RefreshAsync(library, [movedLeaf], null, CancellationToken.None);
            Check(store.ListFavorites(libraryId).Count == 3 && store.GetMetadata(libraryId, movedLeaf).Favorite, "缺失收藏必须保留，以便恢复或取消收藏。");
            var backup = Path.Combine(directory, "favorites.sqlite"); store.Backup(backup);
            store.SaveMetadata(store.GetMetadata(libraryId, movedLeaf) with { Favorite = false });
            Check(store.ListFavorites(libraryId).Count == 2 && store.GetMetadata(libraryId, movedLeaf).Notes == "原有备注", "取消收藏不能清除原有备注标签。");
            store.Restore(backup);
            Check(store.ListFavorites(libraryId).Count == 3, "备份恢复必须保留未扫描和不可用收藏。");
            Directory.Move(root, root + "-离线");
            Check(store.ListFavorites(libraryId).Count == 3 && store.ListFavorites(libraryId).All(e => e.Missing), "整个资料库离线时所有收藏继续可见并标记不可用。");
            library = library with { RootPath = root + "-离线" }; store.UpdateLibrary(library);
            Check(!store.ListFavorites(libraryId).Single(e => e.RelativePath == moved).Missing, "重新关联根目录后可用的收藏必须恢复。");
        }
    }

    private static async Task TestMetadataSearch(string directory)
    {
        using var store = Store(directory);
        var root = Path.Combine(directory, "资料库"); Directory.CreateDirectory(root);
        var first = "A-无关键词.txt"; Put(root, first);
        var second = "B-其他资料.txt"; Put(root, second);
        var third = "C-别的文件.txt"; Put(root, third);
        var library = store.AddLibrary(root);
        var search = new SearchService(store);
        await search.WarmAsync(library);
        store.SaveMetadata(new EntryMetadata(library.Id, first, "仅标签检索码_451", "仅备注检索码_452"));
        var tagged = await search.SearchAsync(library, "仅标签检索码_451", "Local", 0, 300, CancellationToken.None);
        Check(tagged.Items.Count == 1 && tagged.Items[0].RelativePath == first, "文件名和路径没有关键词时仍必须按标签立即搜索到未扫描文件。");
        var noted = await search.SearchAsync(library, "仅备注检索码_452", "Auto", 0, 300, CancellationToken.None);
        Check(noted.Items.Count == 1 && noted.Items[0].RelativePath == first && noted.Engine == "Local", "备注命中必须返回完整本地混合搜索并准确标注引擎。");
        store.SaveMetadata(new EntryMetadata(library.Id, first, "共享检索码_453", "共享检索码_453"));
        store.SaveMetadata(new EntryMetadata(library.Id, second, "共享检索码_453"));
        store.SaveMetadata(new EntryMetadata(library.Id, third, Notes: "共享检索码_453"));
        Check((await search.SearchAsync(library, "仅标签检索码_451", "Local", 0, 300, CancellationToken.None)).Items.Count == 0, "更新标签后旧缓存关键词必须立即消失。");
        var all = await search.SearchAsync(library, "共享检索码_453", "Everything", 0, 300, CancellationToken.None);
        Check(all.Items.Select(e => e.RelativePath).SequenceEqual(new[] { first, second, third }) && all.Engine == "Local", "名称/标签/备注混合结果须稳定排序、去重，不错误标注Everything。");
        var page = await search.SearchAsync(library, "共享检索码_453", "Local", 1, 1, CancellationToken.None);
        Check(page.Items.Single().RelativePath == second, "元数据搜索分页必须保持顺序。");
        store.SaveMetadata(store.GetMetadata(library.Id, first) with { Tags = "", Notes = "" });
        Check((await search.SearchAsync(library, "共享检索码_453", "Local", 0, 300, CancellationToken.None)).Items.Count == 2, "清空管理信息必须立即更新搜索缓存。");
        var renamed = "D-改名.txt"; File.Move(PathRules.Resolve(root, second), PathRules.Resolve(root, renamed)); store.ApplyPathChange(library.Id, second, renamed);
        Check((await search.SearchAsync(library, "共享检索码_453", "Local", 0, 300, CancellationToken.None)).Items.Any(e => e.RelativePath == renamed), "移动改名后的元数据搜索必须更新关联路径。");
        Check(store.SearchEntries(library.Id, "共享检索码_453").Count == 2, "资料库统一搜索也必须包含标签备注。");
    }

    private static void Throws(Action action, string message)
    {
        assertions++;
        try { action(); }
        catch { return; }
        throw new InvalidOperationException(message);
    }

    private static string Put(string root, string relative, string content = "模拟工作资料")
    {
        var path = PathRules.Resolve(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static WorkspaceStore Store(string directory) => new(Path.Combine(directory, "management", "worklibrary.sqlite"));

    private static LibraryInfo Fixture(WorkspaceStore store, string directory)
    {
        var root = Path.Combine(directory, "工作资料");
        Directory.CreateDirectory(root);
        Put(root, @"技术工作\2026年\2026年1月 管线甲项目\00甲方资料\任务书.txt");
        Put(root, @"技术工作\2026年\2026年1月 管线甲项目\第二层\第三层\成果_100%.txt", "最终成果正文");
        Put(root, @"技术工作\2026年\2026年2月 联测乙项目\自定义资料\记录.txt");
        Put(root, @"技术工作\2025年\月份未知的项目\资料.txt");
        Put(root, @"技术标准\标准A.txt");
        Put(root, @"管理工作\名单.txt");
        var library = store.AddLibrary(root, "测试资料") with { TechnicalRelativePath = "技术工作" };
        store.UpdateLibrary(library);
        return library;
    }

    private static Task TestPaths(string directory)
    {
        var root = Path.Combine(directory, "root");
        Directory.CreateDirectory(root);
        Check(PathRules.Resolve(root, @"子目录\中文.txt").StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase), "中文路径应解析到资料库内。");
        Throws(() => PathRules.Resolve(root, @"..\outside.txt"), "父级逃逸应被拒绝。");
        Throws(() => PathRules.Resolve(root, @"C:\outside.txt"), "绝对路径应被拒绝。");
        Throws(() => PathRules.Resolve(root, "file:stream"), "备用数据流路径应被拒绝。");
        foreach (var name in new[] { "CON.txt", "COM1", "LPT9.docx", "bad.", "bad ", "bad/name", "..", "" })
            Throws(() => PathRules.ValidateName(name), "无效名称应被拒绝：" + name);
        PathRules.ValidateName("成果文件.docx");
        Check(!PathRules.IsUnder("项目甲乙\\资料", "项目甲"), "同名前缀不能被误认作子树。");
        return Task.CompletedTask;
    }

    private static async Task TestPersistence(string directory)
    {
        string libraryId, projectId, categoryId;
        var leaf = @"技术工作\2026年\2026年1月 管线甲项目\第二层\第三层\成果_100%.txt";
        using (var store = Store(directory))
        {
            var library = Fixture(store, directory);
            libraryId = library.Id;
            var original = Directory.GetFiles(library.RootPath, "*", SearchOption.AllDirectories).ToDictionary(p => p, p => (File.ReadAllText(p), File.GetLastWriteTimeUtc(p)));
            var index = new IndexService(store);
            var report = await index.ScanAsync(library, null, CancellationToken.None);
            Check(!report.Cancelled && report.Errors.Count == 0 && report.Processed >= 10, "首次扫描应完成且无错误。");
            foreach (var pair in original) Check(File.ReadAllText(pair.Key) == pair.Value.Item1 && File.GetLastWriteTimeUtc(pair.Key) == pair.Value.Item2, "扫描不得修改原文件。");
            Check(store.ListEntries(library.Id, "").Count == 3, "资料库顶层目录应完整显示。");
            Check(store.SearchEntries(library.Id, "100%").Count == 1, "搜索百分号应按字面处理。");
            Check(store.SearchEntries(library.Id, "不存在_").Count == 0, "搜索下划线不得充当 SQL 通配符。");
            var candidates = index.DiscoverProjects(library);
            Check(candidates.Count == 3, "年度目录下仅应识别三个直接项目候选。");
            var candidate = candidates.Single(c => c.RelativePath.Contains("管线甲项目", StringComparison.Ordinal));
            Check(candidate.Year == 2026 && candidate.Month == 1, "项目年月应从目录识别。");
            projectId = Guid.NewGuid().ToString("N");
            store.SaveProject(new ProjectInfo(projectId, library.Id, candidate.RelativePath, "甲项目显示名称", 2026, 1, "管线探测;联合测绘", "进行中", "测试客户", "测试地区", "重点", "历史项目备注"));
            Check(Directory.Exists(PathRules.Resolve(library.RootPath, candidate.RelativePath)), "修改显示名称不得改名磁盘目录。");
            var categories = store.GetCategories(projectId);
            Check(categories.Count == 4, "新增项目应创建四个虚拟初始分类。");
            categoryId = categories.First().Id;
            store.AddLink(categoryId, leaf);
            store.AddLink(categoryId, leaf);
            Check(store.GetLinks(categoryId).Count == 1, "重复关联应去重。");
            store.AddLink(categories.Last().Id, leaf);
            Check(store.GetLinks(categories.Last().Id).Count == 1, "同一文件允许关联多个分类。");
            store.SaveMetadata(new EntryMetadata(library.Id, leaf, "成果;已核对", "备注正文", true));
            Check(store.ListFavorites(library.Id).Single().RelativePath == leaf, "收藏应关联索引文件。");
            Throws(() => store.AddLink(categoryId, @"技术标准\标准A.txt"), "项目资料分类不得关联其他项目外文件。");
            Throws(() => store.AddLibrary(library.RootPath + "\\"), "重复资料库应拒绝。");
        }
        using (var reopened = Store(directory))
        {
            Check(reopened.ListLibraries().Single().Id == libraryId, "资料库应持久化。");
            var project = reopened.GetProjects(libraryId).Single();
            Check(project.Id == projectId && project.Types.Contains("联合测绘") && project.Notes == "历史项目备注", "项目属性应持久化。");
            Check(reopened.GetMetadata(libraryId, leaf).Notes == "备注正文", "文件管理信息应持久化。");
            var link = reopened.GetLinks(categoryId).Single();
            reopened.RemoveLink(link.Id);
            Check(reopened.GetLinks(categoryId).Count == 0, "移除关联应更新管理关系。");
            Check(File.Exists(PathRules.Resolve(reopened.ListLibraries().Single().RootPath, leaf)), "移除关联不得删除文件。");
        }
    }

    private static async Task TestCancellation(string directory)
    {
        using var store = Store(directory);
        var library = Fixture(store, directory);
        var index = new IndexService(store);
        await index.ScanAsync(library, null, CancellationToken.None);
        var stale = @"技术标准\标准A.txt";
        File.Delete(PathRules.Resolve(library.RootPath, stale));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = await index.ScanAsync(library, null, cancellation.Token);
        Check(cancelled.Cancelled, "已取消的扫描应报告取消。");
        Check(store.SearchEntries(library.Id, "标准A").Count == 1, "取消扫描不得把未扫描文件标记为缺失。");
        var unavailable = library with { RootPath = Path.Combine(directory, "离线不存在") };
        var offline = await index.ScanAsync(unavailable, null, CancellationToken.None);
        Check(offline.Errors.Count > 0, "离线资料库应报告明确错误。");
        Check(store.SearchEntries(library.Id, "标准A").Count == 1, "离线扫描不得抹掉原索引。");
        await index.ScanAsync(library, null, CancellationToken.None);
        Check(store.SearchEntries(library.Id, "标准A").Count == 0, "完整扫描应识别实际删除。");
        for (var i = 0; i < 650; i++) Put(library.RootPath, $@"大目录\资料-{i:0000}.txt");
        using var partialCancellation = new CancellationTokenSource();
        var partial = await index.ScanAsync(library, new ImmediateProgress<ScanProgress>(p => { if (p.Processed >= 200) partialCancellation.Cancel(); }), partialCancellation.Token);
        Check(partial.Cancelled && partial.Processed > 0 && partial.Processed < 650, "正在执行的扫描应能及时取消。");
        Check(store.SearchEntries(library.Id, "名单").Count == 1, "部分扫描取消应保留尚未扫描资料的索引。");
    }

    private static async Task TestRebaseAndRename(string directory)
    {
        using var store = Store(directory);
        var library = Fixture(store, directory);
        var index = new IndexService(store);
        await index.ScanAsync(library, null, CancellationToken.None);
        var source = @"技术工作\2026年\2026年1月 管线甲项目";
        var destination = @"技术工作\2026年\2026年1月 甲项目外部改名";
        var leaf = source + @"\第二层\第三层\成果_100%.txt";
        var projectId = Guid.NewGuid().ToString("N");
        store.SaveProject(new ProjectInfo(projectId, library.Id, source, "项目甲", 2026, 1));
        var category = store.GetCategories(projectId).First();
        store.AddLink(category.Id, leaf);
        store.SaveMetadata(new EntryMetadata(library.Id, leaf, "标签", "搬家备注", true));
        var newRoot = Path.Combine(directory, "搬家后的工作资料");
        Directory.Move(library.RootPath, newRoot);
        library = library with { RootPath = newRoot };
        store.UpdateLibrary(library);
        await index.ScanAsync(library, null, CancellationToken.None);
        Check(store.GetMetadata(library.Id, leaf).Notes == "搬家备注", "资料库搬家应保留相对路径管理信息。");
        Check(store.GetProjects(library.Id).Single().RelativePath == source, "根目录变化不应改动项目相对路径。");
        Directory.Move(PathRules.Resolve(newRoot, source), PathRules.Resolve(newRoot, destination));
        var renamedLeaf = destination + @"\第二层\第三层\已复核成果_100%.txt";
        File.Move(PathRules.Resolve(newRoot, destination + @"\第二层\第三层\成果_100%.txt"), PathRules.Resolve(newRoot, renamedLeaf));
        await index.ScanAsync(library, null, CancellationToken.None);
        Check(store.GetProjects(library.Id).Single().RelativePath == destination, "可靠外部目录改名应关联项目新路径。");
        Check(store.GetMetadata(library.Id, renamedLeaf).Notes == "搬家备注", "外部目录改名应保留深层备注。");
        Check(store.GetLinks(category.Id).Single().RelativePath == renamedLeaf, "外部目录改名应更新深层分类关联。");
        var final = @"技术工作\2026年\已整理的甲项目";
        Directory.Move(PathRules.Resolve(newRoot, destination), PathRules.Resolve(newRoot, final));
        store.ApplyPathChange(library.Id, destination, final);
        Check(store.GetProjects(library.Id).Single().RelativePath == final, "软件内路径变更应更新项目。");
        Check(store.GetMetadata(library.Id, final + @"\第二层\第三层\已复核成果_100%.txt").Favorite, "子树路径变更应保留收藏。");
        Check(store.GetLinks(category.Id).Single().RelativePath.StartsWith(final + "\\", StringComparison.Ordinal), "子树路径变更应更新分类关联。");
    }

    private static async Task TestBackup(string directory)
    {
        using var store = Store(directory);
        var library = Fixture(store, directory);
        await new IndexService(store).ScanAsync(library, null, CancellationToken.None);
        var rel = @"技术标准\标准A.txt";
        store.SaveMetadata(new EntryMetadata(library.Id, rel, "初始", "备份版本", true));
        var backup = Path.Combine(directory, "manual-backup.sqlite");
        store.Backup(backup);
        Check(File.Exists(backup) && new FileInfo(backup).Length > 0, "手动备份应产生数据库文件。");
        store.SaveMetadata(new EntryMetadata(library.Id, rel, "修改", "备份后的变更"));
        store.Restore(backup);
        Check(store.GetMetadata(library.Id, rel).Notes == "备份版本", "恢复应还原管理信息。");
        Check(File.ReadAllText(PathRules.Resolve(library.RootPath, rel)) == "模拟工作资料", "备份恢复不得修改原资料。");
        var invalid = Put(directory, "invalid-backup.sqlite", "this is not sqlite");
        Throws(() => store.Restore(invalid), "恢复无效文件应拒绝。");
        Check(store.GetMetadata(library.Id, rel).Notes == "备份版本", "无效恢复后数据库应保持可用。");
        store.BackupDaily();
        store.BackupDaily();
        var backups = Path.Combine(Path.GetDirectoryName(store.DatabasePath)!, "Backups");
        Check(Directory.GetFiles(backups, "worklibrary-*.sqlite").Length == 1, "每日备份同一天应只产生一份。");
        for (var i = 1; i <= 9; i++) store.Backup(Path.Combine(backups, $"worklibrary-{DateTime.Today.AddDays(-i):yyyy-MM-dd}.sqlite"));
        store.BackupDaily();
        Check(Directory.GetFiles(backups, "worklibrary-*.sqlite").Length == 7, "自动备份应只保留七个日期。");
    }

    private static async Task TestFileOperations(string directory)
    {
        var root = Path.Combine(directory, "root");
        Directory.CreateDirectory(root);
        Put(root, @"源目录\深层\原文件.txt", "content-甲");
        Put(root, "冲突.txt", "original-target");
        Put(root, "源文件.txt", "source-content");
        var service = new FileOperationService(root);
        var escaped = service.Preview([new FileRequest(FileAction.Copy, "源文件.txt", @"..\escape.txt")], ConflictPolicy.Skip);
        Check(!escaped.Single().CanExecute, "越界复制应在预览拒绝。");
        Check(!service.Preview([new FileRequest(FileAction.Move, "源目录", @"源目录\内部")], ConflictPolicy.Skip).Single().CanExecute, "文件夹移入自身子目录应拒绝。");
        Check(!service.Preview([new FileRequest(FileAction.Rename, "", "资料库改名")], ConflictPolicy.Skip).Single().CanExecute, "资料库根目录改名应拒绝。");
        Check(!service.Preview([new FileRequest(FileAction.Rename, "源文件.txt", "CON.txt")], ConflictPolicy.Skip).Single().CanExecute, "保留名称应拒绝。");
        var skippedConflict = await service.ExecuteAsync([new FileRequest(FileAction.Copy, "源文件.txt", "冲突.txt")], ConflictPolicy.Skip);
        Check(!skippedConflict.Single().Success && skippedConflict.Single().Skipped, "重名跳过应明确报告跳过。");
        Check(File.ReadAllText(PathRules.Resolve(root, "冲突.txt")) == "original-target", "冲突文件不得覆盖。");
        var kept = await service.ExecuteAsync([new FileRequest(FileAction.Copy, "源文件.txt", "冲突.txt")], ConflictPolicy.KeepBoth);
        Check(kept.Single().Success && kept.Single().DestinationRelativePath != "冲突.txt", "保留两份应产生不同名称。");
        Check(File.ReadAllText(PathRules.Resolve(root, kept.Single().DestinationRelativePath)) == "source-content", "复制内容应一致。");
        var directoryCopy = await service.ExecuteAsync([new FileRequest(FileAction.Copy, "源目录", "复制目录")], ConflictPolicy.Skip);
        Check(directoryCopy.Single().Success, "多层目录复制应成功。");
        Check(File.ReadAllText(PathRules.Resolve(root, @"复制目录\深层\原文件.txt")) == "content-甲", "深层内容应复制一致。");
        var move = await service.ExecuteAsync([new FileRequest(FileAction.Move, "复制目录", "移动目录")], ConflictPolicy.Skip);
        Check(move.Single().Success && !Directory.Exists(PathRules.Resolve(root, "复制目录")) && Directory.Exists(PathRules.Resolve(root, "移动目录")), "目录移动应更改真实位置。");
        var rename = await service.ExecuteAsync([new FileRequest(FileAction.Rename, "源文件.txt", "改名后的文件.txt")], ConflictPolicy.Skip);
        Check(rename.Single().Success && File.Exists(PathRules.Resolve(root, "改名后的文件.txt")), "真实重命名应成功。");
        var create = await service.ExecuteAsync([new FileRequest(FileAction.CreateDirectory, "", "新目录")], ConflictPolicy.Skip);
        Check(create.Single().Success && Directory.Exists(PathRules.Resolve(root, "新目录")), "新建文件夹应成功。");
        var duplicate = await service.ExecuteAsync([new FileRequest(FileAction.Copy, "改名后的文件.txt", "重复目标.txt"), new FileRequest(FileAction.Copy, "改名后的文件.txt", "重复目标.txt")], ConflictPolicy.Skip);
        Check(duplicate.Count(r => r.Success) == 1 && duplicate.Any(r => r.Skipped), "重复选择不得重复执行同一操作。");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = await service.ExecuteAsync([new FileRequest(FileAction.Move, "改名后的文件.txt", "不应移动.txt")], ConflictPolicy.Skip, null, cancellation.Token);
        Check(cancelled.All(r => !r.Success) && File.Exists(PathRules.Resolve(root, "改名后的文件.txt")), "取消操作应保留未执行的源文件。");
    }

    private static async Task TestBatchRename(string directory)
    {
        var root = Path.Combine(directory, "root");
        Directory.CreateDirectory(root);
        Put(root, "old甲.docx");
        Put(root, "old乙.dwg");
        var entries = new[] { new FileEntry("lib", "old甲.docx", "old甲.docx", false, 10, DateTime.UtcNow), new FileEntry("lib", "old乙.dwg", "old乙.dwg", false, 10, DateTime.UtcNow) };
        var requests = FileOperationService.BuildRename(entries, "old", "new", "前-", "-后", true, 7, true);
        Check(requests.Count == 2 && requests[0].DestinationRelativePath.EndsWith(".docx") && requests[1].DestinationRelativePath.EndsWith(".dwg"), "批量改名应保留扩展名。");
        Check(requests.All(r => r.DestinationRelativePath.Contains("new") && r.DestinationRelativePath.Contains("前-") && r.DestinationRelativePath.Contains("-后")), "批量改名应应用查找替换及前后缀。");
        var service = new FileOperationService(root);
        var results = await service.ExecuteAsync(requests, ConflictPolicy.Skip);
        Check(results.All(r => r.Success), "批量改名应逐项成功。");
        var partial = await service.ExecuteAsync([new FileRequest(FileAction.Copy, "不存在.txt", "失败.txt"), new FileRequest(FileAction.Copy, results[0].DestinationRelativePath, "成功.txt")], ConflictPolicy.Skip);
        Check(partial.Count == 2 && !partial[0].Success && partial[1].Success, "单项失败不得把整批伪报为成功或阻止后续健康项。");
        var cycle = service.Preview([new FileRequest(FileAction.Rename, results[0].DestinationRelativePath, results[1].DestinationRelativePath), new FileRequest(FileAction.Rename, results[1].DestinationRelativePath, results[0].DestinationRelativePath)], ConflictPolicy.KeepBoth);
        Check(cycle.All(p => !p.CanExecute), "循环改名应在预览拒绝。");
    }

    private static async Task TestRecycle(string directory)
    {
        var root = Path.Combine(directory, "recycle-fixture");
        Directory.CreateDirectory(root);
        var relative = "WorkLibrary-自动测试副本-" + Guid.NewGuid().ToString("N") + ".txt";
        var path = Put(root, relative, "自动测试创建的可丢弃副本，不包含真实工作资料。");
        var service = new FileOperationService(root);
        var result = await service.ExecuteAsync([new FileRequest(FileAction.Recycle, relative)], ConflictPolicy.Skip);
        Check(result.Single().Success, "回收站删除测试副本应成功：" + result.Single().Message);
        Check(!File.Exists(path), "成功进入回收站后源位置应不存在。");
        Check(!service.Preview([new FileRequest(FileAction.Recycle, "")], ConflictPolicy.Skip).Single().CanExecute, "资料库根目录回收站删除必须拒绝。");
    }

    private static async Task TestFolderTemplates(string directory)
    {
        var root = Path.Combine(directory, "资料库");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "项目"));
        var templates = new FolderTemplates(Path.Combine(directory, "settings", "templates.json"));
        var initial = templates.Load().Single();
        Check(initial.Folders.Length == 4 && initial.Folders[0] == "00甲方资料" && initial.Folders[3] == "03成果文件", "初始子文件夹模板应包含示例四项。");
        templates.Save([new FolderTemplate("管线项目", ["00输入", "01过程", "02检查", "03提交", "04往来"])]);
        var loaded = templates.Load().Single();
        Check(loaded.Name == "管线项目" && loaded.Folders.Length == 5, "模板名称、数量与文件夹名称应可修改且持久化。");
        var requests = FolderTemplates.Build("项目", loaded.Folders);
        var service = new FileOperationService(root);
        var created = await service.ExecuteAsync(requests, ConflictPolicy.Skip);
        Check(created.Count == 5 && created.All(r => r.Success), "一键创建应生成自定义数量的子文件夹。");
        var originalFile = Put(root, @"项目\00输入\既有资料.txt", "不能覆盖");
        var repeated = await service.ExecuteAsync(requests, ConflictPolicy.Skip);
        Check(repeated.All(r => !r.Success && r.Skipped), "再次创建应跳过已有目录。");
        Check(File.ReadAllText(originalFile) == "不能覆盖" && Directory.GetDirectories(Path.Combine(root, "项目")).Length == 5, "重复创建不得覆盖内容或产生额外目录。");
        foreach (var name in new[] { @"..\越界", @"层级\路径", "CON", "成果.", "重复" })
        {
            if (name == "重复") Throws(() => FolderTemplates.ValidateFolders([name, name]), "重名子文件夹应拒绝。");
            else Throws(() => FolderTemplates.ValidateFolders([name]), "模板无效名称应拒绝：" + name);
        }
        Throws(() => templates.Save([new FolderTemplate("相同", ["A"]), new FolderTemplate("相同", ["B"])]), "重复模板名称应拒绝。");
        Check(templates.Load().Single().Name == "管线项目", "保存无效模板不得破坏原模板。");
    }

    private sealed class ImmediateProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private static async Task TestLinksAndPrefixes(string directory)
    {
        using var store = Store(directory);
        var root = Path.Combine(directory, "资料库");
        Directory.CreateDirectory(root);
        var first = @"名称%_甲\资料.txt";
        var sibling = @"名称%_甲乙\资料.txt";
        Put(root, first, "first");
        Put(root, sibling, "sibling");
        Put(root, @"受保护目录\原先资料.txt", "old-index");
        var outside = Path.Combine(directory, "outside-library");
        Directory.CreateDirectory(outside);
        Put(outside, "不应扫描的外部文件.txt", "outside");
        var library = store.AddLibrary(root);
        var index = new IndexService(store);
        await index.ScanAsync(library, null, CancellationToken.None);
        store.SaveMetadata(new EntryMetadata(library.Id, first, "甲", "first"));
        store.SaveMetadata(new EntryMetadata(library.Id, sibling, "乙", "sibling"));
        Directory.Move(PathRules.Resolve(root, "名称%_甲"), PathRules.Resolve(root, "已移动%_甲"));
        store.ApplyPathChange(library.Id, "名称%_甲", "已移动%_甲");
        Check(store.GetMetadata(library.Id, @"已移动%_甲\资料.txt").Notes == "first", "通配字符目录应按字面更新子树。");
        Check(store.GetMetadata(library.Id, sibling).Notes == "sibling", "子树更新不得触及相似前缀的兄弟目录。");
        var protectedPath = PathRules.Resolve(root, "受保护目录");
        var savedPath = Path.Combine(directory, "保存的原目录");
        Directory.Move(protectedPath, savedPath);
        try { Directory.CreateSymbolicLink(protectedPath, outside); }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            skipped++;
            Directory.Move(savedPath, protectedPath);
            Console.WriteLine("SKIP symbolic link fixture: " + error.Message);
            return;
        }
        await index.ScanAsync(library, null, CancellationToken.None);
        Check(store.SearchEntries(library.Id, "不应扫描").Count == 0, "目录链接不得扫描资料库外部文件。");
        Check(store.SearchEntries(library.Id, "原先资料").Count == 1, "被目录链接替换的旧子树索引应保留待核对。");
        var service = new FileOperationService(root);
        Check(!service.Preview([new FileRequest(FileAction.Copy, @"受保护目录\不应扫描的外部文件.txt", "恶意复制.txt")], ConflictPolicy.Skip).Single().CanExecute, "文件操作不得经祖先目录链接逃出资料库。");
        Check(!service.Preview([new FileRequest(FileAction.Copy, sibling, @"受保护目录\写入外部.txt")], ConflictPolicy.Skip).Single().CanExecute, "文件操作不得经目标目录链接写入外部位置。");
        // Remove only the link itself before recursive fixture cleanup.
        Directory.Delete(protectedPath);
        Check(File.Exists(Path.Combine(outside, "不应扫描的外部文件.txt")), "移除测试链接不得删除目标内容。");
        Directory.Move(savedPath, protectedPath);
    }

    private static async Task TestLongPathAndLocks(string directory)
    {
        var root = Path.Combine(directory, "root");
        Directory.CreateDirectory(root);
        var parent = string.Join("\\", Enumerable.Range(0, 9).Select(i => "深层目录" + i + new string('甲', 18)));
        var source = parent + @"\超长路径原文件.txt";
        var destination = parent + @"\超长路径改名.txt";
        Put(root, source, "长路径内容");
        Check(PathRules.Resolve(root, source).Length > 260, "测试路径应确实超过传统 Windows 路径长度。");
        var service = new FileOperationService(root);
        var renamed = await service.ExecuteAsync([new FileRequest(FileAction.Rename, source, destination)], ConflictPolicy.Skip);
        Check(renamed.Single().Success && File.Exists(PathRules.Resolve(root, destination)), "超过260字符的路径应能重命名。");
        var readonlyPath = Put(root, "只读原文件.txt", "只读资料");
        var originalTimestamp = new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(readonlyPath, originalTimestamp);
        File.SetAttributes(readonlyPath, FileAttributes.ReadOnly);
        var readonlyCopy = await service.ExecuteAsync([new FileRequest(FileAction.Copy, "只读原文件.txt", "只读副本.txt")], ConflictPolicy.Skip);
        Check(readonlyCopy.Single().Success && File.ReadAllText(Path.Combine(root, "只读副本.txt")) == "只读资料", "只读源文件应能复制。");
        Check((File.GetAttributes(Path.Combine(root, "只读副本.txt")) & FileAttributes.ReadOnly) != 0, "复制应保留普通只读属性。");
        Check(File.GetLastWriteTimeUtc(Path.Combine(root, "只读副本.txt")) == originalTimestamp, "复制应保留原始修改时间。");
        File.SetAttributes(readonlyPath, FileAttributes.Normal);
        File.SetAttributes(Path.Combine(root, "只读副本.txt"), FileAttributes.Normal);
        Put(root, "占用原文件.txt", "file-lock");
        using (var locked = new FileStream(Path.Combine(root, "占用原文件.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var partial = await service.ExecuteAsync([new FileRequest(FileAction.Copy, "占用原文件.txt", "占用副本.txt"), new FileRequest(FileAction.Copy, "只读原文件.txt", "健康副本.txt")], ConflictPolicy.Skip);
            Check(!partial[0].Success && partial[1].Success, "文件被占用应逐项失败且继续健康项。");
            Check(!File.Exists(Path.Combine(root, "占用副本.txt")), "占用复制失败不得留下不完整副本。");
        }
        using var cancellation = new CancellationTokenSource();
        var requests = Enumerable.Range(1, 8).Select(i => new FileRequest(FileAction.CreateDirectory, "", "取消测试-" + i)).ToList();
        var result = await service.ExecuteAsync(requests, ConflictPolicy.Skip, new ImmediateProgress<OperationProgress>(p => { if (p.Completed >= 1) cancellation.Cancel(); }), cancellation.Token);
        Check(result.Count(r => r.Success) == 1 && result.Count(r => r.Skipped) == 7, "批量执行取消应保留首项成功并停止后续项。");
        Check(Directory.GetDirectories(root, "取消测试-*").Length == 1, "批量执行取消不得继续创建后续目录。");
    }

    private static async Task TestIncrementalRefresh(string directory)
    {
        using var store = Store(directory);
        var library = Fixture(store, directory);
        var index = new IndexService(store);
        await index.ScanAsync(library, null, CancellationToken.None);
        var unaffected = @"管理工作\名单.txt";
        File.Delete(PathRules.Resolve(library.RootPath, unaffected));
        Put(library.RootPath, @"技术标准\新增标准.txt", "新增标准正文");
        var added = await index.RefreshAsync(library, [@"技术标准\新增标准.txt"], null, CancellationToken.None);
        Check(added.Processed == 1 && added.Errors.Count == 0, "单文件变化应只索引该文件。");
        Check(store.SearchEntries(library.Id, "新增标准").Single().Length == new FileInfo(PathRules.Resolve(library.RootPath, @"技术标准\新增标准.txt")).Length, "新增文件应记录正确大小。");
        Check(store.SearchEntries(library.Id, "名单").Count == 1, "单文件刷新不得把无关目录的记录标记缺失。");
        Put(library.RootPath, @"技术标准\新增标准.txt", "更新后的更长标准正文abcdef");
        await index.RefreshAsync(library, [@"技术标准\新增标准.txt"], null, CancellationToken.None);
        Check(store.SearchEntries(library.Id, "新增标准").Single().Length == new FileInfo(PathRules.Resolve(library.RootPath, @"技术标准\新增标准.txt")).Length, "增量更新应刷新文件属性。");
        File.Delete(PathRules.Resolve(library.RootPath, @"技术标准\新增标准.txt"));
        await index.RefreshAsync(library, [@"技术标准\新增标准.txt"], null, CancellationToken.None);
        Check(store.SearchEntries(library.Id, "新增标准").Count == 0, "删除事件应使对应索引缺失。");
        Put(library.RootPath, @"新增目录\多层\新资料.txt");
        var folder = await index.RefreshAsync(library, ["新增目录", @"新增目录\多层"], null, CancellationToken.None);
        Check(folder.Processed == 3 && store.SearchEntries(library.Id, "新资料").Count == 1, "新增目录应递归索引且避免重叠重复扫描。");
        var source = @"技术工作\2026年\2026年1月 管线甲项目";
        var destination = @"技术工作\2026年\2026年1月 增量改名甲项目";
        var leaf = source + @"\第二层\第三层\成果_100%.txt";
        var project = new ProjectInfo(Guid.NewGuid().ToString("N"), library.Id, source, "甲项目");
        store.SaveProject(project);
        var category = store.GetCategories(project.Id).First();
        store.AddLink(category.Id, leaf);
        store.SaveMetadata(new EntryMetadata(library.Id, leaf, "增量", "增量备注"));
        Directory.Move(PathRules.Resolve(library.RootPath, source), PathRules.Resolve(library.RootPath, destination));
        Check(store.ReconcileExternalRename(library.Id, source, destination), "可靠改名事件应通过文件标识关联原项目。");
        await index.RefreshAsync(library, [source, destination], null, CancellationToken.None);
        var targetLeaf = destination + @"\第二层\第三层\成果_100%.txt";
        Check(store.GetProjects(library.Id).Single().RelativePath == destination && !store.GetProjects(library.Id).Single().Missing, "增量改名应保留项目且保持在线。");
        Check(store.GetMetadata(library.Id, targetLeaf).Notes == "增量备注" && store.GetLinks(category.Id).Single().RelativePath == targetLeaf, "增量改名应更新标签备注与分类关联。");
        Put(library.RootPath, @"技术标准\取消前记录.txt");
        await index.RefreshAsync(library, [@"技术标准\取消前记录.txt"], null, CancellationToken.None);
        File.Delete(PathRules.Resolve(library.RootPath, @"技术标准\取消前记录.txt"));
        for (var i = 0; i < 650; i++) Put(library.RootPath, $@"增量大目录\文件-{i:000}.txt");
        using var cancellation = new CancellationTokenSource();
        var cancelled = await index.RefreshAsync(library, [@"技术标准\取消前记录.txt", "增量大目录"], new ImmediateProgress<ScanProgress>(p => { if (p.Processed >= 200) cancellation.Cancel(); }), cancellation.Token);
        Check(cancelled.Cancelled && cancelled.Processed >= 200, "正在进行的增量扫描应支持取消。");
        Check(store.SearchEntries(library.Id, "取消前记录").Count == 1, "取消增量扫描不得提交本次缺失标记。");
    }

    private static Task TestPreferences(string directory)
    {
        var path = Path.Combine(directory, "settings", "preferences.json");
        var preferences = new PreferencesStore(path);
        var initial = preferences.Load();
        Check(initial.SearchEngine == "Auto" && initial.Hotkeys.Count == 20 && initial.Hotkeys["OpenSource"] == "Ctrl+Enter" && initial.Hotkeys["Paste"] == "Ctrl+V", "首次使用应提供默认搜索方式和二十项快捷键，包括 Windows 文件操作。");
        Check(!File.Exists(path), "读取默认设置不应自动写入文件。");
        var bindings = initial.Hotkeys.ToDictionary(x => x.Key, x => x.Value); bindings["Search"] = "Ctrl+Shift+F"; bindings["Classify"] = "";
        preferences.Save(initial with { SearchEngine = "Local", Hotkeys = bindings, ProjectCategoryDefaults = ["原始资料", "最终成果"], ExplorerTabsExtensionAccepted = true });
        var loaded = new PreferencesStore(path).Load();
        Check(loaded.SearchEngine == "Local" && loaded.Hotkeys["Search"] == "Ctrl+Shift+F" && loaded.Hotkeys["Classify"] == "", "自定义及取消快捷键应持久化。");
        Check(loaded.ProjectCategoryDefaults.SequenceEqual(new[] { "原始资料", "最终成果" }) && loaded.ExplorerTabsExtensionAccepted, "默认资料分类和扩展使用设置应持久化。");
        var duplicate = loaded.Hotkeys.ToDictionary(x => x.Key, x => x.Value); duplicate["NewFolder"] = "ctrl + shift + f";
        Throws(() => preferences.Save(loaded with { Hotkeys = duplicate }), "忽略大小写与空格后重复的快捷键应拒绝。");
        Throws(() => preferences.Save(loaded with { SearchEngine = "Invalid" }), "无效搜索方式应拒绝。");
        Throws(() => preferences.Save(loaded with { ProjectCategoryDefaults = ["成果", " 成果 "] }), "重复默认分类应拒绝。");
        Check(preferences.Load().Hotkeys["NewFolder"] == "Ctrl+Shift+N", "保存无效设置应保持原文件可用。");
        File.WriteAllText(path, "{\"SearchEngine\":\"Local\",\"Hotkeys\":{\"Search\":\"Ctrl+Alt+F\"}}");
        var migrated = preferences.Load();
        Check(migrated.Hotkeys.Count == 20 && migrated.Hotkeys["Search"] == "Ctrl+Alt+F" && migrated.Hotkeys["NewTab"] == "Ctrl+T" && migrated.Hotkeys["Properties"] == "Alt+Enter", "旧设置缺少新增快捷键时应补充默认值。");
        preferences.Save(migrated with { ProjectCategoryDefaults = [] });
        Check(preferences.Load().ProjectCategoryDefaults.Length == 0, "允许关闭新项目默认虚拟分类。");
        return Task.CompletedTask;
    }

    private static async Task TestProjectKindsAndMigration(string directory)
    {
        string libraryId, projectId, database;
        var projectPath = @"技术工作\2026年\2026年1月 管线甲项目";
        using (var store = Store(directory))
        {
            var library = Fixture(store, directory); libraryId = library.Id; database = store.DatabasePath;
            Put(library.RootPath, @"技术工作\独立项目\资料.txt");
            Put(library.RootPath, @"技术工作\单文件项目.docx");
            Put(library.RootPath, @"技术工作\2026年\2026年3月 单文件成果.dwg");
            var index = new IndexService(store); await index.ScanAsync(library, null, CancellationToken.None);
            var candidates = index.DiscoverProjects(library);
            Check(candidates.Any(x => x.RelativePath == @"技术工作\独立项目" && !x.IsFile), "非年度目录下的独立项目应识别为候选。");
            Check(candidates.Any(x => x.RelativePath == @"技术工作\单文件项目.docx" && x.IsFile), "技术工作下单文件应允许识别为项目候选。");
            Check(candidates.Any(x => x.RelativePath.EndsWith("单文件成果.dwg") && x.Year == 2026 && x.Month == 3 && x.IsFile), "年度目录下单文件项目应提取年月。");
            var fileProject = new ProjectInfo(Guid.NewGuid().ToString("N"), library.Id, @"技术工作\单文件项目.docx", "单文件项目");
            store.SaveProject(fileProject);
            Check(store.GetProjects(library.Id).Single().IsFile, "已存在的文件项目应自动记录文件类型。");
            var category = store.GetCategories(fileProject.Id).First(); store.AddLink(category.Id, @"技术标准\标准A.txt");
            Check(store.GetLinks(category.Id).Single().RelativePath == @"技术标准\标准A.txt", "文件项目可以关联同资料库其他资料。");
            store.RemoveProject(fileProject.Id);
            projectId = Guid.NewGuid().ToString("N"); store.SaveProject(new ProjectInfo(projectId, library.Id, projectPath, "旧版项目", 2026, 1, Notes: "升级保留备注"));
            store.SaveMetadata(new EntryMetadata(library.Id, projectPath, "旧标签", "旧备注", true));
        }
        using (var legacy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
        {
            legacy.Open(); using var change = legacy.CreateCommand(); change.CommandText = "ALTER TABLE projects DROP COLUMN is_file; PRAGMA user_version=1;"; change.ExecuteNonQuery();
        }
        var legacyBackup = Path.Combine(directory, "v1-backup.sqlite"); File.Copy(database, legacyBackup);
        using (var migrated = Store(directory))
        {
            Check(migrated.GetProjects(libraryId).Single().Id == projectId && migrated.GetProjects(libraryId).Single().Notes == "升级保留备注", "v1自动升级应保留项目档案。");
            Check(!migrated.GetProjects(libraryId).Single().IsFile && migrated.GetCategories(projectId).Count == 4 && migrated.GetMetadata(libraryId, projectPath).Favorite, "v1自动升级应保留分类收藏并默认目录项目类型。");
            migrated.Restore(legacyBackup);
            Check(migrated.GetProjects(libraryId).Single().Notes == "升级保留备注" && migrated.GetMetadata(libraryId, projectPath).Notes == "旧备注", "v1备份恢复应升级且保留管理信息。");
        }
    }

    private static async Task TestSearchEngines(string directory)
    {
        using var store = Store(directory); var library = Fixture(store, directory); var index = new IndexService(store);
        await index.ScanAsync(library, null, CancellationToken.None); var search = new SearchService(store); await search.WarmAsync(library);
        var local = await search.SearchAsync(library, "100%", "Local", 0, 300, CancellationToken.None);
        Check(local.Engine == "Local" && !local.Fallback && local.Items.Count == 1, "本地搜索应按字面处理百分号。");
        var fullPath = await search.SearchAsync(library, @"第二层\第三层", "Local", 0, 300, CancellationToken.None);
        Check(fullPath.Items.Any(x => x.Name == "成果_100%.txt"), "本地搜索应匹配完整相对路径。");
        var automatic = await search.SearchAsync(library, "任务书", "Auto", 0, 300, CancellationToken.None);
        Check(automatic.Items.Count == 1 && automatic.Engine is "Local" or "Everything", "自动搜索应返回范围内资料。");
        Put(library.RootPath, @"技术标准\缓存新增资料.txt"); await index.RefreshAsync(library, [@"技术标准\缓存新增资料.txt"], null, CancellationToken.None);
        Check((await search.SearchAsync(library, "缓存新增", "Local", 0, 300, CancellationToken.None)).Items.Count == 1, "增量扫描后搜索缓存应及时更新。");
        File.Delete(PathRules.Resolve(library.RootPath, @"技术标准\缓存新增资料.txt")); await index.RefreshAsync(library, [@"技术标准\缓存新增资料.txt"], null, CancellationToken.None);
        Check((await search.SearchAsync(library, "缓存新增", "Local", 0, 300, CancellationToken.None)).Items.Count == 0, "删除刷新后搜索缓存不应显示过期文件。");
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        var threw = false; try { await search.SearchAsync(library, "项目", "Local", 0, 300, cancellation.Token); } catch (OperationCanceledException) { threw = true; }
        Check(threw, "搜索应响应取消令牌。");
    }

    private static Task TestActionTargets(string directory)
    {
        var root = Path.Combine(directory, "资料库"); Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "普通资料", "选中目录")); Put(root, @"文件项目\项目.docx");
        var library = new LibraryInfo("lib", "测试", root);
        var selectedFolder = new FileEntry(library.Id, @"普通资料\选中目录", "选中目录", true, 0, DateTime.UtcNow);
        Check(ActionTargets.ResolveFolder(library, "普通资料", null, null) == "普通资料", "未登记项目的当前目录应能成为操作目标。");
        Check(ActionTargets.ResolveFolder(library, "其他目录", selectedFolder, null) == selectedFolder.RelativePath, "选中的目录应优先成为操作目标。");
        Check(ActionTargets.ResolveSubject(library, "普通资料", null) == "普通资料", "没有选中项时当前目录应成为分类或打开目标。");
        var fileProject = new ProjectInfo("p", library.Id, @"文件项目\项目.docx", "文件项目", IsFile: true);
        Check(ActionTargets.ResolveFolder(library, "其他目录", null, fileProject) == "文件项目", "文件项目的父目录应成为创建目录目标。");
        File.Delete(PathRules.Resolve(root, fileProject.RelativePath));
        Check(ActionTargets.ResolveFolder(library, "其他目录", null, fileProject) == "文件项目", "离线文件项目仍应按文件类型解析父目录。");
        Throws(() => ActionTargets.ResolveFolder(library, "普通资料", selectedFolder with { LibraryId = "other" }, null), "其他资料库的选中项应拒绝。");
        Throws(() => ActionTargets.ResolveFolder(library, "普通资料", null, fileProject with { LibraryId = "other" }), "其他资料库的项目应拒绝。");
        Throws(() => ActionTargets.ResolveSubject(library, "普通资料", selectedFolder with { RelativePath = @"..\outside" }), "操作目标不得越过资料库范围。");
        return Task.CompletedTask;
    }

    private static async Task TestStress(string directory)
    {
        var root = Path.Combine(directory, "stress-root");
        Directory.CreateDirectory(root);
        var generation = Stopwatch.StartNew();
        for (var folder = 0; folder < 100; folder++)
        {
            var parent = Path.Combine(root, "资料-" + folder.ToString("000"));
            Directory.CreateDirectory(parent);
            for (var file = 0; file < 1000; file++) using (File.Create(Path.Combine(parent, $"文件-{file:0000}.txt"))) { }
        }
        Console.WriteLine($"STRESS created 100,000 zero-byte files in {generation.Elapsed.TotalSeconds:F2} s.");
        using var store = Store(directory);
        var library = store.AddLibrary(root, "十万文件测试");
        var index = new IndexService(store);
        var scanTime = Stopwatch.StartNew();
        var report = await index.ScanAsync(library, null, CancellationToken.None);
        Check(!report.Cancelled && report.Errors.Count == 0 && report.Processed >= 100000, "十万文件扫描应完整完成。");
        var searchTime = Stopwatch.StartNew();
        var matches = store.SearchEntries(library.Id, "文件-0999.txt", 0, 300);
        var queryMilliseconds = searchTime.ElapsedMilliseconds;
        Check(matches.Count == 100, "压力数据名称搜索应完整命中一百项。");
        Check(store.ListEntries(library.Id, "资料-000", 300, 300).Count == 300, "压力数据分页应按请求返回。");
        Console.WriteLine($"STRESS scan {report.Processed:N0} entries in {scanTime.Elapsed.TotalSeconds:F2} s; search {queryMilliseconds} ms; process working set {Process.GetCurrentProcess().WorkingSet64 / 1048576d:F1} MB.");
        var search = new SearchService(store); var warm = Stopwatch.StartNew(); await search.WarmAsync(library);
        var warmMilliseconds = warm.ElapsedMilliseconds; var durations = new List<long>();
        for (var i = 0; i < 10; i++)
        {
            var clock = Stopwatch.StartNew(); var response = await search.SearchAsync(library, $"文件-{999 - i:0000}.txt", "Local", 0, 300, CancellationToken.None);
            durations.Add(clock.ElapsedMilliseconds); Check(response.Items.Count == 100 && response.Engine == "Local" && !response.Fallback, "十万级内存缓存搜索应准确命中。");
        }
        Console.WriteLine($"STRESS v1.1 cached Local search warm {warmMilliseconds} ms; median {durations.Order().ElementAt(5)} ms; max {durations.Max()} ms; working set {Process.GetCurrentProcess().WorkingSet64 / 1048576d:F1} MB.");
    }
}

using Microsoft.Data.Sqlite;
using WorkLibrary.Core;

internal static class ProjectRemovalTests
{
    internal static async Task Run(string directory, Action<bool, string> check)
    {
        var database = Path.Combine(directory, "management", "worklibrary.sqlite");
        var root = Path.Combine(directory, "资料库一");
        var otherRoot = Path.Combine(directory, "资料库二");
        Directory.CreateDirectory(root); Directory.CreateDirectory(otherRoot);
        void Put(string baseRoot, string path, string body)
        {
            var full = PathRules.Resolve(baseRoot, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!); File.WriteAllText(full, body);
        }
        const string folder = @"技术工作\2026年项目\移除目录项目";
        const string nested = folder + @"\嵌套项目";
        const string file = @"技术工作\2026年项目\移除单文件.txt";
        const string retained = @"技术工作\2026年项目\保留项目";
        Put(root, folder + @"\原资料\成果.txt", "原目录资料正文");
        Put(root, nested + @"\资料.txt", "独立嵌套项目正文");
        Put(root, file, "单文件项目原正文");
        Put(root, retained + @"\资料.txt", "保留项目正文");
        Put(otherRoot, @"外库项目\资料.txt", "另一资料库正文");
        using var store = new WorkspaceStore(database);
        var library = store.AddLibrary(root);
        var otherLibrary = store.AddLibrary(otherRoot);
        await new IndexService(store).ScanAsync(library, null, CancellationToken.None);
        await new IndexService(store).ScanAsync(otherLibrary, null, CancellationToken.None);
        var removed = new ProjectInfo("remove-folder", library.Id, folder, "待移除目录项目", 2026, 10, "联合测绘", "进行中", "客户甲", Tags: "项目标签", Notes: "项目备注");
        var removedFile = new ProjectInfo("remove-file", library.Id, file, "待移除单文件", IsFile: true);
        var keep = new ProjectInfo("keep", library.Id, retained, "保留项目");
        var keepNested = new ProjectInfo("keep-nested", library.Id, nested, "独立嵌套项目");
        var keepForeign = new ProjectInfo("keep-foreign", otherLibrary.Id, "外库项目", "另一资料库项目");
        foreach (var project in new[] { removed, removedFile, keep, keepNested, keepForeign }) store.SaveProject(project);
        foreach (var relative in new[] { folder, folder + @"\原资料\成果.txt", nested + @"\资料.txt", file, retained + @"\资料.txt" })
            store.SaveMetadata(new EntryMetadata(library.Id, relative, "保留标签 " + relative, "保留备注 " + relative, true));
        store.SaveMetadata(new EntryMetadata(otherLibrary.Id, @"外库项目\资料.txt", "外库标签", "外库备注", true));
        foreach (var project in new[] { removed, removedFile, keep, keepNested, keepForeign })
        {
            var category = store.GetCategories(project.Id).First();
            var path = project.Id switch
            {
                "remove-folder" => folder + @"\原资料\成果.txt",
                "remove-file" => file,
                "keep-nested" => nested + @"\资料.txt",
                "keep-foreign" => @"外库项目\资料.txt",
                _ => retained + @"\资料.txt"
            };
            store.AddLink(category.Id, path);
        }
        var beforeLibraries = Dump("libraries");
        var beforeEntries = Dump("entries");
        var beforeMetadata = Dump("metadata");
        var beforeProjects = Dump("projects");
        var beforeCategories = Dump("categories");
        var beforeLinks = Dump("links");
        var beforeFiles = Fingerprints(root, otherRoot);
        var categoriesToRemove = store.GetCategories(removed.Id).Concat(store.GetCategories(removedFile.Id)).Select(c => c.Id).ToHashSet();
        var retainedCategories = new[] { keep, keepNested, keepForeign }.ToDictionary(p => p.Id, p => store.GetCategories(p.Id));
        var retainedLinks = retainedCategories.SelectMany(p => p.Value).ToDictionary(c => c.Id, c => store.GetLinks(c.Id));

        void Unchanged(string context)
        {
            check(beforeProjects.SequenceEqual(Dump("projects")), context + "：全部项目应当原子回滚。");
            check(beforeCategories.SequenceEqual(Dump("categories")), context + "：分类应当原子回滚。");
            check(beforeLinks.SequenceEqual(Dump("links")), context + "：资料关联应当原子回滚。");
        }
        void Reject(string lib, IReadOnlyList<string> ids, string context)
        {
            var threw = false;
            try { store.RemoveProjects(lib, ids); } catch (ArgumentException) { threw = true; }
            check(threw, context + "：应拒绝无效批量请求。"); Unchanged(context);
        }
        Reject(library.Id, [removed.Id, "does-not-exist", removedFile.Id], "混合不存在的项目 ID");
        Reject(library.Id, [removed.Id, keepForeign.Id], "混合其他资料库项目");
        Reject("does-not-exist", [removed.Id], "不存在的资料库");
        Reject(" ", [removed.Id], "空白资料库 ID");
        Reject(library.Id, [removed.Id, " "], "空白项目 ID");
        check(store.RemoveProjects(library.Id, []) == 0, "空选中列表应返回零且保持数据。"); Unchanged("空选中列表");
        check(store.RemoveProjects(library.Id, [removed.Id, removedFile.Id, removed.Id]) == 2, "选中项目去重后应返回实际移除数量。");
        check(store.GetProjects(library.Id).Select(p => p.Id).Order().SequenceEqual(new[] { keep.Id, keepNested.Id }.Order()), "只能移除明确选中的项目，独立嵌套项目必须保留。");
        check(store.GetProjects(otherLibrary.Id).Single() == keepForeign, "其他资料库项目必须原样保留。");
        check(store.GetCategories(removed.Id).Count == 0 && store.GetCategories(removedFile.Id).Count == 0, "移除项目应级联清除其虚拟分类。");
        foreach (var categoryId in categoriesToRemove) check(store.GetLinks(categoryId).Count == 0, "移除项目应级联清除其分类关联。");
        foreach (var pair in retainedCategories) check(store.GetCategories(pair.Key).SequenceEqual(pair.Value), "其他项目的分类必须原样保留。");
        foreach (var pair in retainedLinks) check(store.GetLinks(pair.Key).SequenceEqual(pair.Value), "其他项目的资料关联必须原样保留。");
        check(beforeLibraries.SequenceEqual(Dump("libraries")), "移除项目不能移除或改动任何资料库。");
        check(beforeEntries.SequenceEqual(Dump("entries")), "移除项目不能移除或改动任何文件与目录索引。");
        check(beforeMetadata.SequenceEqual(Dump("metadata")), "移除项目不能改动收藏、标签、备注。");
        check(store.ListFavorites(library.Id).Count == 5 && store.ListFavorites(otherLibrary.Id).Count == 1, "项目移除后原文件和文件夹收藏必须继续可见。");
        check(beforeFiles.SequenceEqual(Fingerprints(root, otherRoot)), "移除项目不能改动原文件正文、文件修改时间、目录结构或目录修改时间。");
        var reregistered = removed with { Id = "reregistered", DisplayName = "重新登记目录项目" };
        var reregisteredFile = removedFile with { Id = "reregistered-file" };
        store.SaveProject(reregistered); store.SaveProject(reregisteredFile);
        check(store.GetProjects(library.Id).Count == 4 && store.GetProjects(library.Id).Any(p => p.Id == reregistered.Id), "移除后原目录应可重新登记。");
        check(store.GetProjects(library.Id).Single(p => p.Id == reregisteredFile.Id).IsFile, "移除后单文件应可重新登记并保持文件类型。");
        check(store.GetCategories(reregistered.Id).Count == 4 && store.GetCategories(reregistered.Id).All(c => store.GetLinks(c.Id).Count == 0), "重新登记应建立新的默认分类，不恢复旧的分类关联。");
        check(beforeMetadata.SequenceEqual(Dump("metadata")) && beforeEntries.SequenceEqual(Dump("entries")), "重新登记仍必须保留原文件索引及收藏标签备注。");

        string[] Dump(string table)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open(); using var command = connection.CreateCommand(); command.CommandText = "SELECT * FROM " + table + " ORDER BY rowid";
            using var reader = command.ExecuteReader(); var rows = new List<string>();
            while (reader.Read()) rows.Add(string.Join("\u001f", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "<NULL>" : reader.GetValue(i).ToString())));
            return rows.ToArray();
        }
    }

    private static string[] Fingerprints(params string[] roots)
    {
        var rows = new List<string>();
        foreach (var root in roots)
        {
            foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).Prepend(root))
                rows.Add("DIR\t" + directory + "\t" + Directory.GetLastWriteTimeUtc(directory).Ticks);
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                rows.Add("FILE\t" + file + "\t" + File.GetLastWriteTimeUtc(file).Ticks + "\t" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))));
        }
        return rows.Order(StringComparer.Ordinal).ToArray();
    }
}

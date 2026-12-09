using WorkLibrary.Core;

internal static class SearchScopeTests
{
    public static async Task Run(string directory, Action<bool, string> check)
    {
        var root = Path.Combine(directory, "library"); Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "项目A")); Directory.CreateDirectory(Path.Combine(root, "项目AB"));
        var store = new WorkspaceStore(Path.Combine(directory, "workspace.db")); var library = store.AddLibrary(root);
        for (var i=0; i<307; i++) File.WriteAllText(Path.Combine(root,"项目A",$"成果{i:000}.txt"), "sample");
        for (var i=0; i<8; i++) File.WriteAllText(Path.Combine(root,"项目AB",$"成果{i:000}.txt"), "sample");
        await new IndexService(store).ScanAsync(library, null, CancellationToken.None);
        var search = new SearchService(store);
        var first = await search.SearchAsync(library,"成果","Local",0,300,CancellationToken.None,"项目A");
        var next = await search.SearchAsync(library,"成果","Local",300,300,CancellationToken.None,"项目A");
        check(first.Items.Count==300&&next.Items.Count==7,"目录范围应在分页前应用");
        check(first.Items.Concat(next.Items).All(x=>x.RelativePath.StartsWith("项目A\\")),"相似前缀目录不应混入");
        store.SaveMetadata(new(library.Id,"项目A\\成果000.txt", "专属标签"));
        store.SaveMetadata(new(library.Id,"项目AB\\成果000.txt", "专属标签"));
        var tags = await search.SearchAsync(library,"专属标签","Local",0,300,CancellationToken.None,"项目A");
        check(tags.Items.Count==1&&tags.Items[0].RelativePath.StartsWith("项目A\\"),"标签命中也应遵守目录范围");
        var all = await search.SearchAsync(library,"成果","Local",0,1000,CancellationToken.None);
        check(all.Items.Count==315,"整库搜索仍能找到所有结果");
    }
}

namespace WorkLibrary.Core;

public static class ActionTargets
{
    public static string ResolveSubject(LibraryInfo library,string currentRelative,FileEntry? selected)
    {
        if(selected!=null&&selected.LibraryId!=library.Id)throw new ArgumentException("选中资料属于其他资料库。");
        var subject=selected?.RelativePath??currentRelative;
        return PathRules.Relative(library.RootPath,PathRules.Resolve(library.RootPath,subject));
    }
    public static string ResolveFolder(LibraryInfo library,string currentRelative,FileEntry? selected,ProjectInfo? project)
    {
        if(selected!=null&&selected.LibraryId!=library.Id)throw new ArgumentException("选中资料属于其他资料库。");
        if(project!=null&&project.LibraryId!=library.Id)throw new ArgumentException("项目属于其他资料库。");
        var folder=selected!=null?selected.IsDirectory?selected.RelativePath:Path.GetDirectoryName(selected.RelativePath)??"":project!=null?project.IsFile||File.Exists(PathRules.Resolve(library.RootPath,project.RelativePath))?Path.GetDirectoryName(project.RelativePath)??"":project.RelativePath:currentRelative;
        return PathRules.Relative(library.RootPath,PathRules.Resolve(library.RootPath,folder));
    }
    public static string SourceFolder(LibraryInfo library,FileEntry entry)
    {
        if(entry.LibraryId!=library.Id)throw new ArgumentException("选中资料属于其他资料库。");
        return PathRules.Resolve(library.RootPath,entry.IsDirectory?entry.RelativePath:Path.GetDirectoryName(entry.RelativePath)??"");
    }
}

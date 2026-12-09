using System.Text.Json;

namespace WorkLibrary.Core;
public sealed record FolderTemplate(string Name, string[] Folders);
public sealed class FolderTemplates
{
    private readonly string path;
    public FolderTemplates(string path) => this.path = path;
    public List<FolderTemplate> Load()
    {
        if (!File.Exists(path)) return [new("通用项目", ["00甲方资料", "01原始数据", "02xx过程数据", "03成果文件"])];
        return JsonSerializer.Deserialize<List<FolderTemplate>>(File.ReadAllText(path)) ?? [];
    }
    public void Save(IReadOnlyList<FolderTemplate> templates)
    {
        foreach(var t in templates)
        {
            if(string.IsNullOrWhiteSpace(t.Name))throw new ArgumentException("模板名称不能为空。");
            ValidateFolders(t.Folders);
        }
        if(templates.Select(x=>x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=templates.Count)throw new ArgumentException("模板名称不能重复。");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary=path+".tmp";File.WriteAllText(temporary,JsonSerializer.Serialize(templates,new JsonSerializerOptions{WriteIndented=true}));File.Move(temporary,path,true);
    }
    public static string[] ValidateFolders(IEnumerable<string> folders)
    {
        var names=folders.Select(x=>x.Trim()).Where(x=>x.Length>0).ToArray();
        foreach(var name in names)PathRules.ValidateName(name);
        if(names.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=names.Length)throw new ArgumentException("子文件夹名称不能重复。");
        return names;
    }
    public static List<FileRequest> Build(string projectRelativePath,IEnumerable<string> folders)
        =>ValidateFolders(folders).Select(x=>new FileRequest(FileAction.CreateDirectory,"",Path.Combine(projectRelativePath,x))).ToList();
}

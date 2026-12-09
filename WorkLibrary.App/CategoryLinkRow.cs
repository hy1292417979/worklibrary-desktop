using System.IO;
using WorkLibrary.Core;

namespace WorkLibrary.App;

internal sealed record CategoryLinkRow(CategoryLink Link, string Name, string Kind, string FullPath, bool IsAvailable, bool IsDirectory, string Availability, string AvailabilityDetail)
{
    public string RelativePath => Link.RelativePath;
    public static CategoryLinkRow Read(LibraryInfo library, CategoryLink link)
    {
        var name = Path.GetFileName(link.RelativePath.TrimEnd('\\')); if (name.Length == 0) name = library.Name;
        var full = "";
        try
        {
            full = PathRules.Resolve(library.RootPath, link.RelativePath); var directory = (File.GetAttributes(full) & FileAttributes.Directory) != 0;
            return new CategoryLinkRow(link, name, directory ? "文件夹" : "文件", full, true, directory, "可用", full);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        { return new CategoryLinkRow(link, name, "—", full, false, false, "不可用", "当前位置不存在或无法访问：" + error.Message); }
    }
}

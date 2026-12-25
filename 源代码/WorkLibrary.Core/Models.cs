namespace WorkLibrary.Core;

public sealed record LibraryInfo(string Id, string Name, string RootPath, string TechnicalRelativePath = "");
public sealed record FileEntry(string LibraryId, string RelativePath, string Name, bool IsDirectory, long Length, DateTime ModifiedUtc, bool Missing = false, string? Identity = null)
{
    public string Kind => IsDirectory ? "文件夹" : Path.GetExtension(Name).TrimStart('.').ToUpperInvariant();
    public string SizeText => IsDirectory ? "—" : Length < 1024 ? $"{Length} B" : Length < 1048576 ? $"{Length / 1024d:F1} KB" : Length < 1073741824 ? $"{Length / 1048576d:F1} MB" : $"{Length / 1073741824d:F2} GB";
    public string ModifiedText => ModifiedUtc == DateTime.MinValue ? "—" : ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}
public sealed record EntryMetadata(string LibraryId, string RelativePath, string Tags = "", string Notes = "", bool Favorite = false);
public sealed record ProjectInfo(string Id, string LibraryId, string RelativePath, string DisplayName, int? Year = null, int? Month = null, string Types = "", string Status = "未设置", string Customer = "", string Region = "", string Tags = "", string Notes = "", bool Missing = false, bool IsFile = false)
{
    public string ArchiveText => Year.HasValue ? Month.HasValue ? $"{Year}-{Month:00}" : $"{Year}" : "待确认";
}
public sealed record ProjectCandidate(string RelativePath, string DisplayName, int? Year, int? Month, bool IsFile = false, string SuggestedTypes = "");
public sealed record SearchResult(List<FileEntry> Items, string Engine, long ElapsedMilliseconds, bool Fallback);
public sealed record CategoryInfo(string Id, string ProjectId, string Name);
public sealed record CategoryLink(string Id, string CategoryId, string RelativePath);
public sealed record ScanProgress(long Processed, string CurrentPath, int Errors, bool Complete = false);
public sealed record ScanReport(long Processed, bool Cancelled, IReadOnlyList<string> Errors);
public sealed record OperationLog(string Id, DateTime TimeUtc, string LibraryId, string Kind, string Source, string Destination, string Status, string Detail);
public enum FileAction { CreateDirectory, Copy, Move, Rename, Recycle }
public enum ConflictPolicy { Skip, KeepBoth }
public sealed record FileRequest(FileAction Action, string SourceRelativePath, string DestinationRelativePath = "");
public sealed record FilePreview(FileRequest Request, string SourceFullPath, string DestinationFullPath, bool CanExecute, string Message);
public sealed record FileResult(FileRequest Request, bool Success, bool Skipped, string DestinationRelativePath, string Message);
public sealed record OperationProgress(int Completed, int Total, string Current);

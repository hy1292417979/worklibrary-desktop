namespace WorkLibrary.Core;

/// <summary>Reads display/index timestamps without rejecting files with out-of-range Windows dates.</summary>
internal static class FileTimestamps
{
    public static DateTime ReadModifiedUtc(FileSystemInfo info)
    {
        try { return info.LastWriteTimeUtc; }
        catch (ArgumentOutOfRangeException error) when (error.ParamName == "fileTime")
        {
            // The file still exists. Treat only its date as unknown; retain the
            // entry and continue scanning its children without changing disk metadata.
            return DateTime.MinValue;
        }
    }
}

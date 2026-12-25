using System.Text.Json;

namespace WorkLibrary.Core;

/// <summary>A persisted shortcut to a folder, project or project category.</summary>
public sealed record QuickAccessItem(
    string LibraryId,
    string RelativePath,
    string TargetKind,
    string DisplayName,
    string? ProjectId = null,
    string? CategoryId = null,
    bool IsPinned = false,
    DateTime LastAccessUtc = default)
{
    public string Key => $"{LibraryId}\n{TargetKind}\n{ProjectId}\n{CategoryId}\n{RelativePath}";
    public string PinText => IsPinned ? "固定" : "";
    public string DisplayLabel => (IsPinned ? "★ " : "") + DisplayName;
}

/// <summary>Small JSON-backed quick-entry store. It never changes source files.</summary>
public sealed class QuickAccessStore
{
    private readonly object gate = new();
    private readonly string path;
    private readonly int maxRecent;
    private readonly int maxPinned;
    private List<QuickAccessItem> items;

    public QuickAccessStore(string path, int maxRecent = 20, int maxPinned = 10)
    {
        this.path = Path.GetFullPath(path);
        this.maxRecent = Math.Max(1, maxRecent);
        this.maxPinned = Math.Max(1, maxPinned);
        items = Read();
    }

    public IReadOnlyList<QuickAccessItem> List(string? libraryId = null)
    {
        lock (gate)
            return items.Where(x => libraryId == null || x.LibraryId.Equals(libraryId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.IsPinned).ThenByDescending(x => x.LastAccessUtc).ThenBy(x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public QuickAccessItem? Touch(QuickAccessItem item)
    {
        lock (gate)
        {
            var normalized = item with
            {
                RelativePath = Normalize(item.RelativePath),
                LastAccessUtc = DateTime.UtcNow
            };
            var existing = items.FirstOrDefault(x => x.Key.Equals(normalized.Key, StringComparison.OrdinalIgnoreCase));
            if (existing != null) normalized = normalized with { IsPinned = existing.IsPinned };
            items.RemoveAll(x => x.Key.Equals(normalized.Key, StringComparison.OrdinalIgnoreCase));
            items.Add(normalized);
            Prune();
            Save();
            return items.FirstOrDefault(x => x.Key.Equals(normalized.Key, StringComparison.OrdinalIgnoreCase));
        }
    }

    public bool SetPinned(string libraryId, string targetKind, string relativePath, bool pinned, string? projectId = null, string? categoryId = null)
    {
        lock (gate)
        {
            var key = new QuickAccessItem(libraryId, Normalize(relativePath), targetKind, "", projectId, categoryId).Key;
            var index = items.FindIndex(x => x.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (index < 0) return false;
            if (pinned && !items[index].IsPinned && items.Count(x => x.IsPinned) >= maxPinned) return false;
            items[index] = items[index] with { IsPinned = pinned, LastAccessUtc = DateTime.UtcNow };
            Prune(); Save(); return true;
        }
    }

    public bool Remove(QuickAccessItem item)
    {
        lock (gate)
        {
            var count = items.RemoveAll(x => x.Key.Equals(item.Key, StringComparison.OrdinalIgnoreCase));
            if (count == 0) return false;
            Save(); return true;
        }
    }

    private void Prune()
    {
        var pinned = items.Where(x => x.IsPinned).OrderByDescending(x => x.LastAccessUtc).ToList();
        if (pinned.Count > maxPinned)
            foreach (var old in pinned.Skip(maxPinned)) items.Remove(old);
        var recent = items.Where(x => !x.IsPinned).OrderByDescending(x => x.LastAccessUtc).ToList();
        if (recent.Count > maxRecent)
            foreach (var old in recent.Skip(maxRecent)) items.Remove(old);
    }

    private List<QuickAccessItem> Read()
    {
        try
        {
            if (!File.Exists(path)) return [];
            var loaded = JsonSerializer.Deserialize<List<QuickAccessItem>>(File.ReadAllText(path)) ?? [];
            return loaded.Where(x => !string.IsNullOrWhiteSpace(x.LibraryId) && !string.IsNullOrWhiteSpace(x.TargetKind))
                .Select(x => x with { RelativePath = Normalize(x.RelativePath), LastAccessUtc = x.LastAccessUtc == default ? DateTime.UtcNow : x.LastAccessUtc.ToUniversalTime() })
                .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Select(x => x.OrderByDescending(y => y.LastAccessUtc).First()).ToList();
        }
        catch { return []; }
    }

    private void Save()
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temporary = full + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(temporary, JsonSerializer.Serialize(items, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, full, true);
    }

    private static string Normalize(string relative) => string.IsNullOrWhiteSpace(relative) || relative == "." ? "" : relative.Replace('/', '\\').Trim('\\');
}

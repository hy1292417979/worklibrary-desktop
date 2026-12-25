using System.Text.Json;

namespace WorkLibrary.Core;

public sealed record AppPreferences
{
    public string SearchEngine { get; init; } = "Auto";
    public Dictionary<string, string> Hotkeys { get; init; } = DefaultHotkeys();
    public string[] ProjectCategoryDefaults { get; init; } = ["甲方资料", "原始数据", "过程资料", "成果资料"];
    public bool ExplorerTabsExtensionAccepted { get; init; }

    public static Dictionary<string, string> DefaultHotkeys() => new(StringComparer.Ordinal)
    {
        ["Search"] = "Ctrl+F", ["NewFolder"] = "Ctrl+Shift+N", ["CreateSubfolders"] = "Ctrl+Shift+M",
        ["Classify"] = "Ctrl+Shift+C", ["Rename"] = "F2", ["Delete"] = "Delete", ["Up"] = "Alt+Up",
        ["Refresh"] = "F5", ["OpenSource"] = "Ctrl+Enter", ["NewTab"] = "Ctrl+T", ["CloseTab"] = "Ctrl+W",
        ["Copy"] = "Ctrl+C", ["Cut"] = "Ctrl+X", ["Paste"] = "Ctrl+V", ["SelectAll"] = "Ctrl+A",
        ["Properties"] = "Alt+Enter", ["Back"] = "Alt+Left", ["Forward"] = "Alt+Right", ["Address"] = "Ctrl+L",
        ["ToggleDetails"] = "Alt+Shift+P"
    };
}

public sealed class PreferencesStore(string path)
{
    public AppPreferences Load()
    {
        if (!File.Exists(path)) return new AppPreferences();
        var loaded = JsonSerializer.Deserialize<AppPreferences>(File.ReadAllText(path)) ?? new AppPreferences();
        var hotkeys = new Dictionary<string, string>(StringComparer.Ordinal);
        if (loaded.Hotkeys is not null) foreach (var item in loaded.Hotkeys) hotkeys[item.Key] = item.Value ?? "";
        // Newly introduced defaults must not collide with a user's existing custom shortcuts.
        foreach (var item in AppPreferences.DefaultHotkeys())
            if (!hotkeys.ContainsKey(item.Key))
                hotkeys[item.Key] = hotkeys.Values.Any(value => CanonicalGesture(value) == CanonicalGesture(item.Value)) ? "" : item.Value;
        var normalized = loaded with { Hotkeys = hotkeys, SearchEngine = loaded.SearchEngine ?? "Auto", ProjectCategoryDefaults = loaded.ProjectCategoryDefaults ?? ["甲方资料", "原始数据", "过程资料", "成果资料"] };
        Validate(normalized);
        return normalized;
    }

    private static string CanonicalGesture(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    public void Save(AppPreferences preferences)
    {
        Validate(preferences);
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temporary = full + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(temporary, JsonSerializer.Serialize(preferences, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, full, true);
    }

    public static void Validate(AppPreferences preferences)
    {
        if (preferences.SearchEngine is not ("Auto" or "Everything" or "Local")) throw new ArgumentException("请选择有效的搜索方式。");
        if (preferences.Hotkeys is null || preferences.Hotkeys.Any(x => string.IsNullOrWhiteSpace(x.Key))) throw new ArgumentException("快捷键设置包含无效操作。");
        var bound = preferences.Hotkeys.Values.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => string.Concat(x.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant()).ToList();
        if (bound.Distinct(StringComparer.Ordinal).Count() != bound.Count) throw new ArgumentException("多个操作不能使用同一个快捷键。");
        if (preferences.ProjectCategoryDefaults is null || preferences.ProjectCategoryDefaults.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("默认资料分类不能包含空名称。");
        if (preferences.ProjectCategoryDefaults.Select(x => x.Trim()).Distinct(StringComparer.CurrentCultureIgnoreCase).Count() != preferences.ProjectCategoryDefaults.Length) throw new ArgumentException("默认资料分类名称不能重复。");
    }
}

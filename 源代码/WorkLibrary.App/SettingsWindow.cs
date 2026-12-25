using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using WorkLibrary.Core;

namespace WorkLibrary.App;

public sealed class SettingsWindow : Window
{
    private readonly WorkspaceStore store;
    private LibraryInfo? library;
    private readonly string dataDirectory;
    private readonly Action<LibraryInfo> onLibraryChanged;
    private readonly Action<AppPreferences> onPreferencesChanged;
    private readonly Func<bool> isBusy;
    private readonly PreferencesStore preferencesStore;
    private AppPreferences preferences;
    private readonly TextBlock status = new() { Text = "设置保存后立即生效。", TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(96, 96, 96)), Margin = new Thickness(0, 3, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TabControl tabs = new() { TabStripPlacement = Dock.Top, Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(209, 209, 209)), BorderThickness = new Thickness(1) };
    private readonly Dictionary<string, TextBox> hotkeyInputs = new();
    private readonly FolderTemplates templateStore;
    private List<FolderTemplate> templates;
    private readonly ComboBox templateSelector = new() { MinWidth = 310 };
    private readonly TextBox templateName = new();
    private readonly TextBox templateFolders = Multiline();
    private readonly TextBlock templateDefault = new() { Foreground = new SolidColorBrush(Color.FromRgb(0, 103, 192)), Margin = new Thickness(0, 0, 0, 5) };
    private readonly TextBox libraryName = new();
    private readonly TextBox rootPath = new() { IsReadOnly = true };
    private readonly ComboBox technicalFolder = new();
    private readonly TextBlock rebasePreview = new() { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(96, 96, 96)), Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBox categoryDefaults = Multiline();
    private readonly DataGrid logs = new() { IsReadOnly = true, AutoGenerateColumns = false };

    private static readonly (string Key, string Label)[] Actions =
    [
        ("Search", "搜索"), ("NewFolder", "新建文件夹"), ("CreateSubfolders", "创建项目子文件夹"),
        ("Classify", "资料分类"), ("Rename", "重命名"), ("Delete", "删除到回收站"),
        ("Up", "返回上一级"), ("Refresh", "刷新当前列表"), ("OpenSource", "打开原目录"),
        ("NewTab", "新建标签页"), ("CloseTab", "关闭当前标签页"),
        ("Copy", "复制选中资料"), ("Cut", "剪切选中资料"), ("Paste", "粘贴到当前文件夹"),
        ("SelectAll", "全选当前列表"), ("Properties", "Windows 属性"),
        ("Back", "后退"), ("Forward", "前进"), ("Address", "输入文件夹地址"), ("ToggleDetails", "显示或隐藏资料信息")
    ];

    public SettingsWindow(Window owner, WorkspaceStore store, LibraryInfo? library, string dataDirectory,
        Action<LibraryInfo> onLibraryChanged, Action<AppPreferences> onPreferencesChanged, Func<bool> isBusy)
    {
        Owner = owner; Icon = owner.Icon; this.store = store; this.library = library; this.dataDirectory = dataDirectory;
        this.onLibraryChanged = onLibraryChanged; this.onPreferencesChanged = onPreferencesChanged; this.isBusy = isBusy;
        preferencesStore = new PreferencesStore(Path.Combine(dataDirectory, "preferences.json"));
        preferences = preferencesStore.Load();
        templateStore = new FolderTemplates(Path.Combine(dataDirectory, "folder-templates.json"));
        templates = templateStore.Load();
        Title = "设置"; Width = 1080; Height = 730; MinWidth = 960; MinHeight = 610;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(243, 243, 243));
        var layout = new DockPanel { Margin = new Thickness(16) };
        var heading = new TextBlock { Text = "设置", FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 14) };
        DockPanel.SetDock(heading, Dock.Top); layout.Children.Add(heading);
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var close = Button("关闭", Close); close.IsCancel = true;
        DockPanel.SetDock(close, Dock.Right); footer.Children.Add(close); footer.Children.Add(status);
        DockPanel.SetDock(footer, Dock.Bottom); layout.Children.Add(footer);
        layout.Children.Add(tabs);
        var surface = new Grid { Background = new SolidColorBrush(Color.FromRgb(243, 243, 243)) };
        surface.Children.Add(layout); Content = surface;
        AddTab("资料库", BuildLibrary());
        AddTab("搜索", BuildSearch());
        AddTab("快捷键", BuildHotkeys());
        AddTab("目录模板", BuildTemplates());
        AddTab("默认资料分类", BuildCategoryDefaults());
        AddTab("备份与恢复", BuildBackup());
        AddTab("操作记录", BuildLogs());
        AddTab("资源管理器扩展", BuildExtension());
        var updates = Panel();
        Heading(updates, "软件更新", $"当前版本 {UpdateClient.Version} · {UpdateClient.EditionName}。可编辑 HTTPS 更新站地址、立即检查新版本，或开启启动时自动更新。");
        var updateButton = new Button { Content = "检查更新与设置", Padding = new Thickness(12, 5, 12, 5), HorizontalAlignment = HorizontalAlignment.Left };
        updateButton.Click += async (_, _) =>
        {
            updateButton.IsEnabled = false;
            try { await Task.Run(() => UpdateClient.Start("settings")); }
            catch (Exception error) { status.Text = "无法打开更新设置：" + error.Message; }
            finally { updateButton.IsEnabled = true; }
        };
        updates.Children.Add(updateButton);
        AddTab("软件更新", Scroll(updates));
    }

    public void SelectTab(string header)
    {
        var tab = tabs.Items.Cast<TabItem>().FirstOrDefault(x => x.Header?.ToString() == header);
        if (tab is not null) tabs.SelectedItem = tab;
    }

    private void AddTab(string title, UIElement content) => tabs.Items.Add(new TabItem { Header = title, Content = content });
    private static StackPanel Panel() => new() { Margin = new Thickness(18, 16, 18, 18) };
    private static TextBox Multiline() => new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 145, Margin = new Thickness(0, 0, 0, 10) };
    private static UIElement Scroll(StackPanel panel) => new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private static void Heading(StackPanel panel, string title, string explanation)
    {
        panel.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(new TextBlock { Text = explanation, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(96, 96, 96)), Margin = new Thickness(0, 0, 0, 16) });
    }
    private static void Field(StackPanel panel, string label, FrameworkElement control)
    {
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) });
        control.Margin = new Thickness(0, 0, 0, 11); control.MaxWidth = 760; control.HorizontalAlignment = HorizontalAlignment.Left; control.Width = 760; panel.Children.Add(control);
    }
    private Button Button(string title, Action action)
    {
        var button = new Button { Content = title, MinWidth = 88, MinHeight = 28, Margin = new Thickness(0, 0, 6, 4), Padding = new Thickness(10, 4, 10, 4) };
        if (title.StartsWith("保存", StringComparison.Ordinal))
        { button.Background = Brushes.White; button.Foreground = new SolidColorBrush(Color.FromRgb(0, 103, 192)); button.BorderBrush = new SolidColorBrush(Color.FromRgb(0, 120, 212)); }
        button.Click += (_, _) => { try { action(); } catch (Exception error) { status.Text = "未完成：" + error.Message; } };
        return button;
    }
    private WrapPanel Buttons(params (string Label, Action Action)[] actions)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 2, 0, 12) };
        foreach (var action in actions) panel.Children.Add(Button(action.Label, action.Action));
        return panel;
    }
    private bool Available()
    {
        if (!isBusy()) return true;
        status.Text = "当前正在扫描或整理文件，请等待任务结束后再修改资料库。"; return false;
    }
    private void SavePreferences(AppPreferences next)
    {
        preferencesStore.Save(next); preferences = next; onPreferencesChanged(next); status.Text = "设置已保存，立即生效。";
    }

    private UIElement BuildLibrary()
    {
        var panel = Panel(); Heading(panel, "资料库设置", "原文件保留在指定目录中。可以添加另一批资料，或重新关联同一批资料搬家后的根目录。");
        libraryName.Text = library?.Name ?? ""; rootPath.Text = library?.RootPath ?? "";
        Field(panel, "资料库名称", libraryName); Field(panel, "当前或候选根目录", rootPath);
        RefreshTechnicalFolders(library?.RootPath);
        Field(panel, "技术工作目录", technicalFolder);
        panel.Children.Add(Buttons(("保存名称与技术目录", () =>
        {
            if (!Available() || library is null) return;
            if (string.IsNullOrWhiteSpace(libraryName.Text)) throw new ArgumentException("请填写资料库名称。");
            library = library with { Name = libraryName.Text.Trim(), TechnicalRelativePath = technicalFolder.SelectedIndex <= 0 ? "" : technicalFolder.SelectedItem?.ToString() ?? "" };
            store.UpdateLibrary(library); onLibraryChanged(library); status.Text = "资料库设置已保存。";
        }), ("添加另一资料库", () =>
        {
            if (!Available()) return; var path = Dialogs.Folder(this, "选择另一批工作资料"); if (path is null) return;
            library = store.AddLibrary(path); libraryName.Text = library.Name; rootPath.Text = library.RootPath; RefreshTechnicalFolders(path); onLibraryChanged(library);
            status.Text = "新资料库已添加。可选择技术工作目录并保存。";
        })));
        panel.Children.Add(new Separator { Margin = new Thickness(0, 6, 0, 18) });
        panel.Children.Add(new TextBlock { Text = "资料整体搬家", FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        panel.Children.Add(Buttons(("选择新根目录", () =>
        {
            if (!Available() || library is null) return;
            var selected = Dialogs.Folder(this, "选择同一批资料的新位置", library.RootPath); if (selected is null) return;
            rootPath.Text = selected; PreviewRebase();
        }), ("核对相对路径", PreviewRebase), ("确认重新关联", () =>
        {
            if (!Available() || library is null) return;
            if (!Directory.Exists(rootPath.Text)) throw new DirectoryNotFoundException("请先选择存在的新根目录。");
            PreviewRebase();
            if (!Dialogs.Confirm(this, "重新关联资料库", rebasePreview.Text + "\n\n确认这是同一批资料的新位置。")) return;
            library = library with { RootPath = rootPath.Text }; store.UpdateLibrary(library); RefreshTechnicalFolders(library.RootPath); onLibraryChanged(library);
            status.Text = "根目录已重新关联，请刷新索引核对资料。";
        })));
        panel.Children.Add(rebasePreview);
        panel.Children.Add(Buttons(("打开管理数据目录", () => Open(dataDirectory))));
        return Scroll(panel);
    }
    private void RefreshTechnicalFolders(string? root)
    {
        var names = new List<string> { "暂不指定" };
        if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root)) names.AddRange(Directory.EnumerateDirectories(root).Select(Path.GetFileName).OfType<string>());
        technicalFolder.ItemsSource = names; technicalFolder.SelectedItem = library?.TechnicalRelativePath;
        if (technicalFolder.SelectedIndex < 0) technicalFolder.SelectedIndex = 0;
    }
    private void PreviewRebase()
    {
        if (library is null) { rebasePreview.Text = "请先添加资料库。"; return; }
        if (!Directory.Exists(rootPath.Text)) { rebasePreview.Text = "候选根目录不存在。"; return; }
        var projects = store.GetProjects(library.Id);
        var matches = projects.Count(x => Directory.Exists(PathRules.Resolve(rootPath.Text, x.RelativePath)));
        rebasePreview.Text = $"新根目录：{rootPath.Text}\n项目相对路径匹配：{matches}/{projects.Count} 个。确认后保留原有项目、分类、标签和备注。";
    }

    private UIElement BuildSearch()
    {
        var panel = Panel(); Heading(panel, "搜索方式", "为文件名搜索选择引擎。项目属性筛选仍在项目中心使用。");
        var choices = new Dictionary<string, string> { ["Auto"] = "自动（优先 Everything）", ["Everything"] = "Everything", ["Local"] = "本机索引" };
        var selector = new ComboBox { ItemsSource = choices, DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = preferences.SearchEngine };
        if (selector.SelectedIndex < 0) selector.SelectedIndex = 0;
        Field(panel, "文件搜索引擎", selector);
        panel.Children.Add(Buttons(("保存搜索设置", () => SavePreferences(preferences with { SearchEngine = selector.SelectedValue?.ToString() ?? "Auto" }))));
        panel.Children.Add(new TextBlock { Text = "Everything 需要在这台电脑上安装并运行。本机索引使用资料库扫描结果，可离线使用。自动方式优先使用 Everything，不可用时使用本机索引。", TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(96, 96, 96)) });
        return Scroll(panel);
    }

    private UIElement BuildHotkeys()
    {
        var panel = Panel(); Heading(panel, "快捷键", "直接编辑组合键，例如 Ctrl+F、Ctrl+Shift+N、F2。留空可取消该操作的快捷键。");
        var grid = new Grid(); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(245) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        for (var i = 0; i < Actions.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = Actions[i].Label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 7) };
            var input = new TextBox { Text = preferences.Hotkeys.GetValueOrDefault(Actions[i].Key, ""), Margin = new Thickness(0, 0, 0, 7) };
            Grid.SetRow(label, i); Grid.SetRow(input, i); Grid.SetColumn(input, 1); grid.Children.Add(label); grid.Children.Add(input); hotkeyInputs[Actions[i].Key] = input;
        }
        panel.Children.Add(grid);
        panel.Children.Add(Buttons(("保存快捷键", () =>
        {
            var converter = new KeyGestureConverter(); var bindings = new Dictionary<string, string>(); var used = new HashSet<(Key, ModifierKeys)>();
            foreach (var action in Actions)
            {
                var text = hotkeyInputs[action.Key].Text.Trim();
                if (text.Length == 0) { bindings[action.Key] = ""; continue; }
                KeyGesture gesture;
                try { gesture = (KeyGesture?)converter.ConvertFromInvariantString(text) ?? throw new ArgumentException(); }
                catch { throw new ArgumentException($"“{action.Label}”的快捷键无效，请使用 Ctrl+字母、功能键等组合。"); }
                if (!used.Add((gesture.Key, gesture.Modifiers))) throw new ArgumentException("多个操作不能使用同一个快捷键。");
                bindings[action.Key] = gesture.GetDisplayStringForCulture(CultureInfo.InvariantCulture);
            }
            SavePreferences(preferences with { Hotkeys = bindings });
            foreach (var entry in bindings) hotkeyInputs[entry.Key].Text = entry.Value;
        }), ("恢复默认快捷键", () =>
        {
            var defaults = AppPreferences.DefaultHotkeys(); foreach (var entry in defaults) hotkeyInputs[entry.Key].Text = entry.Value;
            status.Text = "已填入默认快捷键，点击保存后生效。";
        })));
        return Scroll(panel);
    }

    private UIElement BuildTemplates()
    {
        var panel = Panel(); Heading(panel, "项目目录模板", "每行一个直接子文件夹名称。模板名称、文件夹数量与名称均可修改；默认模板用于一键创建。");
        Field(panel, "选择模板", templateSelector); Field(panel, "模板名称", templateName); Field(panel, "子文件夹（每行一个）", templateFolders);
        templateSelector.SelectionChanged += (_, _) => LoadTemplateEditor();
        panel.Children.Add(templateDefault);
        panel.Children.Add(Buttons(("新增模板", () =>
        {
            templateSelector.SelectedIndex = -1; templateName.Text = "新模板"; templateFolders.Text = ""; templateDefault.Text = "新增模板尚未保存。";
        }), ("保存模板", () =>
        {
            var name = templateName.Text.Trim(); if (name.Length == 0) throw new ArgumentException("请填写模板名称。");
            var names = FolderTemplates.ValidateFolders(templateFolders.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
            if (names.Length == 0) throw new ArgumentException("请至少填写一个子文件夹名称。");
            var index = templateSelector.SelectedIndex;
            if (templates.Where((_, i) => i != index).Any(t => t.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase))) throw new ArgumentException("模板名称已存在。");
            var next = templates.ToList(); var value = new FolderTemplate(name, names); if (index >= 0) next[index] = value; else { next.Add(value); index = next.Count - 1; }
            templateStore.Save(next); templates = next; RefreshTemplates(index); status.Text = "目录模板已保存。";
        }), ("删除模板", () =>
        {
            var index = templateSelector.SelectedIndex; if (index < 0) return;
            if (!Dialogs.Confirm(this, "删除模板", $"删除“{templates[index].Name}”模板？已经创建的项目目录与文件保留。")) return;
            var next = templates.ToList(); next.RemoveAt(index); templateStore.Save(next); templates = next; RefreshTemplates(next.Count > 0 ? 0 : -1); status.Text = "模板已删除。";
        }), ("设为默认", () =>
        {
            var index = templateSelector.SelectedIndex; if (index < 0) throw new ArgumentException("请先保存并选择模板。");
            var next = templates.ToList(); var selected = next[index]; next.RemoveAt(index); next.Insert(0, selected); templateStore.Save(next); templates = next; RefreshTemplates(0); status.Text = "默认目录模板已设置。";
        })));
        RefreshTemplates(templates.Count > 0 ? 0 : -1);
        return Scroll(panel);
    }
    private void RefreshTemplates(int index) { templateSelector.ItemsSource = templates.Select(x => x.Name).ToList(); templateSelector.SelectedIndex = index; LoadTemplateEditor(); }
    private void LoadTemplateEditor()
    {
        var index = templateSelector.SelectedIndex;
        if (index < 0 || index >= templates.Count) { templateName.Text = ""; templateFolders.Text = ""; templateDefault.Text = "尚无选中的模板。"; return; }
        templateName.Text = templates[index].Name; templateFolders.Text = string.Join(Environment.NewLine, templates[index].Folders);
        templateDefault.Text = templates.Count > 0 ? "当前默认模板：" + templates[0].Name : "尚未设置默认模板。";
    }

    private UIElement BuildCategoryDefaults()
    {
        var panel = Panel(); Heading(panel, "新项目的默认资料分类", "每行一个虚拟分类名称。只影响之后建立的项目档案，已有项目及磁盘目录保持原样。");
        categoryDefaults.Text = string.Join(Environment.NewLine, preferences.ProjectCategoryDefaults);
        Field(panel, "默认资料分类（可留空）", categoryDefaults);
        panel.Children.Add(Buttons(("保存默认分类", () =>
        {
            var values = categoryDefaults.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            SavePreferences(preferences with { ProjectCategoryDefaults = values });
        })));
        return Scroll(panel);
    }

    private UIElement BuildBackup()
    {
        var panel = Panel(); Heading(panel, "备份与恢复管理信息", "备份包含项目、分类、标签、备注与文件索引。原始工作文件需要独立备份。");
        var backup = new TextBox { Text = Path.Combine(dataDirectory, $"工作资料管理-{DateTime.Now:yyyyMMdd-HHmmss}.db") };
        Field(panel, "备份保存位置", backup);
        panel.Children.Add(Buttons(("选择备份位置", () =>
        {
            var picker = new Microsoft.Win32.SaveFileDialog { Title = "备份管理数据库", Filter = "管理数据库备份|*.db;*.sqlite", FileName = Path.GetFileName(backup.Text) };
            if (picker.ShowDialog(this) == true) backup.Text = picker.FileName;
        }), ("立即备份", () => { if (!Available()) return; store.Backup(backup.Text); status.Text = "管理信息已备份到：" + backup.Text; })));
        panel.Children.Add(new Separator { Margin = new Thickness(0, 5, 0, 16) });
        var restore = new TextBox(); Field(panel, "要恢复的备份文件", restore);
        panel.Children.Add(Buttons(("选择备份文件", () =>
        {
            var picker = new Microsoft.Win32.OpenFileDialog { Title = "选择管理数据库备份", Filter = "管理数据库备份|*.db;*.sqlite" };
            if (picker.ShowDialog(this) == true) restore.Text = picker.FileName;
        }), ("恢复管理信息", () =>
        {
            if (!Available()) return;
            if (!File.Exists(restore.Text)) throw new FileNotFoundException("请先选择有效的备份文件。");
            if (!Dialogs.Confirm(this, "恢复管理信息", "当前管理信息将替换为备份内容；原始工作文件保留。恢复前会保留当前数据库备份。")) return;
            store.Backup(Path.Combine(dataDirectory, $"before-restore-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.db"));
            store.Restore(restore.Text); library = store.ListLibraries().FirstOrDefault();
            if (library is not null) { libraryName.Text = library.Name; rootPath.Text = library.RootPath; RefreshTechnicalFolders(library.RootPath); onLibraryChanged(library); }
            RefreshLogs(); status.Text = "管理信息已恢复。";
        }), ("打开数据目录", () => Open(dataDirectory))));
        panel.Children.Add(new TextBlock { Text = "每日数据库备份最多保留七个日期。恢复只替换管理数据库，目录模板与快捷键设置单独保存。", TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(96, 96, 96)) });
        return Scroll(panel);
    }

    private UIElement BuildLogs()
    {
        var panel = new DockPanel { Margin = new Thickness(18, 16, 18, 18) };
        var top = new StackPanel(); Heading(top, "文件操作记录", "显示当前资料库的文件整理结果。时间按本机时区显示。");
        top.Children.Add(Buttons(("刷新记录", RefreshLogs))); DockPanel.SetDock(top, Dock.Top); panel.Children.Add(top);
        foreach (var column in new[] { ("时间", "LocalTime", 150d), ("操作", "Kind", 85d), ("源路径", "Source", -1d), ("目标路径", "Destination", -1d), ("结果", "Status", 65d), ("说明", "Detail", 180d) })
            logs.Columns.Add(new DataGridTextColumn { Header = column.Item1, Binding = new Binding(column.Item2), Width = column.Item3 < 0 ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(column.Item3) });
        panel.Children.Add(logs); RefreshLogs(); return panel;
    }
    private void RefreshLogs() => logs.ItemsSource = library is null ? null : store.GetLogs(library.Id).Select(x => new { LocalTime = x.TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), x.Kind, x.Source, x.Destination, x.Status, x.Detail }).ToList();

    private UIElement BuildExtension()
    {
        var panel = Panel(); Heading(panel, "资源管理器标签页扩展", "Windows 11 可使用系统资源管理器标签页。Windows 10 可按需安装第三方 QTTabBar，让资源管理器提供文件夹标签页。");
        panel.Children.Add(new TextBlock { Text = "QTTabBar 由独立开发者提供。本软件提供官方下载入口，由你选择版本并运行安装。官方页面列有 Windows 10 版本及 Windows 11 预览版支持说明。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
        panel.Children.Add(Buttons(("打开官方下载页", () => Open("https://qttabbar.wikidot.com/"))));
        panel.Children.Add(new TextBlock { Text = "Windows 10 安装后：重新打开资源管理器，在“查看 → 选项”的工具栏菜单中启用 QTTabBar。具体步骤以官方说明及所选版本为准。", TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(96, 96, 96)), Margin = new Thickness(0, 0, 0, 18) });
        var accepted = new CheckBox { Content = "我已安装并启用资源管理器标签页扩展", IsChecked = preferences.ExplorerTabsExtensionAccepted, Margin = new Thickness(0, 0, 0, 16) };
        panel.Children.Add(accepted);
        panel.Children.Add(Buttons(("保存扩展使用设置", () => SavePreferences(preferences with { ExplorerTabsExtensionAccepted = accepted.IsChecked == true }))));
        return Scroll(panel);
    }
    private static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
}

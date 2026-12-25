using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WorkLibrary.Core;

namespace WorkLibrary.App;

public partial class MainWindow
{
    private string? categoryProjectId;
    private ProjectInfo? contextProject;
    private FileEntry? metadataFile;
    private bool metadataDirty;
    private readonly Dictionary<(string Library, string Path), (string Tags, string Notes)> metadataDrafts = [];
    private readonly DispatcherTimer metadataTimer = new() { Interval = TimeSpan.FromMilliseconds(650) };

    private void InitializeWorkspace()
    {
        metadataTimer.Tick += (_, _) => FlushMetadata();
        ProjectGrid.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; await EnterProject(); }
            else if (e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift) { e.Handled = true; ShowProjectMenu(); }
        };
    }

    private void UpdateWorkspace()
    {
        if (library == null) return;
        BrowseNav.Tag = view is "files" or "search" ? "active" : null;
        ProjectsNav.Tag = view is "projects" or "category" ? "active" : null;
        FavoritesNav.Tag = view == "favorites" ? "active" : null;
        contextProject = view == "category" ? store.GetProjects(library.Id).FirstOrDefault(p => p.Id == categoryProjectId)
            : view is "files" or "search" ? CurrentProject() : null;
        ProjectContext.Visibility = contextProject == null ? Visibility.Collapsed : Visibility.Visible;
        ProjectContextName.Text = contextProject == null ? "" : "项目 · " + contextProject.DisplayName;
        SearchScope.IsEnabled = view is "files" or "search";
        ClearSearchButton.IsEnabled = SearchBox.Text.Length > 0;
        LocationColumn.Visibility = view is "search" or "favorites" ? Visibility.Visible : Visibility.Collapsed;
        if (view is "files" or "search" or "favorites")
        {
            FilesEmpty.Visibility = visibleFiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            FilesEmptyTitle.Text = view == "search" ? "没有找到相关资料" : view == "favorites" ? "收藏常用资料，随时直达" : "文件夹为空";
            FilesEmptyHint.Text = view == "search" ? "试试更短的关键词、切换搜索范围，或更新左侧搜索索引。"
                : view == "favorites" ? "右键文件或文件夹，选择“加入收藏”。" : "可新建文件夹，或将复制的资料粘贴到这里。";
        }
    }

    private void ShowProjectCategories(ProjectInfo project)
    {
        if (library == null || project.LibraryId != library.Id) return;
        RecordQuickAccess("category", project.IsFile ? Path.GetDirectoryName(project.RelativePath) ?? "" : project.RelativePath, project.DisplayName + " · 分类", project.Id);
        FlushMetadata(); loadCancel?.Cancel(); ++loadGeneration; loading=false; ClearSearchInput();
        categoryProjectId = project.Id; relative = project.IsFile ? Path.GetDirectoryName(project.RelativePath) ?? "" : project.RelativePath;
        view = "category"; offset = 0;
        SetPanels(false); FilesPanel.Visibility = Visibility.Collapsed; CategoryHost.Visibility = Visibility.Visible;
        CategoryHost.Content = new CategoryWorkspace(this, store, library, project, async path =>
        { ClearSearchInput(); relative = path; view = "files"; offset = 0; await LoadFiles(); });
        PageTitle.Text = project.DisplayName;
        PageSubtitle.Text = "分类是常用资料的快捷入口；选分类即可查看和添加资料。";
        Breadcrumb.Text = PathRules.Resolve(library.RootPath, relative);
        UpdateWorkspace(); UpdateActionButtons(); RememberTab(); RememberNavigation();
    }

    private void ContextCategories_Click(object sender, RoutedEventArgs e)
    { if (contextProject != null) ShowProjectCategories(contextProject); }

    private void RefreshCategoryWorkspace()
    {
        if(library==null)return;
        var project=store.GetProjects(library.Id).FirstOrDefault(p=>p.Id==categoryProjectId);
        if(project==null){view="projects";LoadProjects(true);return;}
        ShowProjectCategories(project);
    }

    private async void ProjectFiles_Click(object sender, RoutedEventArgs e)
    {
        if (contextProject == null) return;
        if (contextProject.IsFile) { OpenExternal(PathRules.Resolve(library!.RootPath, contextProject.RelativePath)); return; }
        ClearSearchInput(); relative = contextProject.RelativePath; view = "files"; offset = 0; await LoadFiles();
    }

    private void AddExistingProject_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureOnline() || taskCancel != null) return;
        var path = Dialogs.Folder(this, "选择资料库内的已有项目文件夹", library!.RootPath);
        if (path == null) return;
        try
        {
            var rel = PathRules.Relative(library.RootPath, path);
            if (rel.Length == 0) { SetStatus("请选择资料库里的具体项目文件夹。"); return; }
            var project = GetOrCreateProject(rel);
            ClearSearchInput(); view = "projects"; LoadProjects(true);
            ProjectGrid.SelectedItem = (ProjectGrid.ItemsSource as IEnumerable<ProjectInfo>)?.FirstOrDefault(p => p.Id == project.Id);
            ProjectGrid.ScrollIntoView(ProjectGrid.SelectedItem);
            SetStatus("已添加项目：“" + project.DisplayName + "”。双击查看文件，点击“分类资料”整理常用入口。");
        }
        catch (Exception error) { ShowError(error); }
    }

    private void MoreProjects_Click(object sender, RoutedEventArgs e) => ShowProjectMenu(sender as FrameworkElement);
    private void Project_RightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Ancestor<DataGridRow>(e.OriginalSource as DependencyObject) is { Item: ProjectInfo project, IsSelected: false })
        { ProjectGrid.SelectedItems.Clear(); ProjectGrid.SelectedItem = project; }
    }
    private void Project_RightButtonUp(object sender, MouseButtonEventArgs e) { e.Handled = true; ShowProjectMenu(); }
    private void ShowProjectMenu(FrameworkElement? target = null)
    {
        var menu = new ContextMenu(); var single = ProjectGrid.SelectedItems.Count == 1; var any = ProjectGrid.SelectedItems.Count > 0;
        void Add(string label, RoutedEventHandler action, bool enabled = true)
        { var item = new MenuItem { Header = label, IsEnabled = enabled && taskCancel == null }; item.Click += action; menu.Items.Add(item); }
        Add("打开项目文件", EnterProject_Click, single);
        Add("分类资料", Categories_Click, single);
        Add("编辑项目档案", EditProjects_Click, any);
        Add("打开源文件夹", Explorer_Click, single);
        Add("加入快速入口", (_, _) => { if (single && ProjectGrid.SelectedItem is ProjectInfo project) RecordQuickAccess("project", project.RelativePath, project.DisplayName, project.Id); }, single);
        Add("按模板创建子文件夹", ProjectFolders_Click, single);
        menu.Items.Add(new Separator());
        Add("添加已有项目", AddExistingProject_Click);
        Add("识别历史项目…", Discover_Click);
        menu.Items.Add(new Separator());
        Add("从项目中心移除…", RemoveProjects_Click, any);
        menu.PlacementTarget = target ?? ProjectGrid; menu.IsOpen = true;
    }
    private void ResetProjectFilters_Click(object sender, RoutedEventArgs e) { ClearSearchInput(); LoadProjects(true); }

    private void ToggleDetails_Click(object sender, RoutedEventArgs e)
    {
        var show = MetadataPanel.Visibility != Visibility.Visible;
        MetadataPanel.Visibility = MetadataSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        MetadataWidth.MinWidth = show ? 210 : 0; MetadataWidth.MaxWidth = show ? 420 : double.PositiveInfinity;
        MetadataWidth.Width = new GridLength(show ? 250 : 0); MetadataGap.Width = new GridLength(show ? 8 : 0);
        DetailsToggle.Content = show ? "资料信息 ◂" : "资料信息 ▸";
    }

    private async void RefreshView_Click(object sender, RoutedEventArgs e)
    {
        if (library == null) return;
        if (view == "projects") LoadProjects();
        else if (view == "category") RefreshCategoryWorkspace();
        else { if (view == "files") RefreshTreeNodes([relative]); await LoadFiles(); }
    }
    private async void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        ClearSearchInput(); offset = 0;
        if (view == "projects") LoadProjects();
        else { view = "files"; await LoadFiles(); }
    }
    private void SearchScope_Changed(object sender, SelectionChangedEventArgs e)
    { if (!initializing && !suppressSearch && library != null && view is "files" or "search" && SearchBox.Text.Trim().Length > 0) Search_Click(sender, e); }
    private void Copy_Click(object sender, RoutedEventArgs e) => CopySelection(false);
    private void Cut_Click(object sender, RoutedEventArgs e) => CopySelection(true);
    private async void Paste_Click(object sender, RoutedEventArgs e) => await PasteFilesAsync();
    private void MoreFiles_Click(object sender, RoutedEventArgs e) => ShowFileCommands(SelectedFiles().Count == 0, sender as FrameworkElement);

    private async void RunTreeShortcut(string command)
    {
        if(library==null||DirectoryTree.SelectedItem is not TreeViewItem {Tag:string path})return;
        try
        {
            var full=PathRules.Resolve(library.RootPath,path);
            if(command=="Properties"){ShowWindowsPropertiesForPath(full);return;}
            if(command=="OpenSource"){OpenExternal(full);return;}
            if(command=="SelectAll")return;
            if(taskCancel!=null||loading||!EnsureOnline())return;
            if(path.Length==0){SetStatus("资料库根目录不支持此操作，请选择其中的文件夹。");return;}
            if(command is "Copy" or "Cut")
            {
                var paths=new System.Collections.Specialized.StringCollection();paths.Add(full);
                var data=new DataObject();data.SetFileDropList(paths);
                data.SetData("Preferred DropEffect",new MemoryStream(BitConverter.GetBytes(command=="Cut"?2u:1u)));
                Clipboard.SetDataObject(data,true);SetStatus(command=="Cut"?"已剪切目录，进入目标位置后粘贴。":"已复制目录，进入目标位置后粘贴。");
            }
            else if(command=="Rename")await RenameTree(path);
            else if(command=="Delete")await RunOperations([new(FileAction.Recycle,path)],ConflictPolicy.Skip);
        }
        catch(Exception error){ShowError(error);}
    }

    private void Metadata_Changed(object sender, TextChangedEventArgs e)
    {
        if (updatingMetadata || metadataFile == null) return;
        metadataDirty = true; metadataDrafts[(metadataFile.LibraryId, metadataFile.RelativePath)] = (TagsBox.Text, NotesBox.Text);
        MetadataSaveState.Text = "正在保存…"; metadataTimer.Stop(); metadataTimer.Start();
    }
    private bool FlushMetadata()
    {
        metadataTimer.Stop();
        if (!metadataDirty || metadataFile == null) return true;
        try
        {
            var key = (metadataFile.LibraryId, metadataFile.RelativePath);
            var draft = metadataDrafts[key]; var previous = store.GetMetadata(key.LibraryId, key.RelativePath);
            store.SaveMetadata(previous with { Tags = draft.Tags.Trim(), Notes = draft.Notes });
            metadataDirty = false; metadataDrafts.Remove(key); MetadataSaveState.Text = "已自动保存"; return true;
        }
        catch (Exception error) { MetadataSaveState.Text = "未保存，草稿已保留：" + error.Message; SetStatus(MetadataSaveState.Text); return false; }
    }

    private void ShortcutHelp_Click(object sender, RoutedEventArgs e)
    {
        var items = new[]
        {
            new { Action = "打开选中资料", Keys = "Enter / 左键双击" },
            new { Action = "选择多项 / 连续范围", Keys = "Ctrl + 单击 / Shift + 单击" },
            new { Action = "新标签打开文件夹", Keys = "鼠标中键 / Ctrl + 双击" },
            new { Action = "属性 / 右键菜单", Keys = "Alt + Enter / Shift + F10" },
            new { Action = "复制 / 剪切 / 粘贴", Keys = "Ctrl + C / X / V" },
            new { Action = "全选 / 重命名 / 删除", Keys = "Ctrl + A / F2 / Delete" },
            new { Action = "后退 / 前进 / 上一级", Keys = "Alt + ← / → / ↑" },
            new { Action = "编辑地址 / 搜索", Keys = "Ctrl + L（Alt + D） / Ctrl + F（F3）" },
            new { Action = "刷新列表 / 新建文件夹", Keys = "F5 / Ctrl + Shift + N" },
            new { Action = "新标签 / 关闭 / 切换", Keys = "Ctrl + T / W / Tab" },
            new { Action = "显示或隐藏资料信息", Keys = "Alt + Shift + P" },
            new { Action = "退出搜索 / 地址编辑", Keys = "Esc" }
        };
        Dialogs.Table(this, "常用操作（默认快捷键；可在设置中修改）", items, [("操作", "Action", -1), ("键盘 / 鼠标", "Keys", 310)]);
    }
}

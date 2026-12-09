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
    private readonly DispatcherTimer searchInputTimer=new(){Interval=TimeSpan.FromMilliseconds(350)};
    private bool suppressSearch,changingTab,nativeMenuOpen;
    private sealed class BrowseState { public string Relative="",View="files",Query="";public int Offset; public string? CategoryProjectId; public bool SearchCurrentFolder; }
    private readonly Dictionary<string,KeyGesture> gestures=new();
    private void InitializeInteraction()
    {
        searchInputTimer.Tick+=(_,_)=>{searchInputTimer.Stop();Search_Click(this,new RoutedEventArgs());};
        PreviewKeyDown+=UserShortcut;
        InitializeWorkspace();InitializeWindowsCommands();
        ApplyUserPreferences();
    }
    private void ApplyUserPreferences()
    {
        gestures.Clear();var converter=new KeyGestureConverter();
        foreach(var pair in preferences.Hotkeys)if(!string.IsNullOrWhiteSpace(pair.Value))
        {try{if(converter.ConvertFromInvariantString(pair.Value) is KeyGesture gesture)gestures[pair.Key]=gesture;}catch{}}
        SetStatus("设置已生效。");
    }
    private void UserShortcut(object sender,KeyEventArgs e)
    {
        if(e.Handled)return;
        var editing=Ancestor<System.Windows.Controls.Primitives.TextBoxBase>(e.OriginalSource as DependencyObject)!=null||Ancestor<System.Windows.Controls.Primitives.TextBoxBase>(Keyboard.FocusedElement as DependencyObject)!=null;
        var key=e.Key==Key.System?e.SystemKey:e.Key;
        if(key==Key.D&&Keyboard.Modifiers==ModifierKeys.Alt){e.Handled=true;FocusAddress();return;}
        if(key==Key.F3&&Keyboard.Modifiers==ModifierKeys.None){e.Handled=true;SearchBox.Focus();SearchBox.SelectAll();return;}
        if(key==Key.Tab&&(Keyboard.Modifiers==ModifierKeys.Control||Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift))&&BrowseTabs.Items.Count>0)
        {e.Handled=true;var step=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?-1:1;BrowseTabs.SelectedIndex=(BrowseTabs.SelectedIndex+step+BrowseTabs.Items.Count)%BrowseTabs.Items.Count;return;}
        if(!editing&&key==Key.Escape&&view=="search"){e.Handled=true;ClearSearch_Click(this,e);return;}
        foreach(var pair in gestures)
        {
            if(!pair.Value.Matches(this,e))continue;
            if(editing&&pair.Key is not ("Search" or "NewTab" or "CloseTab" or "Address"))return;
            if(view=="category"&&pair.Key is not ("Search" or "NewTab" or "CloseTab" or "Address" or "Back" or "Forward" or "Up" or "Refresh"))return;
            e.Handled=true;
            if(taskCancel!=null&&pair.Key is ("NewFolder" or "CreateSubfolders" or "Classify" or "Rename" or "Delete" or "Refresh")){SetStatus("请等待当前任务完成后再执行该操作。");return;}
            if(loading&&pair.Key is ("NewFolder" or "CreateSubfolders" or "Classify" or "Rename" or "Delete")){SetStatus("目录正在加载，请稍候再执行该操作。");return;}
            if(view=="projects"&&pair.Key is ("NewFolder" or "Rename" or "Delete" or "Up")){SetStatus("请先进入项目目录后进行该文件操作。");return;}
            if(DirectoryTree.IsKeyboardFocusWithin&&pair.Key is ("Copy" or "Cut" or "Rename" or "Delete" or "Properties" or "SelectAll" or "OpenSource"))
            {RunTreeShortcut(pair.Key);return;}
            switch(pair.Key)
            {
                case "Search":SearchBox.Focus();SearchBox.SelectAll();break;
                case "Address":FocusAddress();break;
                case "Back":Back_Click(this,e);break;
                case "Forward":Forward_Click(this,e);break;
                case "Copy":CopySelection(false);break;
                case "Cut":CopySelection(true);break;
                case "Paste":Paste_Click(this,e);break;
                case "SelectAll":if(view=="projects")ProjectGrid.SelectAll();else FileGrid.SelectAll();break;
                case "Properties":ShowWindowsProperties();break;
                case "ToggleDetails":ToggleDetails_Click(this,e);break;
                case "NewFolder":NewFolder_Click(this,e);break;
                case "CreateSubfolders":ProjectFolders_Click(this,e);break;
                case "Classify":Categories_Click(this,e);break;
                case "Rename":Rename_Click(this,e);break;
                case "Delete":Delete_Click(this,e);break;
                case "Up":Up_Click(this,e);break;
                case "Refresh":RefreshView_Click(this,e);break;
                case "OpenSource":OpenActiveSource();break;
                case "NewTab":NewTab_Click(this,e);break;
                case "CloseTab":if(BrowseTabs.SelectedItem is TabItem tab)CloseTab(tab);break;
            }
            return;
        }
    }
    private static T? Ancestor<T>(DependencyObject? node) where T:DependencyObject
    {
        while(node!=null){if(node is T found)return found;node=node is Visual||node is System.Windows.Media.Media3D.Visual3D?VisualTreeHelper.GetParent(node):LogicalTreeHelper.GetParent(node);}return null;
    }
    private void Search_TextChanged(object sender,TextChangedEventArgs e)
    {if(suppressSearch||library==null)return;UpdateNavigationButtons();ClearSearchButton.IsEnabled=SearchBox.Text.Length>0;searchInputTimer.Stop();searchInputTimer.Start();}
    private void ClearSearchInput()
    {searchInputTimer.Stop();query="";suppressSearch=true;try{SearchBox.Text="";}finally{suppressSearch=false;}}
    private void UpdateActionButtons()
    {
        if(CreateFoldersButton==null)return;var online=library!=null&&Directory.Exists(library.RootPath);var selected=SelectedFiles();var available=online&&taskCancel==null&&!loading;var project=ActiveSelectedProject();
        PreviousPageButton.IsEnabled=!loading&&offset>0&&(view is "files" or "search" or "favorites");
        NextPageButton.IsEnabled=!loading&&hasNextPage&&(view is "files" or "search" or "favorites");
        NewFolderButton.IsEnabled=available&&view=="files";CreateFoldersButton.IsEnabled=available&&view!="projects";
        RenameButton.IsEnabled=available&&selected.Count>0;TransferButton.IsEnabled=available&&selected.Count>0;DeleteButton.IsEnabled=available&&selected.Count>0;
        ClassifyButton.IsEnabled=available&&selected.Count>0;
        if(ProjectEditButton!=null)ProjectEditButton.IsEnabled=taskCancel==null&&ProjectGrid.SelectedItems.Count>0;
        if(ProjectEnterButton!=null)ProjectEnterButton.IsEnabled=online&&ProjectGrid.SelectedItems.Count==1;
        if(ProjectCreateFoldersButton!=null)ProjectCreateFoldersButton.IsEnabled=online&&taskCancel==null&&project!=null;
        if(ProjectClassifyButton!=null)
        {
            ProjectClassifyButton.IsEnabled=online&&taskCancel==null&&project!=null&&ProjectGrid.SelectedItems.Count==1;
            ProjectClassifyButton.ToolTip="先选择一个项目，再选择分类并添加已有资料。";
        }
        if(ProjectRemoveButton!=null)ProjectRemoveButton.IsEnabled=library!=null&&view=="projects"&&taskCancel==null&&!discovering&&ProjectGrid.SelectedItems.OfType<ProjectInfo>().Any()&&ProjectGrid.SelectedItems.OfType<ProjectInfo>().All(item=>item.LibraryId==library.Id);
        if(MetadataPanel!=null)MetadataPanel.IsEnabled=ActiveSelectedFile()!=null&&taskCancel==null;
        CreateFoldersButton.ToolTip="在选中的文件夹内创建；未选择时使用当前项目或当前目录。模板在设置中修改。";
        ClassifyButton.ToolTip="将选中的资料加入所属项目的分类。";
        UpdateNavigationButtons();
    }
    private void OpenSource(FileEntry entry)
    {if(EnsureOnline()&&entry.LibraryId==library!.Id)OpenExternal(ActionTargets.SourceFolder(library,entry));}
    private bool IsActiveLibrary(LibraryInfo active)=>library?.Id==active.Id&&library.RootPath.Equals(active.RootPath,StringComparison.OrdinalIgnoreCase);
    private async Task RenameCapturedFilesAsync(LibraryInfo active,IReadOnlyList<FileEntry> entries)
    {if(!IsActiveLibrary(active)){SetStatus("资料库位置已变化，请重新打开文件菜单。");return;}await RenameFilesAsync(entries);}
    private FileEntry? ActiveSelectedFile()=>view is "files" or "search" or "favorites"&&!loading&&FileGrid.SelectedItem is FileEntry file&&file.LibraryId==library?.Id?file:null;
    private ProjectInfo? ActiveSelectedProject()=>view=="projects"&&ProjectGrid.SelectedItem is ProjectInfo project&&project.LibraryId==library?.Id?project:null;
    private string? ResolveActionFolder()
    {
        if(library==null)return null;
        if(view=="projects"){var project=ActiveSelectedProject();return project==null?null:ActionTargets.ResolveFolder(library,"",null,project);}
        return loading?null:ActionTargets.ResolveFolder(library,relative,ActiveSelectedFile(),CurrentProject());
    }
    private void OpenActiveSource()
    {
        if(!EnsureOnline())return;
        if(view=="projects")
        {
            var project=ActiveSelectedProject();if(project==null){SetStatus("请先选中项目。");return;}
            var folder=ActionTargets.ResolveFolder(library!,"",null,project);OpenExternal(PathRules.Resolve(library!.RootPath,folder));return;
        }
        if(loading){SetStatus("目录正在加载，请稍候。");return;}
        if(ActiveSelectedFile() is FileEntry entry)OpenSource(entry);else OpenExternal(PathRules.Resolve(library!.RootPath,relative));
    }
    private void File_RightButtonDown(object sender,MouseButtonEventArgs e)
    {
        var row=Ancestor<DataGridRow>(e.OriginalSource as DependencyObject);
        if(row?.Item is FileEntry file&&!row.IsSelected){FileGrid.SelectedItems.Clear();FileGrid.SelectedItem=file;}
    }
    private void File_RightButtonUp(object sender,MouseButtonEventArgs e)
    {
        e.Handled=true;ShowFileCommands(Ancestor<DataGridRow>(e.OriginalSource as DependencyObject)==null);
    }
    private async void ShowNativeFileMenu()
    {
        if(!EnsureOnline()||nativeMenuOpen)return;if(taskCancel!=null){SetStatus("请等待当前任务完成后再打开文件菜单。");return;}var entries=SelectedFiles();if(entries.Count==0)return;var active=library!;
        try{nativeMenuOpen=true;ShellContextMenu.Show(this,entries.Select(x=>PathRules.Resolve(active.RootPath,x.RelativePath)).ToList(),null,async()=>await RenameCapturedFilesAsync(active,entries));}
        catch(Exception ex){ShowError(ex);}
        finally{nativeMenuOpen=false;}
        if(IsActiveLibrary(active)&&view is "files" or "search" or "favorites")await LoadFiles();
    }
    private void Tree_DoubleClick(object sender,MouseButtonEventArgs e)
    {
        if(e.ChangedButton!=MouseButton.Left||!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)||!EnsureOnline())return;
        var node=TreeHitNode(e.OriginalSource as DependencyObject);if(node?.Tag is not string path)return;
        e.Handled=true;try{OpenExternal(PathRules.Resolve(library!.RootPath,path));}catch(Exception ex){ShowError(ex);}
    }
    private TreeViewItem? TreeHitNode(DependencyObject? source)
    {
        if(Ancestor<System.Windows.Controls.Primitives.ToggleButton>(source)!=null||Ancestor<System.Windows.Controls.Primitives.ScrollBar>(source)!=null)return null;
        var node=Ancestor<TreeViewItem>(source);return node?.Tag is string&&Ancestor<TreeView>(node)==DirectoryTree?node:null;
    }
    private void Tree_RightClick(object sender,MouseButtonEventArgs e)
    {
        if(library==null)return;var node=TreeHitNode(e.OriginalSource as DependencyObject);if(node?.Tag is not string path)return;
        var active=library;node.IsSelected=true;var full=PathRules.Resolve(active.RootPath,path);var online=Directory.Exists(full);var menu=new ContextMenu();
        void AddAsync(string label,Func<Task> action,bool enabled=true,bool mutation=false)
        {
            var item=new MenuItem{Header=label,IsEnabled=enabled&&(!mutation||taskCancel==null)};
            item.Click+=async(_,_)=>
            {
                try
                {
                    if(!IsActiveLibrary(active)){SetStatus("资料库已切换，请重新打开目录菜单。");return;}
                    if(mutation&&taskCancel!=null){SetStatus("请等待当前任务完成后再执行该操作。");return;}
                    await action();
                }catch(Exception ex){ShowError(ex);}
            };
            menu.Items.Add(item);
        }
        void Add(string label,Action action,bool enabled=true,bool mutation=false)=>AddAsync(label,()=>{action();return Task.CompletedTask;},enabled,mutation);
        AddAsync("在软件中打开",async()=>{ClearSearchInput();relative=path;view="files";offset=0;await LoadFiles();});
        Add("打开源文件夹",()=>OpenExternal(full),online);
        Add("在新标签页打开",()=>NewTab(path));menu.Items.Add(new Separator());
        AddAsync("新建子文件夹",async()=>{var d=new FormDialog(this,"新建子文件夹").Text("name","名称");if(d.ShowDialog()==true)await RunOperations([new(FileAction.CreateDirectory,"",Path.Combine(path,d.Value("name")))],ConflictPolicy.Skip);},online,true);
        AddAsync("一键建立默认子文件夹",async()=>{var template=new FolderTemplates(Path.Combine(App.DataDirectory,"folder-templates.json")).Load().FirstOrDefault();if(template!=null)await RunOperations(FolderTemplates.Build(path,template.Folders),ConflictPolicy.Skip);else SetStatus("请先在设置中添加目录模板。");},online,true);
        AddAsync("重命名",()=>RenameTree(path),online&&path.Length>0,true);
        AddAsync("复制到…",()=>TransferTree(path,false),online&&path.Length>0,true);
        AddAsync("移动到…",()=>TransferTree(path,true),online&&path.Length>0,true);
        AddAsync("删除到回收站",()=>RunOperations([new(FileAction.Recycle,path)],ConflictPolicy.Skip),online&&path.Length>0,true);
        menu.Items.Add(new Separator());
        Add("设为项目",()=>{if(path.Length>0){GetOrCreateProject(path);SetStatus("项目档案已建立。");}},online&&path.Length>0,true);
        Add("项目分类资料",()=>{if(path.Length>0){var project=store.GetProjects(active.Id).Where(p=>PathRules.IsUnder(path,p.RelativePath)).OrderByDescending(p=>p.RelativePath.Length).FirstOrDefault();if(project!=null)OpenCategory(project);else SetStatus("请先把文件夹添加为项目，再整理分类资料。");}},online&&path.Length>0,true);
        Add("复制路径",()=>Clipboard.SetText(full));
        AddAsync("Windows 原生右键菜单",()=>ShowNativeTreeMenu(path),online&&path.Length>0,true);
        Add("刷新目录",()=>PopulateTree(node),online);
        node.ContextMenu=menu;menu.IsOpen=true;e.Handled=true;
    }
    private async Task RenameTree(string path)
    {var d=new FormDialog(this,"重命名文件夹").Text("name","新名称",Path.GetFileName(path));if(d.ShowDialog()==true)await RunOperations([new(FileAction.Rename,path,Path.Combine(Path.GetDirectoryName(path)??"",d.Value("name")))],ConflictPolicy.Skip);}
    private async Task ShowNativeTreeMenu(string path)
    {
        if(!EnsureOnline()||nativeMenuOpen)return;if(taskCancel!=null){SetStatus("请等待当前任务完成后再打开文件菜单。");return;}var active=library!;
        var entry=new FileEntry(active.Id,path,Path.GetFileName(path),true,0,DateTime.MinValue);
        try{nativeMenuOpen=true;ShellContextMenu.Show(this,[PathRules.Resolve(active.RootPath,path)],null,async()=>await RenameCapturedFilesAsync(active,[entry]));}
        catch(Exception ex){ShowError(ex);}
        finally{nativeMenuOpen=false;}
        if(IsActiveLibrary(active)&&view is "files" or "search" or "favorites")await LoadFiles();
    }
    private async Task TransferTree(string path,bool move)
    {
        if(!EnsureOnline())return;var destination=Dialogs.Folder(this,"选择资料库内的目标文件夹",library!.RootPath);if(destination==null)return;
        try{var target=Path.Combine(PathRules.Relative(library.RootPath,destination),Path.GetFileName(path));await RunOperations([new(move?FileAction.Move:FileAction.Copy,path,target)],ConflictPolicy.KeepBoth);}catch(Exception ex){ShowError(ex);}
    }
    private void SaveNewProject(ProjectInfo project)
    {
        store.SaveProject(project);foreach(var c in store.GetCategories(project.Id))store.RemoveCategory(c.Id);
        foreach(var name in preferences.ProjectCategoryDefaults)store.AddCategory(project.Id,name);
    }
    private ProjectInfo GetOrCreateProject(string path)
    {
        if(library==null)throw new InvalidOperationException("请先选择资料库。");
        var existing=store.GetProjects(library.Id).FirstOrDefault(x=>x.RelativePath.Equals(path,StringComparison.OrdinalIgnoreCase));if(existing!=null)return existing;
        var full=PathRules.Resolve(library.RootPath,path);if(path.Length==0||!File.Exists(full)&&!Directory.Exists(full))throw new InvalidOperationException("请选择实际存在的文件或文件夹。");
        var project=new ProjectInfo(Guid.NewGuid().ToString("N"),library.Id,path,Path.GetFileName(path),IsFile:File.Exists(full));SaveNewProject(project);return project;
    }
    private ProjectInfo? ResolveActionProject(bool create)
    {
        if(library==null)return null;if(view=="projects")return ActiveSelectedProject();if(loading)return null;var selected=ActiveSelectedFile();
        var subject=ActionTargets.ResolveSubject(library,relative,selected);if(subject.Length==0)return null;
        var existing=store.GetProjects(library.Id).Where(x=>PathRules.IsUnder(subject,x.RelativePath)).OrderByDescending(x=>x.RelativePath.Length).FirstOrDefault();
        return existing??(create?GetOrCreateProject(subject):null);
    }
    private async Task RenameFilesAsync(IReadOnlyList<FileEntry> selected)
    {
        if(!EnsureOnline())return;if(taskCancel!=null){SetStatus("请等待当前任务完成后再重命名。");return;}
        var active=library!;var files=selected.Where(x=>x.LibraryId==active.Id).ToList();if(files.Count!=selected.Count||files.Count==0)return;
        try
        {
            if(files.Count==1)
            {
                var d=new FormDialog(this,"重命名文件或文件夹","这会修改磁盘上的实际名称。").Text("name","新名称",files[0].Name);
                if(d.ShowDialog()==true&&IsActiveLibrary(active))await RunOperations([new(FileAction.Rename,files[0].RelativePath,Path.Combine(Path.GetDirectoryName(files[0].RelativePath)??"",d.Value("name")))],ConflictPolicy.Skip);
                return;
            }
            var dialog=new FormDialog(this,"批量重命名",$"已选择 {files.Count} 项。设置规则后将显示逐项预览；文件默认保留扩展名。").Text("find","查找文字").Text("replace","替换为").Text("prefix","添加前缀").Text("suffix","添加后缀").Check("number","添加顺序编号").Text("start","起始编号","1").Check("extension","保留文件扩展名",true);
            if(dialog.ShowDialog()!=true||!IsActiveLibrary(active))return;if(!int.TryParse(dialog.Value("start"),out var start)||start<0){SetStatus("起始编号必须是非负整数。");return;}
            await RunOperations(FileOperationService.BuildRename(files,dialog.Value("find"),dialog.Value("replace"),dialog.Value("prefix"),dialog.Value("suffix"),dialog.Checked("number"),start,dialog.Checked("extension")),ConflictPolicy.Skip);
        }catch(Exception ex){ShowError(ex);}
    }
    private void OpenCategory(ProjectInfo project)=>ShowProjectCategories(project);
    private void ResetTabs()
    {
        ResetNavigationHistory();
        changingTab=true;BrowseTabs.Items.Clear();var tab=CreateTab(new BrowseState());BrowseTabs.Items.Add(tab);BrowseTabs.SelectedItem=tab;changingTab=false;
    }
    private TabItem CreateTab(BrowseState state)
    {
        var tab=new TabItem{Tag=state};var header=new StackPanel{Orientation=Orientation.Horizontal};var text=new TextBlock{Text=TabTitle(state),MaxWidth=170,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
        var close=new Button{Content="×",MinHeight=20,Width=20,Padding=new Thickness(2,0,2,0),Margin=new Thickness(9,0,0,0),BorderThickness=new Thickness(0),Background=System.Windows.Media.Brushes.Transparent,ToolTip="关闭标签页",IsTabStop=false};close.Click+=(_,e)=>{e.Handled=true;CloseTab(tab);};header.Children.Add(text);header.Children.Add(close);tab.Header=header;return tab;
    }
    private string TabTitle(BrowseState state)=>state.View=="category"?"分类资料":state.View=="projects"?"项目中心":state.View=="favorites"?"收藏":state.View=="search"?"搜索："+state.Query:state.Relative.Length==0?library?.Name??"资料":Path.GetFileName(state.Relative);
    private void SaveTab(TabItem tab)
    {
        if(tab.Tag is not BrowseState state)return;
        state.Relative=relative;state.View=view;state.Query=view=="projects"?SearchBox.Text:query;state.Offset=offset;
        state.CategoryProjectId=categoryProjectId;state.SearchCurrentFolder=SearchScope.SelectedIndex==1;
        if(searchInputTimer.IsEnabled&&view!="projects")
        {state.Query=SearchBox.Text.Trim();state.View=state.Query.Length==0?"files":"search";state.Offset=0;}
        if(tab.Header is StackPanel panel&&panel.Children[0] is TextBlock text)text.Text=TabTitle(state);tab.ToolTip=Breadcrumb.Text;
    }
    private void RememberTab(){if(!changingTab&&BrowseTabs.SelectedItem is TabItem tab)SaveTab(tab);}
    private void NewTab_Click(object sender,RoutedEventArgs e)
    {
        if(view=="projects"){NewTab(ResolveActionFolder()??"");return;}
        NewTab(ActiveSelectedFile() is FileEntry{IsDirectory:true} file?file.RelativePath:relative);
    }
    private void NewTab(string path)
    {if(library==null)return;RememberTab();var tab=CreateTab(new BrowseState{Relative=path});BrowseTabs.Items.Add(tab);BrowseTabs.SelectedItem=tab;}
    private async void CloseTab(TabItem tab)
    {
        if(!BrowseTabs.Items.Contains(tab))return;
        if(BrowseTabs.Items.Count<=1){relative="";view="files";offset=0;ClearSearchInput();await LoadFiles();return;}
        var current=ReferenceEquals(BrowseTabs.SelectedItem,tab);var index=BrowseTabs.Items.IndexOf(tab);
        var next=current?(TabItem)BrowseTabs.Items[index>0?index-1:index+1]:null;
        BrowseTabs.Items.Remove(tab);
        if(current&&BrowseTabs.SelectedItem==null&&next!=null)BrowseTabs.SelectedItem=next;
    }
    private async void Tab_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(changingTab||library==null||e.Source!=BrowseTabs)return;
        if(e.RemovedItems.Count>0&&e.RemovedItems[0] is TabItem previous)SaveTab(previous);
        if(BrowseTabs.SelectedItem is not TabItem{Tag:BrowseState state})return;
        relative=state.Relative;view=state.View;query=state.Query;offset=state.Offset;categoryProjectId=state.CategoryProjectId;searchInputTimer.Stop();suppressSearch=true;SearchBox.Text=state.Query;SearchScope.SelectedIndex=state.SearchCurrentFolder?1:0;suppressSearch=false;
        if(view=="projects")RestoreProjectTabFilters();else if(view=="category"){var project=store.GetProjects(library.Id).FirstOrDefault(p=>p.Id==categoryProjectId);if(project!=null)ShowProjectCategories(project);else{view="projects";LoadProjects(true);}}else await LoadFiles();
    }
}

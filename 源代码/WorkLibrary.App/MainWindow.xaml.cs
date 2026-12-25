using System.IO;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WorkLibrary.Core;

namespace WorkLibrary.App;
public partial class MainWindow : Window
{
    private readonly WorkspaceStore store;
    private readonly IndexService index;
    private readonly SearchService search;
    private readonly QuickAccessStore quickAccess;
    private AppPreferences preferences=new();
    private LibraryInfo? library;
    private string relative="", view="files", query="";
    private int offset;
    private const int PageSize=300;
    private const int PageFetchSize=PageSize+1;
    private List<FileEntry> visibleFiles=[];
    private bool hasNextPage;
    private bool initializing=true, loading;
    private bool updatingMetadata;
    private bool updatingDirectoryTree;
    private bool discovering;
    private int loadGeneration,activeLoads;
    private CancellationTokenSource? taskCancel;
    private CancellationTokenSource? loadCancel;
    private FileSystemWatcher? watcher;
    private bool dirty;
    private bool fullRescan;
    private long lastChangeTicks;
    private readonly ConcurrentDictionary<string,byte> changedPaths=new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<(string Old,string New)> renamedPaths=new();
    private readonly DispatcherTimer changeTimer=new(){Interval=TimeSpan.FromSeconds(3)};
    private readonly TaskCompletionSource ready=new();
    public Task Ready=>ready.Task;
    public MainWindow(string dbPath,string? initialRoot=null)
    {
        InitializeComponent();
        store=new WorkspaceStore(dbPath);index=new IndexService(store);search=new SearchService(store);
        quickAccess=new QuickAccessStore(Path.Combine(App.DataDirectory,"quick-access.json"));
        preferences=new PreferencesStore(Path.Combine(App.DataDirectory,"preferences.json")).Load();InitializeInteraction();
        Loaded+=async(_,_)=>
        {
            try
            {
                if(initialRoot!=null&&Directory.Exists(initialRoot)&&store.ListLibraries().Count==0)
                {
                    var added=store.AddLibrary(initialRoot);var technical=Directory.EnumerateDirectories(initialRoot).FirstOrDefault(x=>Path.GetFileName(x)=="技术工作");
                    if(technical!=null){added=added with{TechnicalRelativePath=PathRules.Relative(initialRoot,technical)};store.UpdateLibrary(added);}
                    if(App.Smoke)await index.ScanAsync(added,null,CancellationToken.None);
                }
                ReloadLibraries();
                if(LibrarySelector.Items.Count>0){LibrarySelector.SelectedIndex=0;await SwitchLibrary();}
                initializing=false;
                store.BackupDaily();
                if(!App.Smoke&&library!=null&&Directory.Exists(library.RootPath)){dirty=true;fullRescan=true;lastChangeTicks=DateTime.UtcNow.Ticks;}
            }
            catch(Exception ex){ShowError(ex);}
            finally{initializing=false;ready.TrySetResult();}
        };
        changeTimer.Tick+=async(_,_)=>
        {
            if(!dirty||loading||nativeMenuOpen||taskCancel!=null||library==null||DateTime.UtcNow.Ticks-lastChangeTicks<TimeSpan.FromSeconds(3).Ticks)return;dirty=false;
            if(view=="files")await LoadFiles();
            if(!App.Smoke)await RefreshChanges();
        };
        changeTimer.Start();
        Closing+=(_,e)=>
        {
            FlushMetadata();
            if(metadataDrafts.Count>0&&!App.Smoke){SetStatus("还有未保存的标签或备注，请重新选择资料并保存后关闭。");e.Cancel=true;return;}
            if(taskCancel!=null&&!App.Smoke){taskCancel.Cancel();SetStatus("正在停止当前任务；结束后即可关闭软件。");e.Cancel=true;return;}
            taskCancel?.Cancel();loadCancel?.Cancel();watcher?.Dispose();changeTimer.Stop();searchInputTimer.Stop();metadataTimer.Stop();
        };
    }
    public string SmokeSummary()=>$"Library={library?.RootPath}\nRows={visibleFiles.Count}\nProjects={store.GetProjects(library?.Id??"").Count}\nView={view}\nErrors={(File.Exists(Path.Combine(App.DataDirectory,"errors.log"))?"yes":"no")}";
    public async Task PrepareSmoke(string target)
    {
        if(library==null)return;
        foreach(var c in index.DiscoverProjects(library))if(!store.GetProjects(library.Id).Any(x=>x.RelativePath==c.RelativePath))store.SaveProject(new(Guid.NewGuid().ToString("N"),library.Id,c.RelativePath,c.DisplayName,c.Year,c.Month,Types:c.DisplayName.Contains("管线")?"管线探测":c.DisplayName.Contains("基坑")?"基坑沉降":"联合测绘",Status:"进行中"));
        var testProject=store.GetProjects(library.Id).FirstOrDefault(x=>!x.IsFile);
        if(testProject!=null)
        {
            var pending=new List<Task>();for(var i=0;i<12;i++){view="files";relative=i%2==0?"":testProject.RelativePath;pending.Add(LoadFiles());}
            await Task.WhenAll(pending);
            if(relative!=testProject.RelativePath||visibleFiles.Any(x=>x.LibraryId!=library.Id||!PathRules.IsUnder(x.RelativePath,relative)))throw new InvalidOperationException("快速导航验证未通过。");
            SetStatus("快速导航状态验证通过。");
        }
        if(target=="projects"){view="projects";LoadProjects(true);}
        else if(target=="category"&&testProject!=null){ShowProjectCategories(testProject);}
        else if(target=="project"){var p=store.GetProjects(library.Id).FirstOrDefault(x=>!x.IsFile);if(p!=null){relative=p.RelativePath;view="files";await LoadFiles();}}
        else{relative="";view="files";await LoadFiles();}
    }
    private void ShowError(Exception ex)
    {if(App.Smoke){File.AppendAllText(Path.Combine(App.DataDirectory,"errors.log"),ex+Environment.NewLine);return;}MessageBox.Show(this,ex.Message,"操作未完成",MessageBoxButton.OK,MessageBoxImage.Warning);}
    private void SetStatus(string value)=>StatusText.Text=value;
    private bool EnsureOnline()
    {
        if(library==null){SetStatus("请先选择工作资料文件夹。");return false;}
        if(!Directory.Exists(library.RootPath)){SetStatus("资料库离线：请检查路径，或在设置中重新关联根目录。");return false;}return true;
    }
    private void ReloadLibraries(string? selectedId=null)
    {var libs=store.ListLibraries();LibrarySelector.ItemsSource=libs;if(selectedId!=null)LibrarySelector.SelectedItem=libs.FirstOrDefault(x=>x.Id==selectedId);}
    private async void Library_Changed(object sender,SelectionChangedEventArgs e){if(!initializing)await SwitchLibrary();}
    private async Task SwitchLibrary()
    {
        FlushMetadata();
        if(taskCancel!=null){SetStatus("当前任务完成后再切换资料库。");return;}
        ClearSearchInput();var selectedLibrary=LibrarySelector.SelectedItem as LibraryInfo;library=selectedLibrary==null?null:store.ListLibraries().FirstOrDefault(x=>x.Id==selectedLibrary.Id);relative="";offset=0;view="files";FileGrid.ItemsSource=null;ProjectGrid.ItemsSource=null;
        watcher?.Dispose();watcher=null;changedPaths.Clear();while(renamedPaths.TryDequeue(out _)){}dirty=false;fullRescan=false;DirectoryTree.Items.Clear();
        if(library==null){loadCancel?.Cancel();++loadGeneration;SetPanels(false);return;}
        RefreshQuickAccess();
        ResetTabs();
        LibraryState.Text=Directory.Exists(library.RootPath)?"本地资料库已连接":"资料库离线 · 保留管理信息";
        var root=new TreeViewItem{Header=library.Name,Tag="",IsExpanded=true};DirectoryTree.Items.Add(root);PopulateTree(root);
        if(Directory.Exists(library.RootPath))
        {
            try
            {
                var watched=library;
                void Queue(Action action){if(Dispatcher.HasShutdownStarted)return;Dispatcher.BeginInvoke(new Action(()=>{if(library?.Id==watched.Id&&library.RootPath==watched.RootPath)action();}));}
                void Changed(string full){changedPaths[PathRules.Relative(watched.RootPath,full)]=0;lastChangeTicks=DateTime.UtcNow.Ticks;dirty=true;if(changedPaths.Count>5000)fullRescan=true;}
                watcher=new FileSystemWatcher(library.RootPath){IncludeSubdirectories=true,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite,InternalBufferSize=32768};
                watcher.Changed+=(_,a)=>Queue(()=>Changed(a.FullPath));watcher.Created+=(_,a)=>Queue(()=>Changed(a.FullPath));watcher.Deleted+=(_,a)=>Queue(()=>Changed(a.FullPath));
                watcher.Renamed+=(_,a)=>Queue(()=>{renamedPaths.Enqueue((PathRules.Relative(watched.RootPath,a.OldFullPath),PathRules.Relative(watched.RootPath,a.FullPath)));Changed(a.OldFullPath);Changed(a.FullPath);});
                watcher.Error+=(_,_)=>Queue(()=>{fullRescan=true;lastChangeTicks=DateTime.UtcNow.Ticks;dirty=true;});watcher.EnableRaisingEvents=true;
            }catch(Exception ex){SetStatus("自动监听未启用："+ex.Message);}
        }
        await search.WarmAsync(library);
        await LoadFiles();
    }
    private void RefreshQuickAccess()
    {
        if (QuickAccessList == null) return;
        QuickAccessList.ItemsSource = library == null ? null : quickAccess.List(library.Id);
    }

    private QuickAccessItem? SelectedQuickAccess() => QuickAccessList.SelectedItem as QuickAccessItem;

    private void RecordQuickAccess(string kind, string path, string name, string? projectId = null, string? categoryId = null)
    {
        if (library == null) return;
        quickAccess.Touch(new QuickAccessItem(library.Id, path, kind, name, projectId, categoryId));
        RefreshQuickAccess();
    }

    private async void QuickAccess_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        var item = SelectedQuickAccess();
        if (item == null || library == null || !item.LibraryId.Equals(library.Id, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            quickAccess.Touch(item); RefreshQuickAccess();
            if (item.TargetKind == "project")
            {
                var project = store.GetProjects(library.Id).FirstOrDefault(x => x.Id == item.ProjectId) ?? store.GetProjects(library.Id).FirstOrDefault(x => x.RelativePath.Equals(item.RelativePath, StringComparison.OrdinalIgnoreCase));
                if (project != null) { if (project.IsFile) OpenExternal(PathRules.Resolve(library.RootPath, project.RelativePath)); else { ClearSearchInput(); relative = project.RelativePath; view = "files"; offset = 0; await LoadFiles(); } }
            }
            else if (item.TargetKind == "projects")
            {
                ClearSearchInput(); view = "projects"; LoadProjects(true);
            }
            else if (item.TargetKind == "category")
            {
                var project = store.GetProjects(library.Id).FirstOrDefault(x => x.Id == item.ProjectId);
                if (project != null) ShowProjectCategories(project);
            }
            else
            {
                ClearSearchInput(); relative = item.RelativePath; view = "files"; offset = 0; await LoadFiles();
            }
        }
        catch (Exception error) { ShowError(error); }
    }

    private void QuickAccess_RightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject) is ListBoxItem row && row.DataContext is QuickAccessItem item)
        {
            QuickAccessList.SelectedItem = item;
        }
    }

    private void QuickAccess_RightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject) == null) return;
        if (SelectedQuickAccess() is not QuickAccessItem item) return;
        var menu = new ContextMenu();
        var pin = new MenuItem { Header = item.IsPinned ? "取消固定" : "固定到快速入口" };
        pin.Click += (_, _) => { if (quickAccess.SetPinned(item.LibraryId, item.TargetKind, item.RelativePath, !item.IsPinned, item.ProjectId, item.CategoryId)) RefreshQuickAccess(); else SetStatus("固定入口最多保留 10 个。"); };
        var remove = new MenuItem { Header = "从快速入口移除" };
        remove.Click += (_, _) => { quickAccess.Remove(item); RefreshQuickAccess(); };
        menu.Items.Add(pin); menu.Items.Add(remove);
        menu.PlacementTarget = QuickAccessList; menu.IsOpen = true; e.Handled = true;
    }
    private void PopulateTree(TreeViewItem node)
    {
        if(library==null)return;var rel=node.Tag?.ToString()??"";
        var wasUpdating=updatingDirectoryTree;updatingDirectoryTree=true;
        var selected=DirectoryTree.SelectedItem as TreeViewItem;
        try
        {
            var full=PathRules.Resolve(library.RootPath,rel);if(!Directory.Exists(full)){node.Items.Clear();return;}
            var existing=node.Items.OfType<TreeViewItem>().Where(x=>x.Tag is string).ToDictionary(x=>(string)x.Tag,StringComparer.OrdinalIgnoreCase);
            var children=new List<TreeViewItem>();
            foreach(var dir in Directory.EnumerateDirectories(full).OrderBy(Path.GetFileName,StringComparer.CurrentCultureIgnoreCase).Take(500))
            {
                if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)continue;
                var path=PathRules.Relative(library.RootPath,dir);
                if(!existing.TryGetValue(path,out var child))
                {
                    child=new TreeViewItem{Header=Path.GetFileName(dir),Tag=path};
                    child.Items.Add(new TreeViewItem{Header="加载中…"});
                    child.Expanded+=(_,_)=>{if(child.Items.Count==1&&child.Items[0] is TreeViewItem item&&item.Tag==null)PopulateTree(child);};
                }
                child.Header=Path.GetFileName(dir);child.Tag=path;children.Add(child);
            }
            // Keep surviving node instances, including their selection and expanded descendants.
            var retained=children.ToHashSet();
            foreach(var item in node.Items.Cast<object>().ToList())if(item is not TreeViewItem child||!retained.Contains(child))node.Items.Remove(item);
            for(var i=0;i<children.Count;i++)
            {
                if(i<node.Items.Count&&ReferenceEquals(node.Items[i],children[i]))continue;
                var oldIndex=node.Items.IndexOf(children[i]);if(oldIndex>=0)node.Items.RemoveAt(oldIndex);
                node.Items.Insert(i,children[i]);
            }
            if(selected!=null&&Ancestor<TreeView>(selected)==DirectoryTree)selected.IsSelected=true;
        }catch(Exception ex){SetStatus("目录暂时无法展开："+ex.Message);}
        finally{updatingDirectoryTree=wasUpdating;}
    }
    private async void Tree_Selected(object sender,RoutedPropertyChangedEventArgs<object> e)
    {
        // A tree repaint is not navigation. Only retain the old fallback when the browsed folder truly disappeared.
        if(updatingDirectoryTree&&(view!="files"||library==null||Directory.Exists(PathRules.Resolve(library.RootPath,relative))))return;
        if(e.NewValue is TreeViewItem n&&n.Tag is string path){RecordQuickAccess("folder",path,path.Length==0?library!.Name:Path.GetFileName(path));ClearSearchInput();relative=path;offset=0;view="files";await LoadFiles();}
    }
    private void RefreshTreeNodes(IEnumerable<string> paths)
    {
        var changed=paths.ToList();var fullRefresh=changed.Contains("",StringComparer.OrdinalIgnoreCase);
        var affected=changed.SelectMany(x=>new[]{x,Path.GetDirectoryName(x)??""}).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nodes=new List<TreeViewItem>();void Walk(ItemsControl control){foreach(var child in control.Items.OfType<TreeViewItem>().ToList()){nodes.Add(child);Walk(child);}}Walk(DirectoryTree);
        foreach(var node in nodes)if(node.Tag is string rel&&(fullRefresh||affected.Contains(rel))&&Ancestor<TreeView>(node)==DirectoryTree)
        {if(node.IsExpanded||node.Items.Count==0||node.Items.OfType<TreeViewItem>().Any(x=>x.Tag is string))PopulateTree(node);}
    }
    private void SetPanels(bool projects)
    {WelcomePanel.Visibility=library==null?Visibility.Visible:Visibility.Collapsed;FilesPanel.Visibility=projects?Visibility.Collapsed:Visibility.Visible;ProjectsPanel.Visibility=projects?Visibility.Visible:Visibility.Collapsed;CategoryHost.Visibility=Visibility.Collapsed;CategoryHost.Content=null;}
    private async Task LoadFiles()
    {
        FlushMetadata();
        if(library==null)return;loadCancel?.Cancel();var currentCancel=new CancellationTokenSource();loadCancel=currentCancel;var token=currentCancel.Token;var generation=++loadGeneration;activeLoads++;loading=true;hasNextPage=false;UpdateActionButtons();
        try
        {
            SetPanels(false);var active=library;var current=relative;var currentView=view;var currentQuery=query;var currentOffset=offset;
            PageTitle.Text=view=="favorites"?"收藏与常用":view=="search"?"资料搜索":string.IsNullOrEmpty(relative)?"全部工作资料":Path.GetFileName(relative);
            PageSubtitle.Text=view=="search"?(SearchScope.SelectedIndex==1?"搜索范围：当前文件夹及子文件夹":"搜索范围：整个资料库")+" · 名称、路径、标签、备注":view=="favorites"?"常用文件和文件夹的快捷入口":"双击打开 · Ctrl / Shift 多选 · 右键查看更多操作";
            Breadcrumb.Text=PathRules.Resolve(active.RootPath,current);
            var searchResult=currentView=="search"?await search.SearchAsync(active,currentQuery,preferences.SearchEngine,currentOffset,PageFetchSize,token,SearchScope.SelectedIndex==1?current:""):null;
            var loadedFiles=searchResult?.Items??await Task.Run(()=>currentView=="favorites"?store.ListFavorites(active.Id).Skip(currentOffset).Take(PageFetchSize).ToList():Directory.Exists(active.RootPath)?IndexService.ReadDirectory(active,current,currentOffset,PageFetchSize,token):store.ListEntries(active.Id,current,currentOffset,PageFetchSize),token);
            if(generation!=loadGeneration||library?.Id!=active.Id||relative!=current||view!=currentView||query!=currentQuery||offset!=currentOffset)return;
            hasNextPage=loadedFiles.Count>PageSize;
            visibleFiles=loadedFiles.Take(PageSize).ToList();
            var selectedPaths=FileGrid.SelectedItems.OfType<FileEntry>().Select(f=>f.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            FileGrid.ItemsSource=visibleFiles;
            foreach(var file in visibleFiles.Where(f=>selectedPaths.Contains(f.RelativePath)))FileGrid.SelectedItems.Add(file);
            ResultCount.Text=$"第 {currentOffset/PageSize+1} 页 · 本页 {visibleFiles.Count} 项";
            SetStatus(searchResult!=null?$"{searchResult.Engine} · 搜索 {searchResult.ElapsedMilliseconds} 毫秒{(searchResult.Fallback?" · 已回退到本机索引":"")}":Directory.Exists(active.RootPath)?"准备就绪":"离线模式：显示已索引内容，文件操作不可用。");
            if (currentView == "files") RecordQuickAccess("folder", current, current.Length == 0 ? active.Name : Path.GetFileName(current));
            UpdateActionButtons();UpdateWorkspace();RememberTab();RememberNavigation();
        }catch(OperationCanceledException){}catch(Exception ex){if(generation==loadGeneration){visibleFiles=[];FileGrid.ItemsSource=visibleFiles;hasNextPage=false;UpdateWorkspace();FilesEmptyTitle.Text="无法读取这个位置";FilesEmptyHint.Text="可后退到上一个位置，或检查文件夹是否已移动。";SetStatus(ex.Message);}}finally{activeLoads--;if(generation==loadGeneration)loading=false;if(ReferenceEquals(loadCancel,currentCancel))loadCancel=null;currentCancel.Dispose();UpdateActionButtons();}
    }
    private async void Browse_Click(object sender,RoutedEventArgs e){ClearSearchInput();view="files";relative="";offset=0;await LoadFiles();}
    private async void Favorites_Click(object sender,RoutedEventArgs e){ClearSearchInput();view="favorites";relative="";offset=0;await LoadFiles();}
    private async void Up_Click(object sender,RoutedEventArgs e){var category=view=="category";ClearSearchInput();view="files";if(!category)relative=Path.GetDirectoryName(relative)??"";offset=0;await LoadFiles();}
    private async void Previous_Click(object sender,RoutedEventArgs e){offset=Math.Max(0,offset-PageSize);await LoadFiles();}
    private async void Next_Click(object sender,RoutedEventArgs e){if(loading||!hasNextPage)return;offset+=PageSize;await LoadFiles();}
    private async void Search_Click(object sender,RoutedEventArgs e)
    {searchInputTimer.Stop();if(library==null)return;if(view=="projects"){LoadProjects();return;}if(view=="category"){suppressSearch=true;SearchScope.SelectedIndex=0;suppressSearch=false;}query=SearchBox.Text.Trim();view=string.IsNullOrEmpty(query)?"files":"search";offset=0;await LoadFiles();}
    private void Search_KeyDown(object sender,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;Search_Click(sender,e);}else if(e.Key==Key.Escape){e.Handled=true;ClearSearch_Click(sender,e);}}
    private async void AddLibrary_Click(object sender,RoutedEventArgs e)
    {
        if(taskCancel!=null){SetStatus("请等待当前任务完成。");return;}var path=Dialogs.Folder(this,"选择工作资料总文件夹");if(path==null)return;
        try
        {
            var existing=store.ListLibraries().FirstOrDefault(x=>Path.GetFullPath(x.RootPath).Equals(Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase));
            if(existing!=null){ReloadLibraries(existing.Id);return;}
            var directories=Directory.EnumerateDirectories(path).Select(Path.GetFileName).Where(x=>x!=null).Cast<string>().ToList();
            var dialog=new FormDialog(this,"接入资料库","选择技术工作目录，用于识别年度项目。其他目录沿用原名称。").Text("name","资料库名称",Path.GetFileName(path.TrimEnd('\\'))).Choice("technical","技术工作目录",new[]{"暂不指定"}.Concat(directories),directories.FirstOrDefault(x=>x.Contains("技术工作"))??"暂不指定");
            if(dialog.ShowDialog()!=true)return;var lib=store.AddLibrary(path,dialog.Value("name"));lib=lib with{TechnicalRelativePath=dialog.Value("technical")=="暂不指定"?"":dialog.Value("technical")};store.UpdateLibrary(lib);ReloadLibraries(lib.Id);await ScanLibrary(true);
        }catch(Exception ex){ShowError(ex);}
    }
    private async void Scan_Click(object sender,RoutedEventArgs e)=>await ScanLibrary(true);
    private void CancelTask_Click(object sender,RoutedEventArgs e){taskCancel?.Cancel();SetStatus("正在停止；已完成操作会保留。");}
    private async Task ScanLibrary(bool showSummary)
    {
        if(!EnsureOnline()||taskCancel!=null)return;taskCancel=new();CancelScanButton.IsEnabled=true;LibrarySelector.IsEnabled=false;UpdateActionButtons();var active=library!;
        try
        {
            var report=await index.ScanAsync(active,new Progress<ScanProgress>(p=>SetStatus($"建立索引：{p.Processed:N0} 项 · {p.CurrentPath} · 跳过 {p.Errors} 项")),taskCancel.Token);
            if(showSummary&&report.Errors.Count>0)Dialogs.Table(this,"扫描问题（原文件未修改）",report.Errors.Select(x=>new{Message=x}),[("说明","Message",-1)]);
            RefreshTreeNodes([""]);
            await search.WarmAsync(active);
            if(view=="projects")LoadProjects();else if(view=="category")RefreshCategoryWorkspace();else await LoadFiles();
            SetStatus($"索引{(report.Cancelled?"已停止":"完成")}：{report.Processed:N0} 项，{report.Errors.Count} 个问题。");
        }catch(Exception ex){ShowError(ex);}finally{taskCancel.Dispose();taskCancel=null;CancelScanButton.IsEnabled=false;LibrarySelector.IsEnabled=true;UpdateActionButtons();}
    }
    private async Task RefreshChanges()
    {
        if(!EnsureOnline()||taskCancel!=null)return;
        if(fullRescan){fullRescan=false;changedPaths.Clear();while(renamedPaths.TryDequeue(out _)){}await ScanLibrary(false);return;}
        var paths=changedPaths.Keys.ToList();foreach(var path in paths)changedPaths.TryRemove(path,out _);
        if(paths.Count==0)return;if(!FlushMetadata())return;var active=library!;taskCancel=new();CancelScanButton.IsEnabled=true;LibrarySelector.IsEnabled=false;UpdateActionButtons();
        try
        {
            while(renamedPaths.TryDequeue(out var rename)){store.ReconcileExternalRename(active.Id,rename.Old,rename.New);if(PathRules.IsUnder(relative,rename.Old))relative=rename.New+relative[rename.Old.Length..];}
            var report=await index.RefreshAsync(active,paths,new Progress<ScanProgress>(p=>SetStatus($"更新索引：{p.Processed:N0} 项 · {p.CurrentPath}")),taskCancel.Token);
            library=store.ListLibraries().FirstOrDefault(x=>x.Id==active.Id)??active;
            RefreshTreeNodes(paths);
            await search.WarmAsync(active);
            if(view=="projects")LoadProjects();else if(view=="category")RefreshCategoryWorkspace();else await LoadFiles();
            SetStatus($"目录索引{(report.Cancelled?"已停止更新":"已更新")}：{report.Processed} 项，{report.Errors.Count} 个问题。");
        }catch(Exception ex){SetStatus("索引更新未完成："+ex.Message);fullRescan=true;dirty=true;lastChangeTicks=DateTime.UtcNow.Ticks;}
        finally{taskCancel.Dispose();taskCancel=null;CancelScanButton.IsEnabled=false;LibrarySelector.IsEnabled=true;UpdateActionButtons();}
    }
    private void File_SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        FlushMetadata();metadataFile=null;metadataDirty=false;
        UpdateActionButtons();
        updatingMetadata=true;
        try
        {
            if(view is "projects" or "category"||library==null||FileGrid.SelectedItem is not FileEntry file||file.LibraryId!=library.Id){SelectedName.Text="选择文件或文件夹";SelectedPath.Text="";TagsBox.Text="";NotesBox.Text="";FavoriteCheck.IsChecked=false;return;}
            metadataFile=file;SelectedName.Text=FileGrid.SelectedItems.Count>1?$"已选 {FileGrid.SelectedItems.Count} 项 · 当前：{file.Name}":file.Name;SelectedPath.Text=file.RelativePath;var meta=store.GetMetadata(library.Id,file.RelativePath);
            if(metadataDrafts.TryGetValue((file.LibraryId,file.RelativePath),out var draft)){TagsBox.Text=draft.Tags;NotesBox.Text=draft.Notes;metadataDirty=true;MetadataSaveState.Text="有未保存草稿，请点击立即保存";}
            else{TagsBox.Text=meta.Tags;NotesBox.Text=meta.Notes;MetadataSaveState.Text="标签与备注自动保存";}
            FavoriteCheck.IsChecked=meta.Favorite;
        }catch(Exception ex){ShowError(ex);}finally{updatingMetadata=false;}
    }
    private void SaveMetadata_Click(object sender,RoutedEventArgs e)
    {if(FlushMetadata())SetStatus("资料信息已保存。");}
    private async void Favorite_Changed(object sender,RoutedEventArgs e)
    {
        if(updatingMetadata||ActiveSelectedFile() is not FileEntry file)return;
        try
        {
            var previous=store.GetMetadata(file.LibraryId,file.RelativePath);var favorite=FavoriteCheck.IsChecked==true;
            store.SaveMetadata(previous with{Favorite=favorite});
            if(view=="favorites"&&!favorite){if(visibleFiles.Count<=1)offset=Math.Max(0,offset-PageSize);await LoadFiles();}
            SetStatus(favorite?"已加入收藏，可在左侧“收藏与常用”中查看。":"已取消收藏。");
        }
        catch(Exception ex)
        {
            updatingMetadata=true;try{FavoriteCheck.IsChecked=store.GetMetadata(file.LibraryId,file.RelativePath).Favorite;}catch{FavoriteCheck.IsChecked=false;}finally{updatingMetadata=false;}
            ShowError(ex);
        }
    }
    private async void File_DoubleClick(object sender,MouseButtonEventArgs e)
    {if(loading||e.ChangedButton!=MouseButton.Left||Ancestor<DataGridRow>(e.OriginalSource as DependencyObject)?.Item is not FileEntry file||!EnsureOnline()||file.LibraryId!=library!.Id)return;e.Handled=true;if(TryHandleModifiedFileDoubleClick(file,e))return;if(file.IsDirectory){RecordQuickAccess("folder",file.RelativePath,file.Name);ClearSearchInput();relative=file.RelativePath;offset=0;view="files";await LoadFiles();}else OpenExternal(PathRules.Resolve(library!.RootPath,file.RelativePath));}
    private async void File_KeyDown(object sender,KeyEventArgs e){if(e.Key==Key.Apps||e.Key==Key.F10&&Keyboard.Modifiers==ModifierKeys.Shift){e.Handled=true;ShowFileCommands(SelectedFiles().Count==0);}else if(e.Key==Key.Enter&&Keyboard.Modifiers==ModifierKeys.None){e.Handled=true;await OpenSelectionAsync();}}
    private void OpenExternal(string path)
    {try{Process.Start(new ProcessStartInfo(path){UseShellExecute=true});}catch(Exception ex){ShowError(ex);}}
    private void Explorer_Click(object sender,RoutedEventArgs e)=>OpenActiveSource();
    private void Reveal_Click(object sender,RoutedEventArgs e)
    {if(!EnsureOnline()||ActiveSelectedFile() is not FileEntry file)return;try{var path=PathRules.Resolve(library!.RootPath,file.RelativePath);Process.Start(new ProcessStartInfo("explorer.exe",$"/select,\"{path}\""){UseShellExecute=true});}catch(Exception ex){ShowError(ex);}}
    private void CopyPath_Click(object sender,RoutedEventArgs e){if(ActiveSelectedFile() is FileEntry file){try{Clipboard.SetText(PathRules.Resolve(library!.RootPath,file.RelativePath));SetStatus("完整路径已复制。");}catch(Exception ex){ShowError(ex);}}}
    private List<FileEntry> SelectedFiles()=>view is "projects" or "category"||loading?[]:FileGrid.SelectedItems.Cast<FileEntry>().Where(x=>x.LibraryId==library?.Id).ToList();
    private async void ProjectFolders_Click(object sender,RoutedEventArgs e)
    {
        if(!EnsureOnline())return;
        try
        {
            var folder=ResolveActionFolder();if(folder==null){SetStatus("请先选中项目。");return;}
            var templates=new FolderTemplates(Path.Combine(App.DataDirectory,"folder-templates.json"));var saved=templates.Load();
            var template=saved.FirstOrDefault();if(template==null){SetStatus("请在设置中添加项目子文件夹模板。");return;}
            await RunOperations(FolderTemplates.Build(folder,template.Folders),ConflictPolicy.Skip);
        }catch(Exception ex){ShowError(ex);}
    }
    private async void NewFolder_Click(object sender,RoutedEventArgs e)
    {if(!EnsureOnline()||view!="files")return;var d=new FormDialog(this,"新建文件夹").Text("name","文件夹名称");if(d.ShowDialog()==true)await RunOperations([new(FileAction.CreateDirectory,"",Path.Combine(relative,d.Value("name")))],ConflictPolicy.Skip);}
    private async void Rename_Click(object sender,RoutedEventArgs e)
    =>await RenameFilesAsync(SelectedFiles());
    private async void Transfer_Click(object sender,RoutedEventArgs e)
    {
        if(!EnsureOnline())return;var files=SelectedFiles();if(files.Count==0)return;
        var dialog=new FormDialog(this,"复制或移动",$"已选择 {files.Count} 项。目标必须位于当前资料库内。").Choice("action","操作",["复制","移动"]).Choice("conflict","遇到同名项",["跳过同名项","保留两份"]);
        if(dialog.ShowDialog()!=true)return;var target=Dialogs.Folder(this,"选择目标文件夹",library!.RootPath);if(target==null)return;
        try{var rel=PathRules.Relative(library.RootPath,target);PathRules.Resolve(library.RootPath,rel);await RunOperations(files.Select(x=>new FileRequest(dialog.Value("action")=="复制"?FileAction.Copy:FileAction.Move,x.RelativePath,Path.Combine(rel,x.Name))).ToList(),dialog.Value("conflict")=="保留两份"?ConflictPolicy.KeepBoth:ConflictPolicy.Skip);}catch(Exception ex){ShowError(ex);}
    }
    private async void Delete_Click(object sender,RoutedEventArgs e)
    {if(!EnsureOnline())return;var files=SelectedFiles();if(files.Count>0)await RunOperations(files.Select(x=>new FileRequest(FileAction.Recycle,x.RelativePath)).ToList(),ConflictPolicy.Skip);}
    private async Task<List<FileResult>?> RunOperations(IReadOnlyList<FileRequest> requests,ConflictPolicy policy)
    {
        if(!EnsureOnline()||taskCancel!=null||!FlushMetadata())return null;var active=library!;var operationCancel=new CancellationTokenSource();taskCancel=operationCancel;CancelScanButton.IsEnabled=true;LibrarySelector.IsEnabled=false;UpdateActionButtons();
        try
        {
            var engine=new FileOperationService(active.RootPath);
            var preview=await Task.Run(()=>engine.Preview(requests,policy));if(operationCancel.IsCancellationRequested||!Dialogs.Preview(this,preview))return null;
            var reviewed=preview.Where(x=>x.CanExecute).Select(x=>x.Request).ToList();
            var results=await engine.ExecuteAsync(reviewed,ConflictPolicy.Skip,new Progress<OperationProgress>(p=>SetStatus($"文件整理 {p.Completed}/{p.Total} · {p.Current}")),operationCancel.Token);
            results.AddRange(preview.Where(x=>!x.CanExecute).Select(x=>new FileResult(x.Request,false,x.Message.StartsWith("跳过"),x.Request.DestinationRelativePath,x.Message)));
            for(var i=0;i<results.Count;i++)
            {
                var result=results[i];
                var detail=result.Message;
                try{if(result.Success&&!result.Skipped){if(result.Request.Action is FileAction.Move or FileAction.Rename){store.ApplyPathChange(active.Id,result.Request.SourceRelativePath,result.DestinationRelativePath);if(PathRules.IsUnder(relative,result.Request.SourceRelativePath))relative=result.DestinationRelativePath+relative[result.Request.SourceRelativePath.Length..];}else if(result.Request.Action==FileAction.Recycle){store.MarkPathMissing(active.Id,result.Request.SourceRelativePath);if(PathRules.IsUnder(relative,result.Request.SourceRelativePath))relative=Path.GetDirectoryName(result.Request.SourceRelativePath)??"";}}}
                catch(Exception ex){detail+=" 文件操作已完成，但管理关联需要核对："+ex.Message;SetStatus(detail);}
                results[i]=result with{Message=detail};
                store.AddLog(new(Guid.NewGuid().ToString("N"),DateTime.UtcNow,active.Id,result.Request.Action.ToString(),result.Request.SourceRelativePath,result.DestinationRelativePath,ResultStatus(result),detail));
            }
            library=store.ListLibraries().FirstOrDefault(x=>x.Id==active.Id)??active;
            RefreshTreeNodes(results.SelectMany(x=>new[]{x.Request.SourceRelativePath,x.DestinationRelativePath}).Where(x=>x.Length>0));
            if(view=="projects")LoadProjects();else if(view=="category")RefreshCategoryWorkspace();else await LoadFiles();Dialogs.Table(this,"操作结果",results.Select(x=>new{Action=ActionName(x.Request.Action),Source=x.Request.SourceRelativePath,Destination=x.DestinationRelativePath,Status=ResultStatus(x),x.Message}),[("操作","Action",85),("源位置","Source",-1),("目标位置","Destination",-1),("结果","Status",70),("说明","Message",210)]);dirty=true;
            return results;
        }catch(Exception ex){ShowError(ex);return null;}finally{operationCancel.Dispose();if(ReferenceEquals(taskCancel,operationCancel))taskCancel=null;CancelScanButton.IsEnabled=false;LibrarySelector.IsEnabled=true;UpdateActionButtons();}
    }
    private static string ResultStatus(FileResult r)=>r.Message.Contains("已取消")?"取消":r.Skipped?"跳过":r.Success?"成功":"失败";
    private static string ActionName(FileAction action)=>action switch{FileAction.Copy=>"复制",FileAction.Move=>"移动",FileAction.Rename=>"重命名",FileAction.Recycle=>"回收站删除",_=>"新建文件夹"};
    private void Projects_Click(object sender,RoutedEventArgs e){if(library==null)return;RecordQuickAccess("projects", "", "项目中心");ClearSearchInput();view="projects";LoadProjects(true);}
    private void LoadProjects(bool resetFilters=false)
    {
        FlushMetadata();if(library==null)return;loadCancel?.Cancel();++loadGeneration;loading=false;SetPanels(true);PageTitle.Text="项目中心";PageSubtitle.Text="添加已有项目文件夹，集中查看档案和常用分类资料。";Breadcrumb.Text=library.RootPath;
        var projects=store.GetProjects(library.Id);if(resetFilters||YearFilter.Items.Count==0)
        {
            initializing=true;YearFilter.ItemsSource=new[]{"全部年份"}.Concat(projects.Where(x=>x.Year.HasValue).Select(x=>x.Year.ToString()!).Distinct().OrderDescending()).Concat(projects.Any(x=>!x.Year.HasValue)?new[]{"待确认"}:Array.Empty<string>()).ToList();TypeFilter.ItemsSource=new[]{"全部业务","管线探测","联合测绘","基坑沉降"}.Concat(projects.SelectMany(x=>SplitTypes(x.Types))).Distinct().ToList();StatusFilter.ItemsSource=new[]{"全部状态","未设置","进行中","暂停","已完成","已归档"};YearFilter.SelectedIndex=0;TypeFilter.SelectedIndex=0;StatusFilter.SelectedIndex=0;initializing=false;
        }
        var term=SearchBox.Text.Trim();ProjectGrid.ItemsSource=projects.Where(x=>(YearFilter.SelectedIndex<=0||(YearFilter.SelectedItem?.ToString()=="待确认"?!x.Year.HasValue:x.Year.ToString()==YearFilter.SelectedItem?.ToString()))&&(TypeFilter.SelectedIndex<=0||SplitTypes(x.Types).Contains(TypeFilter.SelectedItem?.ToString()??""))&&(StatusFilter.SelectedIndex<=0||x.Status==StatusFilter.SelectedItem?.ToString())&&(term.Length==0||$"{x.DisplayName} {x.RelativePath} {x.Customer} {x.Region} {x.Tags} {x.Notes} {x.Types}".Contains(term,StringComparison.CurrentCultureIgnoreCase))).ToList();SetStatus($"项目库共 {projects.Count} 个项目。");
        ProjectsEmpty.Visibility=ProjectGrid.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
        ProjectsEmptyTitle.Text=projects.Count==0?"把常用项目加进来":"没有符合筛选条件的项目";
        ProjectsEmptyHint.Text=projects.Count==0?"选一个已有项目文件夹，即可管理档案和分类资料。":"清除搜索或筛选，再查看全部项目。";
        ProjectCount.Text=$"显示 {ProjectGrid.Items.Count} / {projects.Count} 个项目 · 双击打开 · Ctrl / Shift 多选 · 右键更多操作";
        UpdateActionButtons();UpdateWorkspace();RememberTab();RememberNavigation();
    }
    private static IEnumerable<string> SplitTypes(string value)=>value.Split([',','，',';','；'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
    private void Filter_Changed(object sender,SelectionChangedEventArgs e){if(!initializing&&view=="projects")LoadProjects();}
    private async void Discover_Click(object sender,RoutedEventArgs e)
    {
        if(discovering||taskCancel!=null){SetStatus("请等待当前任务完成后再识别项目。");return;}
        if(!EnsureOnline())return;if(string.IsNullOrWhiteSpace(library!.TechnicalRelativePath)){SetStatus("请先在设置中指定技术工作目录。");return;}
        discovering=true;
        try
        {
            var active=library;var candidates=await Task.Run(()=>index.DiscoverProjects(active));if(!IsActiveLibrary(active))return;var existing=store.GetProjects(active.Id).Select(x=>x.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);var available=candidates.Where(x=>!existing.Contains(x.RelativePath)).ToList();
            if(available.Count==0){SetStatus("没有新的项目候选。可在目录中手动将文件夹设为项目。");return;}
            var dialog=new ProjectDiscoveryWindow(this,available);
            if(dialog.ShowDialog()!=true||!IsActiveLibrary(active))return;
            existing=store.GetProjects(active.Id).Select(x=>x.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var imported=0;
            foreach(var c in dialog.ConfirmedProjects)
            {
                if(!existing.Add(c.RelativePath))continue;
                SaveNewProject(new(Guid.NewGuid().ToString("N"),active.Id,c.RelativePath,c.DisplayName,c.Year,c.Month,Types:c.SuggestedTypes,IsFile:c.IsFile));imported++;
            }
            ClearSearchInput();view="projects";offset=0;LoadProjects(true);SetStatus($"已纳入 {imported} 个选中项目；原目录和文件保持不变。");
        }catch(Exception ex){ShowError(ex);}finally{discovering=false;}
    }
    private async void EnterProject_Click(object sender,RoutedEventArgs e)=>await EnterProject();
    private async void Project_DoubleClick(object sender,MouseButtonEventArgs e)
    {if(e.ChangedButton!=MouseButton.Left||Ancestor<DataGridRow>(e.OriginalSource as DependencyObject)?.Item is not ProjectInfo project||!EnsureOnline()||project.LibraryId!=library!.Id)return;e.Handled=true;if(Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)){ShowWindowsPropertiesForPath(PathRules.Resolve(library.RootPath,project.RelativePath));return;}if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control)&&!project.IsFile){NewTab(project.RelativePath);return;}await EnterProject();}
    private void Project_SelectionChanged(object sender,SelectionChangedEventArgs e)=>UpdateActionButtons();
    private void RemoveProjects_Click(object sender, RoutedEventArgs e)
    {
        if (library == null || view != "projects") return;
        if (taskCancel != null || discovering) { SetStatus("请等待当前任务完成后再移除项目。"); return; }
        var active = library;
        var projects = ProjectGrid.SelectedItems.OfType<ProjectInfo>().ToList();
        if (projects.Count == 0) { SetStatus("请先选中要移除的项目，可按 Ctrl / Shift 多选。"); return; }
        if (projects.Any(project => project.LibraryId != active.Id)) { SetStatus("请重新选择当前资料库中的项目。"); return; }
        try
        {
            var dialog = new ProjectRemovalWindow(this, store, active, projects);
            if (dialog.ShowDialog() != true) { SetStatus("已取消移除，项目档案已保留。"); return; }
            if (!IsActiveLibrary(active) || view != "projects" || taskCancel != null || discovering)
            { SetStatus("资料库或任务状态已变化，请重新选择项目。"); return; }
            var removed = store.RemoveProjects(active.Id, projects.Select(project => project.Id).ToArray());
            LoadProjects(true);
            SetStatus($"已移除 {removed} 个项目；原文件、文件夹、收藏、标签与备注已保留。");
        }
        catch (Exception error) { ShowError(error); }
    }
    private async Task EnterProject(){if(!EnsureOnline())return;if(ProjectGrid.SelectedItems.Count!=1){SetStatus("请选中一个项目后打开。");return;}if(ProjectGrid.SelectedItem is ProjectInfo project&&project.LibraryId==library!.Id){RecordQuickAccess("project",project.RelativePath,project.DisplayName,project.Id);var full=PathRules.Resolve(library.RootPath,project.RelativePath);if(File.Exists(full)){OpenExternal(full);return;}ClearSearchInput();relative=project.RelativePath;view="files";offset=0;await LoadFiles();}}
    private void EditProjects_Click(object sender,RoutedEventArgs e)
    {
        var projects=ProjectGrid.SelectedItems.Cast<ProjectInfo>().ToList();if(projects.Count==0)return;
        var single=projects.Count==1;var first=projects[0];var dialog=new FormDialog(this,single?"编辑项目档案":"批量修改项目",single?"业务类型用逗号分隔，可输入新的类型。修改关联位置仅更新本项目档案；不移动文件、不迁移原文件的收藏备注，也不改变已有资料链接。":"空白字段保留原值；状态选择“保持不变”时不修改。");
        if(single)dialog.Text("name","项目显示名称",first.DisplayName).Text("path","关联目录（相对路径；更改此项不会移动文件）",first.RelativePath).Text("year","归档年份",first.Year?.ToString()??"").Text("month","归档月份",first.Month?.ToString()??"");
        dialog.Text("types","业务类型（逗号分隔，可多选）",single?first.Types:"").Choice("status","项目状态",single?new[]{"未设置","进行中","暂停","已完成","已归档"}:new[]{"保持不变","未设置","进行中","暂停","已完成","已归档"},single?first.Status:"保持不变").Text("customer","客户",single?first.Customer:"").Text("region","地区",single?first.Region:"").Text("tags","标签",single?first.Tags:"");if(single)dialog.Text("notes","备注",first.Notes,true);
        if(dialog.ShowDialog()!=true)return;
        int? year=first.Year,month=first.Month;
        if(single){if(dialog.Value("name").Length==0){SetStatus("项目显示名称不能为空。");return;}if(dialog.Value("year").Length==0)year=null;else if(int.TryParse(dialog.Value("year"),out var y)&&y>=1900&&y<=2200)year=y;else{SetStatus("请输入有效年份。");return;}if(dialog.Value("month").Length==0)month=null;else if(int.TryParse(dialog.Value("month"),out var m)&&m>=1&&m<=12)month=m;else{SetStatus("月份应为1至12。");return;}}
        if(single&&!dialog.Value("path").Equals(first.RelativePath,StringComparison.OrdinalIgnoreCase))
        {
            try{var next=PathRules.NormalizeRelative(dialog.Value("path"));var full=PathRules.Resolve(library!.RootPath,next);if(next.Length==0||!Directory.Exists(full)&&!File.Exists(full))throw new ArgumentException("请选择实际存在的项目文件或目录。");if(store.GetProjects(library.Id).Any(p=>p.Id!=first.Id&&p.RelativePath.Equals(next,StringComparison.OrdinalIgnoreCase)))throw new ArgumentException("该位置已经关联到另一个项目，请选择其他文件或文件夹。");projects[0]=first with{RelativePath=next,Missing=false,IsFile=File.Exists(full)};}catch(Exception ex){ShowError(ex);return;}
        }
        try
        {
            foreach(var project in projects)
            {string Field(string key,string previous)=>single||dialog.Value(key).Length>0?dialog.Value(key):previous;store.SaveProject(project with{DisplayName=single?dialog.Value("name"):project.DisplayName,Year=single?year:project.Year,Month=single?month:project.Month,Types=Field("types",project.Types),Status=dialog.Value("status")=="保持不变"?project.Status:dialog.Value("status"),Customer=Field("customer",project.Customer),Region=Field("region",project.Region),Tags=Field("tags",project.Tags),Notes=single?dialog.Value("notes"):project.Notes});}LoadProjects(true);
        }catch(Exception ex){ShowError(ex);}
    }
    private void RegisterProject_Click(object sender,RoutedEventArgs e)
    {if(!EnsureOnline()||ActiveSelectedFile() is not FileEntry file)return;var existing=store.GetProjects(library!.Id).FirstOrDefault(x=>x.RelativePath.Equals(file.RelativePath,StringComparison.OrdinalIgnoreCase));if(existing!=null){SetStatus("选中资料已在项目库中。");return;}var d=new FormDialog(this,"建立项目档案").Text("name","项目显示名称",file.IsDirectory?file.Name:Path.GetFileNameWithoutExtension(file.Name)).Text("types","业务类型（逗号分隔）");if(d.ShowDialog()==true){if(d.Value("name").Length==0){SetStatus("项目显示名称不能为空。");return;}SaveNewProject(new(Guid.NewGuid().ToString("N"),library.Id,file.RelativePath,d.Value("name"),Types:d.Value("types"),IsFile:!file.IsDirectory));SetStatus("项目档案已建立，可在项目中心补充信息。");}}
    private ProjectInfo? CurrentProject()=>library==null?null:store.GetProjects(library.Id).Where(x=>PathRules.IsUnder(relative,x.RelativePath)).OrderByDescending(x=>x.RelativePath.Length).FirstOrDefault();
    private void Categories_Click(object sender,RoutedEventArgs e)
    {try{if(view=="projects"&&ProjectGrid.SelectedItems.Count!=1){SetStatus("请先选择一个项目。");return;}var project=ResolveActionProject(false);if(project==null){SetStatus("请先在项目中心添加已有项目，或右键文件夹选择“设为项目”。");return;}ShowProjectCategories(project);}catch(Exception ex){ShowError(ex);}}
    private void AddLink_Click(object sender,RoutedEventArgs e)
    {
        if(library==null)return;var files=SelectedFiles();if(files.Count==0)return;var projects=store.GetProjects(library.Id).Where(x=>files.All(f=>PathRules.IsUnder(f.RelativePath,x.RelativePath))).ToList();if(projects.Count==0){SetStatus("选中资料需要位于已登记项目内。");return;}
        var project=projects.OrderByDescending(x=>x.RelativePath.Length).First();var categories=store.GetCategories(project.Id);if(categories.Count==0){SetStatus("请先在项目资料分类中添加分类。");return;}
        var dialog=new FormDialog(this,"添加到资料分类",$"项目：{project.DisplayName}；已选择 {files.Count} 项。\n选择下面的分类，为这些资料建立常用入口，文件会保留在原位置。").Choice("category","添加到哪个分类",categories.Select(x=>x.Name));if(dialog.ShowDialog()==true){var category=categories.First(x=>x.Name==dialog.Value("category"));foreach(var file in files)store.AddLink(category.Id,file.RelativePath);SetStatus($"已添加到“{category.Name}”分类，原资料位置保持不变。");}
    }
    private async void Settings_Click(object sender,RoutedEventArgs e)
    {
        try
        {
            var previous=library;
            var settings=new SettingsWindow(this,store,library,App.DataDirectory,updated=>{library=updated;},updated=>{preferences=updated;ApplyUserPreferences();},()=>taskCancel!=null);
            settings.ShowDialog();var libraries=store.ListLibraries();var selected=libraries.FirstOrDefault(x=>x.Id==library?.Id)??libraries.FirstOrDefault();
            initializing=true;try{LibrarySelector.ItemsSource=libraries;LibrarySelector.SelectedItem=selected;}finally{initializing=false;}
            if(selected?.Id!=previous?.Id||selected?.RootPath!=previous?.RootPath)await SwitchLibrary();
            else{library=selected;RefreshView_Click(this,e);}
        }catch(Exception ex){ShowError(ex);}
    }
}

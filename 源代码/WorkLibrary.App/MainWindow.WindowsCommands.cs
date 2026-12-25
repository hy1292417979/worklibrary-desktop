using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using WorkLibrary.Core;

namespace WorkLibrary.App;

public partial class MainWindow
{
    private const string PreferredDropEffect = "Preferred DropEffect";

    private void InitializeWindowsCommands()
    {
        FileGrid.AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler(File_PreviewMouseUp), true);
        BrowseTabs.AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler(TabHeader_PreviewMouseUp), true);
        AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler(NavigationMouseButton_Up), true);
    }

    private async Task OpenSelectionAsync()
    {
        if (loading || !EnsureOnline()) return;
        if (view == "projects") { await EnterProject(); return; }
        var selected = SelectedFiles();
        if (selected.Count == 0) return;
        if (selected.Count > 1)
        {
            SetStatus("请选中一个文件或文件夹后打开；多个文件的系统操作可使用“更多 Windows 操作”。");
            return;
        }
        var file = selected[0];
        if (file.IsDirectory)
        {
            await NavigateToFolder(file.RelativePath);
        }
        else OpenExternal(PathRules.Resolve(library!.RootPath, file.RelativePath));
    }

    private void SelectAllFiles()
    {
        if (loading) return;
        if (view == "projects") ProjectGrid.SelectAll(); else FileGrid.SelectAll();
    }

    private void CopySelection(bool cut)
    {
        if (loading || !EnsureOnline()) return;
        if (taskCancel != null) { SetStatus("请等待当前任务完成后再复制或剪切。"); return; }
        var selected = SelectedFiles();
        if (selected.Count == 0) { SetStatus("请先选择要复制或剪切的文件。"); return; }
        try
        {
            var paths = new StringCollection();
            foreach (var entry in selected)
            {
                var full = PathRules.Resolve(library!.RootPath, entry.RelativePath);
                if (!File.Exists(full) && !Directory.Exists(full)) throw new FileNotFoundException("资料已不存在，请刷新后重新选择。", full);
                paths.Add(full);
            }
            var data = new DataObject();
            data.SetFileDropList(paths);
            data.SetData(PreferredDropEffect, new MemoryStream(BitConverter.GetBytes(cut ? 2u : 1u)));
            Clipboard.SetDataObject(data, true);
            SetStatus($"已{(cut ? "剪切" : "复制")} {selected.Count} 项。进入目标文件夹后按 Ctrl+V；{(cut ? "粘贴确认前不会移动原资料" : "遇到同名文件会保留两份")}。");
        }
        catch (Exception error) { ShowError(error); }
    }

    private async Task PasteFilesAsync()
    {
        if (loading || !EnsureOnline()) return;
        if (taskCancel != null) { SetStatus("请等待当前任务完成后再粘贴。"); return; }
        if (view != "files") { SetStatus("请先进入目标文件夹，再粘贴文件。"); return; }
        try
        {
            var data = Clipboard.GetDataObject();
            if (data?.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0)
            { SetStatus("剪贴板中没有文件。请先用 Ctrl+C 或 Ctrl+X 选择资料。"); return; }
            var cut = IsMoveEffect(data.GetData(PreferredDropEffect));
            var sequence = WindowsCommandsNative.GetClipboardSequenceNumber();
            var root = library!.RootPath;
            var requests = ClipboardTransfer.BuildRequests(root, relative, paths, cut);
            var results = await RunOperations(requests, ConflictPolicy.KeepBoth);
            // Keep failed/cancelled items available for retry. A missing path alone never proves a move succeeded.
            if (cut && results != null && sequence == WindowsCommandsNative.GetClipboardSequenceNumber())
            {
                var moved = results.Where(result => result.Success && !result.Skipped && result.Request.Action == FileAction.Move)
                    .Select(result => PathRules.Resolve(root, result.Request.SourceRelativePath))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (moved.Count > 0)
                {
                    var remaining = paths.Where(path => !moved.Contains(Path.GetFullPath(path))).ToArray();
                    if (remaining.Length == 0) Clipboard.Clear();
                    else
                    {
                        var files = new StringCollection(); files.AddRange(remaining);
                        var retry = new DataObject(); retry.SetFileDropList(files);
                        retry.SetData(PreferredDropEffect, new MemoryStream(BitConverter.GetBytes(2u)));
                        Clipboard.SetDataObject(retry, true);
                        SetStatus($"已完成部分移动；剪贴板保留 {remaining.Length} 项，可再次粘贴重试。");
                    }
                }
            }
        }
        catch (Exception error) { ShowError(error); }
    }

    private static bool IsMoveEffect(object? value)
    {
        if (value is byte[] bytes && bytes.Length >= 4) return (BitConverter.ToUInt32(bytes, 0) & 2) != 0;
        if (value is Stream stream)
        {
            var position = stream.CanSeek ? stream.Position : 0;
            try
            {
                if (stream.CanSeek) stream.Position = 0;
                Span<byte> bytesRead = stackalloc byte[4];
                return stream.Read(bytesRead) == 4 && (BitConverter.ToUInt32(bytesRead) & 2) != 0;
            }
            finally { if (stream.CanSeek) stream.Position = position; }
        }
        return false;
    }

    private void ShowWindowsProperties()
    {
        if (!EnsureOnline()) return;
        if (view == "projects")
        {
            if (ProjectGrid.SelectedItems.Count != 1) { SetStatus("请只选中一个项目查看文件属性。"); return; }
            if (ActiveSelectedProject() is { } project) ShowWindowsPropertiesForPath(PathRules.Resolve(library!.RootPath, project.RelativePath));
            return;
        }
        var files = SelectedFiles();
        if (files.Count != 1) { SetStatus("请选中一项查看属性；批量属性可使用“更多 Windows 操作”。"); return; }
        ShowWindowsPropertiesForPath(PathRules.Resolve(library!.RootPath, files[0].RelativePath));
    }

    private void ShowWindowsPropertiesForPath(string path)
    {
        try
        {
            var info = new WindowsCommandsNative.ShellExecuteInfo
            {
                Size = Marshal.SizeOf<WindowsCommandsNative.ShellExecuteInfo>(), Mask = 0x0000000C,
                Owner = new WindowInteropHelper(this).Handle, Verb = "properties", File = path, Show = 1
            };
            if (!WindowsCommandsNative.ShellExecuteEx(ref info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch (Exception error) { ShowError(error); }
    }

    private bool TryHandleModifiedFileDoubleClick(FileEntry file, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return false;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            e.Handled = true; ShowWindowsPropertiesForPath(PathRules.Resolve(library!.RootPath, file.RelativePath)); return true;
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && file.IsDirectory)
        { e.Handled = true; NewTab(file.RelativePath); return true; }
        return false;
    }

    private void File_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || loading || library == null) return;
        if (Ancestor<DataGridRow>(e.OriginalSource as DependencyObject)?.Item is not FileEntry { IsDirectory: true } file || file.LibraryId != library.Id) return;
        e.Handled = true; NewTab(file.RelativePath);
    }

    private void TabHeader_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        var origin = e.OriginalSource as DependencyObject;
        var tab = Ancestor<TabItem>(origin);
        // A TabPanel contains headers only; never close a tab on a middle click in its content.
        if (tab == null || Ancestor<System.Windows.Controls.Primitives.TabPanel>(origin) == null
            || Ancestor<TabControl>(tab) != BrowseTabs || !BrowseTabs.Items.Contains(tab)) return;
        e.Handled = true; CloseTab(tab);
    }

    private void NavigationMouseButton_Up(object sender, MouseButtonEventArgs e)
    {
        if (library == null) return;
        if (e.ChangedButton == MouseButton.XButton1) { e.Handled = true; Back_Click(this, e); }
        else if (e.ChangedButton == MouseButton.XButton2) { e.Handled = true; Forward_Click(this, e); }
    }

    private bool ClipboardHasFiles()
    {
        try { return Clipboard.ContainsFileDropList(); } catch { return false; }
    }

    private void ShowFileCommands(bool background, FrameworkElement? placementTarget = null)
    {
        if (library == null || view is "projects" or "category") return;
        var active = library;
        var currentFolder = relative;
        var selected = background ? new List<FileEntry>() : SelectedFiles();
        var mutable = !loading && taskCancel == null && Directory.Exists(active.RootPath);
        var menu = new ContextMenu();
        string Gesture(string key) => preferences.Hotkeys.GetValueOrDefault(key, "");
        void Add(string title, Func<Task> action, bool enabled = true, string shortcut = "")
        {
            var item = new MenuItem { Header = title, IsEnabled = enabled, InputGestureText = shortcut };
            item.Click += async (_, _) =>
            {
                if (!IsActiveLibrary(active)) { SetStatus("资料库已切换，请重新打开菜单。"); return; }
                try { await action(); } catch (Exception error) { ShowError(error); }
            };
            menu.Items.Add(item);
        }
        Task Do(Action action) { action(); return Task.CompletedTask; }
        if (selected.Count > 0)
        {
            Add("打开", OpenSelectionAsync, !loading && selected.Count == 1, "Enter");
            if (selected.Count == 1 && selected[0].IsDirectory)
                Add("在新标签页打开", () => Do(() => NewTab(selected[0].RelativePath)));
            Add("打开所在目录", () => Do(() => OpenSource(selected[0])), !loading);
            menu.Items.Add(new Separator());
            Add("剪切", () => Do(() => CopySelection(true)), mutable, Gesture("Cut"));
            Add("复制", () => Do(() => CopySelection(false)), mutable, Gesture("Copy"));
            Add("粘贴到当前文件夹", PasteFilesAsync, mutable && view == "files" && ClipboardHasFiles(), Gesture("Paste"));
            Add("复制完整路径", () => Do(() => Clipboard.SetText(string.Join(Environment.NewLine, selected.Select(file => PathRules.Resolve(active.RootPath, file.RelativePath))))));
            Add("加入快速入口", () => Do(() => { var file = selected[0]; RecordQuickAccess("folder", file.IsDirectory ? file.RelativePath : Path.GetDirectoryName(file.RelativePath) ?? "", file.IsDirectory ? file.Name : Path.GetDirectoryName(file.RelativePath) ?? active.Name); }), !loading && selected.Count == 1);
            Add("复制 / 移动到…", () => Do(() => Transfer_Click(this,new RoutedEventArgs())), mutable);
            Add("重命名", () => RenameFilesAsync(selected), mutable, Gesture("Rename"));
            Add("删除到回收站", () => RunOperations(selected.Select(file => new FileRequest(FileAction.Recycle, file.RelativePath)).ToList(), ConflictPolicy.Skip), mutable, Gesture("Delete"));
            menu.Items.Add(new Separator());
            var allFavorite = selected.All(file => store.GetMetadata(active.Id, file.RelativePath).Favorite);
            Add(allFavorite ? "取消收藏" : "加入收藏", async () =>
            {
                FlushMetadata();
                foreach (var file in selected) { var meta=store.GetMetadata(active.Id,file.RelativePath);store.SaveMetadata(meta with { Favorite = !allFavorite }); }
                if (view=="favorites") await LoadFiles(); else File_SelectionChanged(this,new SelectionChangedEventArgs(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent,Array.Empty<object>(),Array.Empty<object>()));
                SetStatus(allFavorite?"已取消收藏。":"已加入收藏，可从左侧快速打开。");
            }, !loading);
            Add("添加到资料分类…", () => Do(() => AddLink_Click(this, new RoutedEventArgs())), mutable);
            Add("设为项目…", () => Do(() => RegisterProject_Click(this,new RoutedEventArgs())), mutable && selected.Count==1);
            Add("查看项目分类", () => Do(() => Categories_Click(this,new RoutedEventArgs())), mutable && selected.Count==1);
            if(selected.Count==1&&selected[0].IsDirectory)Add("按模板创建子文件夹…",()=>Do(()=>ProjectFolders_Click(this,new RoutedEventArgs())),mutable);
            Add("属性", () => Do(ShowWindowsProperties), !loading && selected.Count == 1, Gesture("Properties"));
            Add("更多 Windows 操作…", () => Do(ShowNativeFileMenu), mutable);
        }
        else
        {
            Add("新建文件夹", () => Do(() => NewFolder_Click(this, new RoutedEventArgs())), mutable && view == "files", Gesture("NewFolder"));
            Add("按模板创建子文件夹…", async () =>
            {
                var template = new FolderTemplates(Path.Combine(App.DataDirectory, "folder-templates.json")).Load().FirstOrDefault();
                if (template == null) { SetStatus("请先在设置中添加目录模板。"); return; }
                await RunOperations(FolderTemplates.Build(currentFolder, template.Folders), ConflictPolicy.Skip);
            }, mutable && view == "files");
            Add("粘贴", PasteFilesAsync, mutable && view == "files" && ClipboardHasFiles(), Gesture("Paste"));
            Add("全选", () => Do(SelectAllFiles), !loading && visibleFiles.Count > 0, Gesture("SelectAll"));
            Add("刷新当前列表", async () => { if (view == "projects") LoadProjects(); else await LoadFiles(); }, !loading, Gesture("Refresh"));
            Add("在 Windows 中打开当前文件夹", () => Do(() => OpenExternal(PathRules.Resolve(active.RootPath, relative))));
            Add("当前文件夹属性", () => Do(() => ShowWindowsPropertiesForPath(PathRules.Resolve(active.RootPath, relative))));
            Add("加入快速入口", () => Do(() => RecordQuickAccess("folder", currentFolder, currentFolder.Length == 0 ? active.Name : Path.GetFileName(currentFolder))), view == "files");
        }
        FileGrid.ContextMenu = menu;
        menu.PlacementTarget = placementTarget ?? FileGrid;
        if (placementTarget != null) menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private static class WindowsCommandsNative
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct ShellExecuteInfo
        {
            internal int Size; internal uint Mask; internal IntPtr Owner;
            [MarshalAs(UnmanagedType.LPWStr)] internal string? Verb;
            [MarshalAs(UnmanagedType.LPWStr)] internal string? File;
            [MarshalAs(UnmanagedType.LPWStr)] internal string? Parameters;
            [MarshalAs(UnmanagedType.LPWStr)] internal string? Directory;
            internal int Show; internal IntPtr Instance; internal IntPtr IdList;
            [MarshalAs(UnmanagedType.LPWStr)] internal string? Class;
            internal IntPtr ClassKey; internal uint HotKey; internal IntPtr Icon; internal IntPtr Process;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ShellExecuteEx(ref ShellExecuteInfo info);
        [DllImport("user32.dll")] internal static extern uint GetClipboardSequenceNumber();
    }
}

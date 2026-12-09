using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using WorkLibrary.Core;

namespace WorkLibrary.App;

internal sealed class ProjectMaterialPickerWindow : Window
{
    private const int PageSize = 300;
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(96, 96, 96));
    private readonly LibraryInfo library;
    private readonly string categoryName;
    private readonly string boundary;
    private readonly string initialDirectory;
    private string currentDirectory;
    private int currentPage;
    private int loadVersion;
    private bool loading;
    private bool hasNextPage;
    private readonly ObservableCollection<MaterialPickerEntry> selected = [];
    private readonly Dictionary<string, MaterialPickerEntry> selectedByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly DataGrid entries = new() { AutoGenerateColumns = false, Background = Brushes.White, BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), IsReadOnly = true, CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow, HeadersVisibility = DataGridHeadersVisibility.Column };
    private readonly ListBox selectedList = new() { Background = Brushes.White, BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock directoryText = new() { TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock status = new() { Foreground = Muted, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock pageText = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
    private readonly TextBlock summary = new() { TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock emptyHint = new() { Text = "这个文件夹没有可选择的资料。", Foreground = Muted, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button up;
    private readonly Button home;
    private readonly Button enterDirectory;
    private readonly Button selectCurrentDirectory;
    private readonly Button previousPage;
    private readonly Button nextPage;
    private readonly Button confirm;
    private readonly Button removeSelected;
    private readonly Button clearSelected;
    public IReadOnlyList<string> SelectedPaths { get; private set; } = Array.Empty<string>();

    public ProjectMaterialPickerWindow(Window owner, LibraryInfo library, ProjectInfo project, string categoryName)
    {
        this.library = library; this.categoryName = categoryName;
        boundary = project.IsFile ? "" : project.RelativePath;
        initialDirectory = project.IsFile ? PathRules.Relative(library.RootPath, Path.GetDirectoryName(PathRules.Resolve(library.RootPath, project.RelativePath))!) : project.RelativePath;
        currentDirectory = initialDirectory;
        Owner = owner; Icon = owner.Icon; Title = "添加项目资料 · " + categoryName;
        Width = 1000; Height = 680; MinWidth = 900; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = new SolidColorBrush(Color.FromRgb(243, 243, 243));
        NameScope.SetNameScope(this, new NameScope());
        var layout = new DockPanel { Margin = new Thickness(16) };
        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        heading.Children.Add(new TextBlock { Text = "选择要添加到“" + categoryName + "”的资料", FontSize = 19, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = categoryName });
        heading.Children.Add(new TextBlock { Text = "勾选 = 选择资料；双击文件夹 = 进入查看。可跨目录和分页选择，最后确认添加。", TextWrapping = TextWrapping.Wrap, Foreground = Muted, Margin = new Thickness(0, 5, 0, 0) });
        heading.Children.Add(new TextBlock { Text = project.IsFile ? "文件项目可选择同一资料库中的资料。原资料留在原位置。" : "这里只浏览当前项目内已有的资料。原资料留在原位置。", Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        DockPanel.SetDock(heading, Dock.Top); layout.Children.Add(heading);
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = Named(new Button { Content = "取消", IsCancel = true, MinWidth = 85, Margin = new Thickness(0, 0, 8, 0), MinHeight = 36 }, "CancelMaterialsButton");
        confirm = Command("添加到分类", "ConfirmMaterialsButton", ConfirmSelection);
        confirm.MinHeight = 36; confirm.MinWidth = 130; confirm.Margin = new Thickness(0); confirm.Background = new SolidColorBrush(Color.FromRgb(0, 120, 212)); confirm.Foreground = Brushes.White;
        buttons.Children.Add(cancel); buttons.Children.Add(confirm); DockPanel.SetDock(buttons, Dock.Right); footer.Children.Add(buttons);
        Named(status, "MaterialStatus"); status.Margin = new Thickness(0, 0, 12, 0); status.VerticalAlignment = VerticalAlignment.Center; footer.Children.Add(status);
        DockPanel.SetDock(footer, Dock.Bottom); layout.Children.Add(footer);
        var navigation = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        Named(directoryText, "MaterialDirectory"); directoryText.Margin = new Thickness(0, 0, 0, 8); navigation.Children.Add(directoryText);
        var navigationButtons = new WrapPanel();
        up = AsyncCommand("返回上级", "MaterialUpButton", () => NavigateDirectory(ParentOf(currentDirectory)));
        home = AsyncCommand(project.IsFile ? "回到起始目录" : "回到项目", "MaterialHomeButton", () => NavigateDirectory(initialDirectory));
        enterDirectory = AsyncCommand("进入选中文件夹", "EnterMaterialDirectoryButton", async () => { if (entries.SelectedItem is MaterialPickerEntry { IsDirectory: true } entry) await NavigateDirectory(entry.RelativePath); });
        selectCurrentDirectory = Command("勾选当前文件夹", "SelectCurrentMaterialDirectoryButton", SelectCurrentDirectory);
        foreach (var button in new[] { up, home, enterDirectory, selectCurrentDirectory }) navigationButtons.Children.Add(button);
        navigation.Children.Add(navigationButtons); DockPanel.SetDock(navigation, Dock.Top); layout.Children.Add(navigation);
        var split = new Grid(); split.ColumnDefinitions.Add(new ColumnDefinition()); split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) }); split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });
        var browse = new DockPanel();
        var paging = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 9, 0, 0) };
        previousPage = AsyncCommand("上一页", "PreviousMaterialPageButton", () => LoadPage(currentPage - 1)); nextPage = AsyncCommand("下一页", "NextMaterialPageButton", () => LoadPage(currentPage + 1));
        Named(pageText, "MaterialPageSummary"); paging.Children.Add(previousPage); paging.Children.Add(pageText); paging.Children.Add(nextPage); DockPanel.SetDock(paging, Dock.Bottom); browse.Children.Add(paging);
        Named(entries, "MaterialEntries"); entries.Columns.Add(SelectionColumn());
        entries.Columns.Add(TextColumn("资料名称", nameof(MaterialPickerEntry.Name), new DataGridLength(1, DataGridLengthUnitType.Star), nameof(MaterialPickerEntry.FullPath)));
        entries.Columns.Add(TextColumn("类型", nameof(MaterialPickerEntry.Kind), 75)); entries.Columns.Add(TextColumn("修改时间", nameof(MaterialPickerEntry.ModifiedText), 145));
        entries.SelectionChanged += (_, _) => UpdateActions();
        entries.MouseDoubleClick += async (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject origin || FromCheckBox(origin) || ItemsControl.ContainerFromElement(entries, origin) is not DataGridRow { Item: MaterialPickerEntry row }) return;
            e.Handled = true;
            if (row.IsDirectory) await RunAsync(() => NavigateDirectory(row.RelativePath)); else status.Text = "勾选文件前面的方框，再点击“添加到分类”。";
        };
        entries.PreviewKeyDown += async (_, e) =>
        {
            if (entries.SelectedItem is not MaterialPickerEntry row || loading) return;
            if (e.Key == Key.Enter) { e.Handled = true; if (row.IsDirectory) await RunAsync(() => NavigateDirectory(row.RelativePath)); }
            else if (e.Key == Key.Space && Keyboard.FocusedElement is not CheckBox) { e.Handled = true; ToggleEntrySelection(row); }
        };
        var browseSurface = new Grid(); browseSurface.Children.Add(entries); Named(emptyHint, "MaterialEmptyHint");
        var emptySurface = new Border { Margin = new Thickness(1, 34, 1, 1), Background = Brushes.White, Padding = new Thickness(22), IsHitTestVisible = false, Child = emptyHint };
        emptySurface.SetBinding(VisibilityProperty, new Binding(nameof(Visibility)) { Source = emptyHint }); browseSurface.Children.Add(emptySurface); browse.Children.Add(browseSurface); split.Children.Add(browse);
        var chosen = new DockPanel(); Named(summary, "MaterialSelectionSummary"); summary.Margin = new Thickness(0, 0, 0, 8); DockPanel.SetDock(summary, Dock.Top); chosen.Children.Add(summary);
        var chosenButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 9, 0, 0) };
        removeSelected = Command("取消选中", "RemoveSelectedMaterialButton", () => { if (selectedList.SelectedItem is MaterialPickerEntry row) SetSelected(row, false); });
        clearSelected = Command("全部取消", "ClearSelectedMaterialsButton", ClearSelection); chosenButtons.Children.Add(removeSelected); chosenButtons.Children.Add(clearSelected); DockPanel.SetDock(chosenButtons, Dock.Bottom); chosen.Children.Add(chosenButtons);
        Named(selectedList, "SelectedMaterials"); ScrollViewer.SetHorizontalScrollBarVisibility(selectedList, ScrollBarVisibility.Disabled); selectedList.ItemsSource = selected; selectedList.ItemTemplate = SelectionTemplate(); selectedList.SelectionChanged += (_, _) => UpdateActions(); chosen.Children.Add(selectedList);
        Grid.SetColumn(chosen, 2); split.Children.Add(chosen); layout.Children.Add(split); Content = layout;
        status.Text = "尚未勾选资料。添加只创建分类入口，不移动或复制文件。"; UpdateActions();
        Loaded += async (_, _) => await RunAsync(() => LoadPage(0)); Closed += (_, _) => loadVersion++;
    }

    private T Named<T>(T control, string name) where T : FrameworkElement { control.Name = name; RegisterName(name, control); return control; }
    private Button Command(string label, string name, Action action)
    {
        var button = Named(new Button { Content = label, MinHeight = 32, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 7, 4) }, name);
        button.Click += (_, _) => { try { action(); } catch (Exception error) { status.Text = "未完成：" + error.Message; } }; return button;
    }
    private Button AsyncCommand(string label, string name, Func<Task> action)
    {
        var button = Named(new Button { Content = label, MinHeight = 32, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 7, 4) }, name);
        button.Click += async (_, _) => await RunAsync(action); return button;
    }
    private async Task RunAsync(Func<Task> action) { try { await action(); } catch (Exception error) { status.Text = "未完成：" + error.Message; } }
    private async Task NavigateDirectory(string relative)
    {
        var full = PathRules.Resolve(library.RootPath, relative); relative = PathRules.Relative(library.RootPath, full);
        if (boundary.Length > 0 && !PathRules.IsUnder(relative, boundary)) throw new ArgumentException("只能浏览当前项目内的资料。");
        if (!Directory.Exists(full)) throw new IOException("文件夹不存在或暂时无法访问。"); currentDirectory = relative; await LoadPage(0);
    }
    private async Task LoadPage(int page)
    {
        if (page < 0) return; var version = ++loadVersion; loading = true; UpdateActions(); status.Text = "正在读取现有资料…";
        var relative = currentDirectory; directoryText.Text = "当前位置：" + (relative.Length == 0 ? "资料库根目录" : relative); directoryText.ToolTip = PathRules.Resolve(library.RootPath, relative);
        try
        {
            var fetched = await Task.Run(() => IndexService.ReadDirectory(library, relative, checked(page * PageSize), PageSize + 1)); if (version != loadVersion) return;
            hasNextPage = fetched.Count > PageSize; currentPage = page;
            var rows = fetched.Take(PageSize).Select(file => new MaterialPickerEntry(file, PathRules.Resolve(library.RootPath, file.RelativePath), OnEntrySelectionChanged)).ToList();
            foreach (var row in rows) row.SetSelectedSilently(selectedByPath.ContainsKey(row.RelativePath));
            entries.ItemsSource = rows; entries.SelectedItem = null;
            emptyHint.Text = "这个文件夹没有可选择的资料。\n可以返回上级，或勾选当前文件夹。"; emptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            pageText.Text = $"第 {page + 1} 页 · 本页 {rows.Count} 项";
            status.Text = selected.Count == 0 ? "勾选文件或文件夹后添加。双击文件夹只进入查看，不会自动选择。" : $"已勾选 {selected.Count} 项，可继续浏览其他目录或分页。";
        }
        catch (Exception error)
        {
            if (version != loadVersion) return; hasNextPage = false; currentPage = page; entries.ItemsSource = Array.Empty<MaterialPickerEntry>();
            emptyHint.Text = "无法读取这个文件夹。\n请核对资料是否在线、是否有访问权限。"; emptyHint.Visibility = Visibility.Visible; pageText.Text = "读取未完成";
            status.Text = "未完成：" + error.Message + (selected.Count > 0 ? " 已勾选的资料仍保留。" : "");
        }
        finally { if (version == loadVersion) { loading = false; UpdateActions(); } }
    }
    private void ToggleEntrySelection(MaterialPickerEntry entry) => entry.IsSelected = !entry.IsSelected;
    private void OnEntrySelectionChanged(MaterialPickerEntry entry) => SetSelected(entry, entry.IsSelected);
    private void SetSelected(MaterialPickerEntry entry, bool value)
    {
        if (value) { if (selectedByPath.TryAdd(entry.RelativePath, entry)) selected.Add(entry); }
        else if (selectedByPath.Remove(entry.RelativePath, out var previous)) selected.Remove(previous);
        if (entries.ItemsSource is IEnumerable<MaterialPickerEntry> rows) foreach (var row in rows.Where(row => row.RelativePath.Equals(entry.RelativePath, StringComparison.OrdinalIgnoreCase))) row.SetSelectedSilently(value);
        entry.SetSelectedSilently(value); UpdateActions();
        status.Text = selected.Count == 0 ? "尚未勾选资料。请在资料前面的方框中勾选。" : $"已勾选 {selected.Count} 项；确认右侧清单后，点击“添加到分类”。";
    }
    private void SelectCurrentDirectory()
    {
        if (currentDirectory.Length == 0) return; var full = PathRules.Resolve(library.RootPath, currentDirectory); if (!Directory.Exists(full)) throw new IOException("当前文件夹暂时不可用。");
        var entry = new MaterialPickerEntry(new FileEntry(library.Id, currentDirectory, Path.GetFileName(full), true, 0, DateTime.MinValue), full, OnEntrySelectionChanged); SetSelected(entry, true);
    }
    private void ClearSelection() { foreach (var row in selected.ToList()) SetSelected(row, false); }
    private void ConfirmSelection()
    {
        if (loading || selected.Count == 0) return; var paths = selected.Select(row => PathRules.Resolve(library.RootPath, row.RelativePath)).ToList();
        foreach (var path in paths)
        {
            var relative = PathRules.Relative(library.RootPath, path); if (boundary.Length > 0 && !PathRules.IsUnder(relative, boundary)) throw new ArgumentException("请选择当前项目内的资料。");
            if (!File.Exists(path) && !Directory.Exists(path)) throw new IOException("资料已不可用，请取消勾选后重选：" + relative);
        }
        SelectedPaths = paths; DialogResult = true;
    }
    private void UpdateActions()
    {
        up.IsEnabled = !loading && !currentDirectory.Equals(boundary, StringComparison.OrdinalIgnoreCase) && currentDirectory.Length > 0;
        home.IsEnabled = !loading && !currentDirectory.Equals(initialDirectory, StringComparison.OrdinalIgnoreCase);
        enterDirectory.IsEnabled = !loading && entries.SelectedItem is MaterialPickerEntry { IsDirectory: true };
        selectCurrentDirectory.IsEnabled = !loading && currentDirectory.Length > 0 && Directory.Exists(PathRules.Resolve(library.RootPath, currentDirectory));
        entries.IsEnabled = !loading; previousPage.IsEnabled = !loading && currentPage > 0; nextPage.IsEnabled = !loading && hasNextPage;
        confirm.IsEnabled = !loading && selected.Count > 0; removeSelected.IsEnabled = selectedList.SelectedItem != null; clearSelected.IsEnabled = selected.Count > 0;
        summary.Text = $"待添加到“{categoryName}”\n已勾选 {selected.Count} 项"; summary.ToolTip = categoryName; confirm.Content = selected.Count == 0 ? "添加到分类" : $"添加到分类（{selected.Count} 项）";
    }
    private static string ParentOf(string relative) { var parent = Path.GetDirectoryName(relative); return string.IsNullOrEmpty(parent) ? "" : parent; }
    private static bool FromCheckBox(DependencyObject origin)
    {
        for (var current = origin; current != null; current = current is Visual || current is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current)) { if (current is CheckBox) return true; if (current is DataGridRow) return false; }
        return false;
    }
    private static DataGridTemplateColumn SelectionColumn()
    {
        var template = new DataTemplate(); var check = new FrameworkElementFactory(typeof(CheckBox)); check.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center); check.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        check.SetValue(FrameworkElement.ToolTipProperty, "勾选后加入右侧待添加清单"); check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(MaterialPickerEntry.IsSelected)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        template.VisualTree = check; return new DataGridTemplateColumn { Header = "勾选", Width = 55, CellTemplate = template };
    }
    private static DataGridTextColumn TextColumn(string heading, string property, DataGridLength width, string? tooltip = null)
    {
        var style = new Style(typeof(TextBlock)); style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis)); style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center)); style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(tooltip ?? property)));
        return new DataGridTextColumn { Header = heading, Binding = new Binding(property), Width = width, ElementStyle = style };
    }
    private static DataTemplate SelectionTemplate()
    {
        var template = new DataTemplate(typeof(MaterialPickerEntry)); var panel = new FrameworkElementFactory(typeof(StackPanel)); panel.SetValue(FrameworkElement.MarginProperty, new Thickness(7, 6, 7, 6)); panel.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(MaterialPickerEntry.FullPath)));
        var name = new FrameworkElementFactory(typeof(TextBlock)); name.SetBinding(TextBlock.TextProperty, new Binding(nameof(MaterialPickerEntry.Name))); name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis); name.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold); panel.AppendChild(name);
        var path = new FrameworkElementFactory(typeof(TextBlock)); path.SetBinding(TextBlock.TextProperty, new Binding(nameof(MaterialPickerEntry.SelectionDescription))); path.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis); path.SetValue(TextBlock.FontSizeProperty, 12d); path.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 3, 0, 0)); panel.AppendChild(path); template.VisualTree = panel; return template;
    }
}

internal sealed class MaterialPickerEntry : INotifyPropertyChanged
{
    private bool selected;
    private readonly Action<MaterialPickerEntry> selectionChanged;
    private readonly FileEntry entry;
    public MaterialPickerEntry(FileEntry entry, string fullPath, Action<MaterialPickerEntry> selectionChanged) { this.entry = entry; FullPath = fullPath; this.selectionChanged = selectionChanged; }
    public string Name => entry.Name;
    public string RelativePath => entry.RelativePath;
    public string FullPath { get; }
    public bool IsDirectory => entry.IsDirectory;
    public string Kind => IsDirectory ? "文件夹" : "文件";
    public string ModifiedText => entry.ModifiedText;
    public string SelectionDescription => Kind + " · " + RelativePath;
    public bool IsSelected { get => selected; set { if (selected == value) return; selected = value; Changed(); selectionChanged(this); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    public void SetSelectedSilently(bool value) { if (selected == value) return; selected = value; Changed(nameof(IsSelected)); }
    private void Changed([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

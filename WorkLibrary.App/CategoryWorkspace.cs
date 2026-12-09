using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using WorkLibrary.Core;

namespace WorkLibrary.App;

internal sealed class CategoryWorkspace : UserControl
{
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(96, 96, 96));
    private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0, 120, 212));
    private readonly Window owner;
    private readonly WorkspaceStore store;
    private readonly LibraryInfo library;
    private readonly ProjectInfo project;
    private readonly Action<string> navigate;
    private readonly ListBox categories = new() { Background = Brushes.White, BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly DataGrid links = new() { Background = Brushes.White, BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Extended, SelectionUnit = DataGridSelectionUnit.FullRow, HeadersVisibility = DataGridHeadersVisibility.Column };
    private readonly TextBlock status = new() { Text = "分类保存资料的快捷入口，文件保留在原位置。", TextWrapping = TextWrapping.Wrap, Foreground = Muted, FontSize = 12 };
    private readonly TextBlock currentCategory = new() { FontSize = 18, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock emptyHint = new() { TextWrapping = TextWrapping.Wrap, Foreground = Muted, FontSize = 14, TextAlignment = TextAlignment.Center, MaxWidth = 470 };
    private readonly TextBlock materialCount = new() { Foreground = Muted, Margin = new Thickness(0, 12, 0, 7) };
    private readonly Button addMaterials;
    private readonly Button renameCategory;
    private readonly Button deleteCategory;
    private readonly Button removeLinks;
    private readonly Button openMaterial;
    private readonly Button revealMaterial;
    private readonly Button emptyAction;
    private readonly Button clearSearch;
    private readonly TextBox categorySearch = new() { Width = 205, ToolTip = "在当前分类中按名称或路径查找" };
    private List<CategoryLinkRow> allRows = [];
    private bool refreshing;

    public CategoryWorkspace(Window owner, WorkspaceStore store, LibraryInfo library, ProjectInfo project, Action<string> navigate)
    {
        this.owner = owner; this.store = store; this.library = library; this.project = project; this.navigate = navigate;
        Background = Brushes.White;
        NameScope.SetNameScope(this, new NameScope());
        var layout = new DockPanel();
        Named(status, "CategoryStatus"); status.Margin = new Thickness(0, 12, 0, 0);
        DockPanel.SetDock(status, Dock.Bottom); layout.Children.Add(status);
        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190), MinWidth = 150, MaxWidth = 280 });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        split.ColumnDefinitions.Add(new ColumnDefinition());
        var splitter = new GridSplitter { Width = 4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch, Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        Grid.SetColumn(splitter, 1); split.Children.Add(splitter);
        var left = new DockPanel();
        var leftHeader = new StackPanel();
        leftHeader.Children.Add(new TextBlock { Text = "资料分类", FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 9) });
        DockPanel.SetDock(leftHeader, Dock.Top); left.Children.Add(leftHeader);
        var categoryActions = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        categoryActions.Children.Add(Command("新增分类", "AddCategoryButton", AddCategory));
        var existingActions = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        existingActions.ColumnDefinitions.Add(new ColumnDefinition()); existingActions.ColumnDefinitions.Add(new ColumnDefinition());
        renameCategory = Command("重命名", "RenameCategoryButton", RenameCategory);
        deleteCategory = Command("删除分类", "DeleteCategoryButton", DeleteCategory);
        renameCategory.Margin = new Thickness(0, 0, 6, 0); deleteCategory.Margin = new Thickness(0);
        existingActions.Children.Add(renameCategory); Grid.SetColumn(deleteCategory, 1); existingActions.Children.Add(deleteCategory);
        categoryActions.Children.Add(existingActions); DockPanel.SetDock(categoryActions, Dock.Bottom); left.Children.Add(categoryActions);
        Named(categories, "CategoryList"); ScrollViewer.SetHorizontalScrollBarVisibility(categories, ScrollBarVisibility.Disabled); categories.ItemTemplate = CategoryTemplate();
        categories.SelectionChanged += (_, _) => { if (!refreshing) Run(() => { categorySearch.Clear(); RefreshLinks(); }); };
        left.Children.Add(categories); split.Children.Add(left);
        var right = new DockPanel();
        var rightHeader = new StackPanel();
        Named(currentCategory, "CurrentCategoryTitle"); currentCategory.Margin = new Thickness(0, 0, 0, 9); rightHeader.Children.Add(currentCategory);
        var materialActions = new WrapPanel();
        addMaterials = Command("＋ 添加已有资料", "AddProjectMaterialsButton", AddProjectMaterials);
        addMaterials.Background = Accent; addMaterials.Foreground = Brushes.White; addMaterials.BorderBrush = Accent;
        addMaterials.FontWeight = FontWeights.SemiBold; addMaterials.Padding = new Thickness(10, 5, 10, 5); addMaterials.MinHeight = 32;
        addMaterials.ToolTip = "浏览已有文件和文件夹，勾选后添加到当前分类。";
        openMaterial = Command("打开资料", "OpenCategoryMaterialButton", Open);
        revealMaterial = Command("打开所在文件夹", "RevealCategoryMaterialButton", Reveal);
        removeLinks = Command("从分类移除", "RemoveCategoryLinksButton", RemoveSelectedLinks);
        materialActions.Children.Add(addMaterials); materialActions.Children.Add(openMaterial); materialActions.Children.Add(revealMaterial); materialActions.Children.Add(removeLinks);
        rightHeader.Children.Add(materialActions);
        var searchRow = new DockPanel { Margin = new Thickness(0, 3, 0, 8) };
        clearSearch = Command("清除", "ClearCategorySearchButton", () => categorySearch.Clear());
        clearSearch.Margin = new Thickness(6, 0, 0, 0); DockPanel.SetDock(clearSearch, Dock.Right); searchRow.Children.Add(clearSearch);
        var searchSurface = new Grid(); Named(categorySearch, "CategorySearchBox"); searchSurface.Children.Add(categorySearch);
        var searchHint = new TextBlock { Text = "查找当前分类…", Foreground = Muted, IsHitTestVisible = false, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        searchSurface.Children.Add(searchHint);
        categorySearch.TextChanged += (_, _) => { searchHint.Visibility = categorySearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; if (!refreshing) ApplyFilter(); };
        categorySearch.KeyDown += (_, e) => { if (e.Key == Key.Escape) { categorySearch.Clear(); e.Handled = true; } };
        DockPanel.SetDock(searchSurface, Dock.Right); searchRow.Children.Add(searchSurface);
        materialCount.Margin = new Thickness(0, 0, 8, 0); materialCount.VerticalAlignment = VerticalAlignment.Center; materialCount.TextTrimming = TextTrimming.CharacterEllipsis;
        Named(materialCount, "CategoryMaterialCount"); searchRow.Children.Add(materialCount); rightHeader.Children.Add(searchRow);
        DockPanel.SetDock(rightHeader, Dock.Top); right.Children.Add(rightHeader);
        Named(links, "CategoryLinks");
        links.Columns.Add(TextColumn("资料名称", nameof(CategoryLinkRow.Name), new DataGridLength(1, DataGridLengthUnitType.Star), nameof(CategoryLinkRow.FullPath)));
        links.Columns.Add(TextColumn("类型", nameof(CategoryLinkRow.Kind), 75));
        links.Columns.Add(TextColumn("实际位置", nameof(CategoryLinkRow.RelativePath), new DataGridLength(1.3, DataGridLengthUnitType.Star), nameof(CategoryLinkRow.FullPath)));
        links.Columns.Add(TextColumn("状态", nameof(CategoryLinkRow.Availability), 65, nameof(CategoryLinkRow.AvailabilityDetail)));
        links.SelectionChanged += (_, _) => UpdateActions();
        links.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject origin || ItemsControl.ContainerFromElement(links, origin) is not DataGridRow { Item: CategoryLinkRow }) return;
            e.Handled = true; Run(Open);
        };
        links.PreviewKeyDown += (_, e) => { if (e.Key != Key.Enter || links.SelectedItems.Count != 1) return; e.Handled = true; Run(Open); };
        var materialSurface = new Grid(); materialSurface.Children.Add(links);
        var emptySurface = new Border { Background = Brushes.White, Margin = new Thickness(1, 34, 1, 1), Padding = new Thickness(20) };
        Named(emptyHint, "CategoryEmptyHint"); emptyHint.HorizontalAlignment = HorizontalAlignment.Center; emptyHint.VerticalAlignment = VerticalAlignment.Center;
        var emptyContent = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        emptyContent.Children.Add(emptyHint);
        emptyAction = Command("添加已有资料", "CategoryEmptyActionButton", () => { if (CurrentCategory == null) AddCategory(); else if (allRows.Count > 0) categorySearch.Clear(); else AddProjectMaterials(); });
        emptyAction.HorizontalAlignment = HorizontalAlignment.Center; emptyAction.Margin = new Thickness(0, 16, 0, 0);
        emptyContent.Children.Add(emptyAction); emptySurface.Child = emptyContent; emptySurface.SetBinding(VisibilityProperty, new Binding(nameof(Visibility)) { Source = emptyHint });
        materialSurface.Children.Add(emptySurface); right.Children.Add(materialSurface);
        Grid.SetColumn(right, 2); split.Children.Add(right); layout.Children.Add(split); Content = layout; Reload();
    }

    private T Named<T>(T control, string name) where T : FrameworkElement { control.Name = name; RegisterName(name, control); return control; }
    private Button Command(string label, string name, Action action)
    {
        var button = Named(new Button { Content = label, MinHeight = 32, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 7, 5) }, name);
        button.Click += (_, _) => Run(action); return button;
    }
    private void Run(Action action) { try { action(); } catch (Exception error) { status.Text = "未完成：" + error.Message; } }
    private CategoryInfo? CurrentCategory => (categories.SelectedItem as CategoryRow)?.Category;
    private void RequireCurrentProject()
    {
        if (!store.GetProjects(project.LibraryId).Any(item => item.Id == project.Id)) throw new ArgumentException("这个项目已从项目中心移除，请返回项目中心重新选择。");
    }
    private void RequireCategory(CategoryInfo category)
    {
        RequireCurrentProject();
        if (!store.GetCategories(project.Id).Any(item => item.Id == category.Id)) throw new ArgumentException("这个分类已删除，请重新选择分类。");
    }
    private void AddCategory()
    {
        RequireCurrentProject();
        var dialog = new FormDialog(owner, "新增资料分类", "分类是软件里的分组名称，例如“合同资料”或“测量数据”；不会创建磁盘文件夹。").Text("name", "分类名称");
        if (dialog.ShowDialog() != true) return;
        RequireCurrentProject(); var name = dialog.Value("name"); ValidateCategoryName(name);
        var added = store.AddCategory(project.Id, name); categorySearch.Clear(); Reload(added.Id); status.Text = $"已新增“{added.Name}”。点击“添加已有资料”开始添加。";
    }
    private void RenameCategory()
    {
        if (CurrentCategory is not { } category) return;
        RequireCategory(category);
        var dialog = new FormDialog(owner, "重命名资料分类", "修改分类名称，已有资料入口会保留。").Text("name", "新的分类名称", category.Name);
        if (dialog.ShowDialog() != true) return;
        RequireCategory(category); var name = dialog.Value("name"); ValidateCategoryName(name, category.Id);
        store.RenameCategory(category.Id, name); Reload(category.Id); status.Text = $"分类已改为“{name}”，已有资料入口已保留。";
    }
    private void DeleteCategory()
    {
        if (CurrentCategory is not { } category) return;
        RequireCategory(category);
        var count = store.GetLinks(category.Id).Count;
        if (!ConfirmSoftwareRemoval("删除资料分类", $"删除分类“{category.Name}”及其中 {count} 项资料入口？\n\n这只删除软件中的分类和入口，原文件、文件夹不会删除。", "删除分类", "DeleteCategory")) return;
        RequireCategory(category); store.RemoveCategory(category.Id); categorySearch.Clear(); Reload(); status.Text = $"已删除分类“{category.Name}”，磁盘资料保持原样。";
    }
    private void AddProjectMaterials()
    {
        if (CurrentCategory is not { } category) return;
        RequireCategory(category); var picker = new ProjectMaterialPickerWindow(owner, library, project, category.Name);
        if (picker.ShowDialog() == true) AddPathsToCategory(category, picker.SelectedPaths);
    }
    private void AddPathsToCategory(CategoryInfo category, IEnumerable<string> fullPaths)
    {
        RequireCategory(category);
        // Validate the full selection before saving any of its links.
        var paths = fullPaths.Select(path =>
        {
            var relative = PathRules.Relative(library.RootPath, path); var full = PathRules.Resolve(library.RootPath, relative);
            if (!project.IsFile && !PathRules.IsUnder(relative, project.RelativePath)) throw new ArgumentException("请选择当前项目内的文件或文件夹。");
            if (!File.Exists(full) && !Directory.Exists(full)) throw new IOException("资料已不可用，请重新选择：" + relative);
            return relative;
        }).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var existing = store.GetLinks(category.Id).Select(link => link.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths) store.AddLink(category.Id, path);
        var added = paths.Count(path => !existing.Contains(path)); categorySearch.Clear(); Reload(category.Id);
        status.Text = added == 0 ? $"所选资料已在“{category.Name}”中，没有重复添加。" : $"已向“{category.Name}”添加 {added} 项资料入口，原文件和文件夹留在原位置。";
    }
    private void RemoveSelectedLinks()
    {
        var selected = links.SelectedItems.Cast<CategoryLinkRow>().ToList();
        if (selected.Count == 0 || CurrentCategory is not { } category) return;
        RequireCategory(category);
        var names = string.Join("\n", selected.Take(4).Select(row => "• " + row.Name)); if (selected.Count > 4) names += $"\n等 {selected.Count} 项";
        if (!ConfirmSoftwareRemoval("从分类移除资料", $"从“{category.Name}”移除以下 {selected.Count} 项资料入口？\n\n{names}\n\n只移除当前分类中的入口，原文件、文件夹和其他分类的入口都保留。", "从分类移除", "RemoveLinks")) return;
        RequireCategory(category); foreach (var row in selected) store.RemoveLink(row.Link.Id);
        Reload(category.Id); status.Text = $"已从“{category.Name}”移除 {selected.Count} 项入口，磁盘资料保持原样。";
    }
    private bool ConfirmSoftwareRemoval(string title, string description, string confirmLabel, string command)
    {
        var dialog = new Window { Owner = owner, Icon = owner.Icon, Title = title, Width = 500, SizeToContent = SizeToContent.Height, MinHeight = 170, MaxHeight = Math.Max(300, owner.ActualHeight - 40), ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Background };
        NameScope.SetNameScope(dialog, new NameScope()); var layout = new DockPanel { Margin = new Thickness(20) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var cancel = new Button { Name = "Cancel" + command + "Button", Content = "取消", IsCancel = true, IsDefault = true, MinWidth = 85, Margin = new Thickness(0, 0, 8, 0) };
        var confirm = new Button { Name = "Confirm" + command + "Button", Content = confirmLabel, MinWidth = 100, Margin = new Thickness(0) };
        dialog.RegisterName(cancel.Name, cancel); dialog.RegisterName(confirm.Name, confirm); confirm.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(cancel); buttons.Children.Add(confirm); DockPanel.SetDock(buttons, Dock.Bottom); layout.Children.Add(buttons);
        layout.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap } });
        dialog.Content = layout; return dialog.ShowDialog() == true;
    }
    private void ValidateCategoryName(string name, string? exceptId = null)
    {
        name = name.Trim(); if (name.Length == 0) throw new ArgumentException("请填写分类名称。");
        if (store.GetCategories(project.Id).Any(category => category.Id != exceptId && category.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase))) throw new ArgumentException("这个分类名称已经存在，请填写其他名称。");
    }
    public void Refresh() => Run(() => Reload());
    private void Reload(string? selectedId = null)
    {
        selectedId ??= CurrentCategory?.Id;
        refreshing = true;
        try
        {
            var available = store.GetCategories(project.Id).Select(category => new CategoryRow(category, store.GetLinks(category.Id).Count)).ToList();
            categories.ItemsSource = available; categories.SelectedItem = available.FirstOrDefault(row => row.Category.Id == selectedId) ?? available.FirstOrDefault();
        }
        finally { refreshing = false; }
        RefreshLinks();
    }
    private void RefreshLinks()
    {
        var category = CurrentCategory;
        allRows = category == null ? [] : store.GetLinks(category.Id).Select(link => CategoryLinkRow.Read(library, link)).ToList();
        currentCategory.Text = category?.Name ?? "为项目建立资料分类"; currentCategory.ToolTip = currentCategory.Text;
        ApplyFilter();
    }
    private void ApplyFilter()
    {
        var term = categorySearch.Text.Trim();
        var rows = term.Length == 0 ? allRows : allRows.Where(row => row.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) || row.RelativePath.Contains(term, StringComparison.CurrentCultureIgnoreCase)).ToList();
        links.ItemsSource = rows;
        materialCount.Text = CurrentCategory == null ? "还没有分类" : term.Length > 0 ? $"找到 {rows.Count} / {allRows.Count} 项" : $"{rows.Count} 项资料";
        emptyHint.Text = CurrentCategory == null ? "先建一个分类，再选择已有资料。\n例如：合同资料、现场照片、成果文件。" : allRows.Count == 0 ? "这个分类还没有资料\n把常用文件或文件夹添加到这里，下次直接打开。" : $"没有找到“{term}”\n试试其他名称或路径。";
        emptyAction.Content = CurrentCategory == null ? "新增分类" : allRows.Count == 0 ? "添加已有资料" : "清除搜索，显示全部";
        emptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        clearSearch.IsEnabled = categorySearch.Text.Length > 0; categorySearch.IsEnabled = CurrentCategory != null;
        UpdateActions();
    }
    private void UpdateActions()
    {
        var hasCategory = CurrentCategory != null; addMaterials.IsEnabled = hasCategory; renameCategory.IsEnabled = hasCategory; deleteCategory.IsEnabled = hasCategory;
        removeLinks.IsEnabled = links.SelectedItems.Count > 0; openMaterial.IsEnabled = links.SelectedItems.Count == 1 && links.SelectedItem is CategoryLinkRow { IsAvailable: true };
        revealMaterial.IsEnabled = links.SelectedItems.Count == 1;
    }
    private void Reveal()
    {
        if (links.SelectedItems.Count != 1 || links.SelectedItem is not CategoryLinkRow row) return;
        var parent = Path.GetDirectoryName(row.RelativePath) ?? "";
        if (Directory.Exists(PathRules.Resolve(library.RootPath, parent))) navigate(parent);
        else { RefreshLinks(); status.Text = "所在文件夹暂不可用，请检查资料库是否已连接。"; }
    }
    private void Open()
    {
        if (links.SelectedItems.Count != 1 || links.SelectedItem is not CategoryLinkRow row) return;
        var full = PathRules.Resolve(library.RootPath, row.RelativePath);
        if (Directory.Exists(full)) navigate(row.RelativePath);
        else if (File.Exists(full)) { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(full) { UseShellExecute = true }); status.Text = "已打开：" + row.Name; }
        else { RefreshLinks(); status.Text = "资料不可用：当前位置不存在或无法访问。请核对实际位置后重新添加。"; }
    }
    private static DataGridTextColumn TextColumn(string heading, string property, DataGridLength width, string? tooltip = null)
    {
        var style = new Style(typeof(TextBlock)); style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center)); style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(tooltip ?? property)));
        return new DataGridTextColumn { Header = heading, Binding = new Binding(property), Width = width, ElementStyle = style };
    }
    private static DataTemplate CategoryTemplate()
    {
        var template = new DataTemplate(typeof(CategoryRow)); var panel = new FrameworkElementFactory(typeof(StackPanel)); panel.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 7, 8, 7));
        var name = new FrameworkElementFactory(typeof(TextBlock)); name.SetBinding(TextBlock.TextProperty, new Binding(nameof(CategoryRow.Name))); name.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(CategoryRow.Name)));
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis); name.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold); panel.AppendChild(name);
        var count = new FrameworkElementFactory(typeof(TextBlock)); count.SetBinding(TextBlock.TextProperty, new Binding(nameof(CategoryRow.CountText))); count.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 3, 0, 0)); count.SetValue(TextBlock.FontSizeProperty, 12d); panel.AppendChild(count);
        template.VisualTree = panel; return template;
    }
    private sealed record CategoryRow(CategoryInfo Category, int Count) { public string Name => Category.Name; public string CountText => $"已添加 {Count} 项资料"; }
}

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WorkLibrary.Core;

namespace WorkLibrary.App;

public partial class MainWindow
{
    private readonly Dictionary<TabItem, BrowseHistory> navigationHistories = [];
    private bool restoringProjectFilters;

    private BrowseHistory? ActiveHistory(bool create = true)
    {
        if (BrowseTabs.SelectedItem is not TabItem tab) return null;
        if (!navigationHistories.TryGetValue(tab, out var history) && create)
            navigationHistories[tab] = history = new BrowseHistory();
        return history;
    }

    private BrowseLocation CaptureNavigation() => new(relative, view,
        view == "projects" ? SearchBox.Text.Trim() : query, offset,
        YearFilter.SelectedItem?.ToString() ?? "全部年份",
        TypeFilter.SelectedItem?.ToString() ?? "全部业务",
        StatusFilter.SelectedItem?.ToString() ?? "全部状态",
        view == "category" ? categoryProjectId : null,
        SearchScope.SelectedIndex == 1);

    private void RememberNavigation()
    {
        if (library == null || restoringProjectFilters) return;
        ActiveHistory()?.Visit(CaptureNavigation());
        foreach (var closed in navigationHistories.Keys.Where(tab => !BrowseTabs.Items.Contains(tab)).ToArray())
            navigationHistories.Remove(closed);
        UpdateBreadcrumbs();
        SyncExistingDirectorySelection();
        UpdateNavigationButtons();
    }

    private void ResetNavigationHistory()
    {
        navigationHistories.Clear();
        CancelAddressEditing();
        UpdateNavigationButtons();
    }

    private void UpdateNavigationButtons()
    {
        if (BackButton == null) return;
        var history = ActiveHistory(false);
        BackButton.IsEnabled = library != null && history?.CanGoBack == true;
        ForwardButton.IsEnabled = library != null && history?.CanGoForward == true;
        UpButton.IsEnabled = library != null && (view == "category" || view is "files" or "search" && relative.Length > 0);
        SearchHint.Text = view switch
        {
            "projects" => "搜索项目名称、客户、类型…",
            "category" => "搜索整个资料库…",
            _ => SearchScope.SelectedIndex == 1 ? "搜索此文件夹及子文件夹…" : "搜索资料库：名称、标签、备注…"
        };
        SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Back_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveHistory(false)?.Back() is BrowseLocation location) await RestoreNavigation(location);
    }

    private async void Forward_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveHistory(false)?.Forward() is BrowseLocation location) await RestoreNavigation(location);
    }

    private async Task RestoreNavigation(BrowseLocation location)
    {
        if (library == null) return;
        CancelAddressEditing();
        searchInputTimer.Stop();
        relative = location.Relative;
        view = location.View;
        query = location.Query;
        offset = location.Offset;
        categoryProjectId = location.CategoryProjectId;
        suppressSearch = true;
        try
        {
            SearchBox.Text = location.Query;
            SearchScope.SelectedIndex = location.SearchCurrentFolder ? 1 : 0;
        }
        finally { suppressSearch = false; }
        UpdateNavigationButtons();
        if (view == "projects") RestoreProjectFilters(location);
        else if (view == "category")
        {
            var project = store.GetProjects(library.Id).FirstOrDefault(item => item.Id == categoryProjectId);
            if (project != null) ShowProjectCategories(project);
            else
            {
                view = "projects";
                categoryProjectId = null;
                var fallback = location with { View = "projects", CategoryProjectId = null };
                ActiveHistory()?.ReplaceCurrent(fallback);
                RestoreProjectFilters(fallback);
                SetStatus("该项目已移除，已返回项目中心。");
            }
        }
        else await LoadFiles();
    }

    private void RestoreProjectTabFilters() => RestoreProjectFilters(ActiveHistory(false)?.Current);

    private void RestoreProjectFilters(BrowseLocation? location)
    {
        restoringProjectFilters = true;
        try
        {
            LoadProjects(true);
            var wasInitializing = initializing;
            initializing = true;
            try
            {
                SelectFilter(YearFilter, location?.Year);
                SelectFilter(TypeFilter, location?.Type);
                SelectFilter(StatusFilter, location?.Status);
            }
            finally { initializing = wasInitializing; }
            LoadProjects();
        }
        finally { restoringProjectFilters = false; }
        RememberNavigation();
    }

    private static void SelectFilter(ComboBox control, string? value)
    {
        if (value != null && control.Items.Contains(value)) control.SelectedItem = value;
        else control.SelectedIndex = 0;
    }

    private void UpdateBreadcrumbs()
    {
        if (BreadcrumbItems == null || library == null) return;
        BreadcrumbItems.Children.Clear();
        if (view == "projects")
        {
            AddBreadcrumb(library.Name, () => NavigateToFolder(""));
            AddBreadcrumbDivider();
            AddBreadcrumb("项目中心", null);
            return;
        }
        if (view == "category")
        {
            AddBreadcrumb("项目中心", () => { Projects_Click(this, new RoutedEventArgs()); return Task.CompletedTask; });
            var project = store.GetProjects(library.Id).FirstOrDefault(item => item.Id == categoryProjectId);
            if (project != null)
            {
                AddBreadcrumbDivider();
                AddBreadcrumb(project.DisplayName, () => NavigateToFolder(project.IsFile ? Path.GetDirectoryName(project.RelativePath) ?? "" : project.RelativePath));
            }
            AddBreadcrumbDivider();
            AddBreadcrumb("分类资料", null);
            return;
        }
        AddBreadcrumb(library.Name, () => NavigateToFolder(""));
        if (view == "favorites")
        {
            AddBreadcrumbDivider();
            AddBreadcrumb("收藏与常用", null);
            return;
        }
        var segments = relative.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length > 3)
        {
            AddBreadcrumbDivider();
            var overflow = AddBreadcrumb("…", null);
            overflow.IsEnabled = true;
            overflow.ToolTip = "展开中间路径";
            overflow.Click += (_, args) =>
            {
                args.Handled = true;
                var menu = new ContextMenu();
                for (var i = 0; i < segments.Length - 2; i++)
                {
                    var path = Path.Combine(segments.Take(i + 1).ToArray());
                    var item = new MenuItem { Header = path };
                    item.Click += async (_, _) => await NavigateToFolder(path);
                    menu.Items.Add(item);
                }
                overflow.ContextMenu = menu;
                menu.PlacementTarget = overflow;
                menu.IsOpen = true;
            };
        }
        for (var i = segments.Length > 3 ? segments.Length - 2 : 0; i < segments.Length; i++)
        {
            var path = Path.Combine(segments.Take(i + 1).ToArray());
            AddBreadcrumbDivider();
            AddBreadcrumb(segments[i], () => NavigateToFolder(path));
        }
        if (view == "search")
        {
            AddBreadcrumbDivider();
            AddBreadcrumb("搜索结果", null);
        }
    }

    private Button AddBreadcrumb(string title, Func<Task>? action)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis },
            ToolTip = title,
            MaxWidth = 155,
            Padding = new Thickness(4, 2, 4, 2),
            Margin = new Thickness(0),
            MinHeight = 24,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            IsEnabled = action != null
        };
        if (action != null) button.Click += async (_, args) => { args.Handled = true; await action(); };
        BreadcrumbItems.Children.Add(button);
        return button;
    }

    private void AddBreadcrumbDivider() => BreadcrumbItems.Children.Add(new TextBlock
    {
        Text = "›", Foreground = Brushes.Gray, Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center
    });

    private void SyncExistingDirectorySelection()
    {
        // Reuse the materialized tree only. Navigation must not trigger a second disk scan.
        if (view != "files" || DirectoryTree.Items.OfType<TreeViewItem>().FirstOrDefault() is not TreeViewItem node) return;
        var ancestors = new List<TreeViewItem>();
        var path = "";
        foreach (var segment in relative.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            path = Path.Combine(path, segment);
            var child = node.Items.OfType<TreeViewItem>().FirstOrDefault(item =>
                item.Tag is string candidate && candidate.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (child == null) return;
            ancestors.Add(node);
            node = child;
        }
        if (node.IsSelected) return;
        var wasUpdating = updatingDirectoryTree;
        updatingDirectoryTree = true;
        try
        {
            foreach (var ancestor in ancestors) ancestor.IsExpanded = true;
            node.IsSelected = true;
            node.BringIntoView();
        }
        finally { updatingDirectoryTree = wasUpdating; }
    }

    private async Task NavigateToFolder(string path)
    {
        if (library == null) return;
        CancelAddressEditing();
        RecordQuickAccess("folder", path, path.Length == 0 ? library.Name : Path.GetFileName(path));
        ClearSearchInput();
        relative = path;
        view = "files";
        offset = 0;
        await LoadFiles();
    }

    private void FocusAddress()
    {
        if (library == null) return;
        AddressBox.Text = PathRules.Resolve(library.RootPath, relative);
        AddressBox.ToolTip = "粘贴完整文件夹路径，按 Enter 打开；Esc 取消。";
        AddressDisplay.Visibility = Visibility.Collapsed;
        AddressBox.Visibility = Visibility.Visible;
        AddressBox.Focus();
        AddressBox.SelectAll();
    }

    private void Address_Click(object sender, RoutedEventArgs e)
    {
        if (Ancestor<Button>(e.OriginalSource as DependencyObject) != null) return;
        FocusAddress();
        e.Handled = true;
    }

    private async void Address_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelAddressEditing();
            FileGrid.Focus();
            return;
        }
        if (e.Key != Key.Enter || library == null) return;
        e.Handled = true;
        try
        {
            var path = BrowseAddress.ResolveRelative(library.RootPath, relative, AddressBox.Text);
            await NavigateToFolder(path);
            FileGrid.Focus();
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            SetStatus(error.Message);
            AddressBox.ToolTip = error.Message;
        }
    }

    private void Address_LostFocus(object sender, RoutedEventArgs e) => CancelAddressEditing();

    private void CancelAddressEditing()
    {
        if (AddressBox == null) return;
        AddressBox.Visibility = Visibility.Collapsed;
        AddressDisplay.Visibility = Visibility.Visible;
    }
}

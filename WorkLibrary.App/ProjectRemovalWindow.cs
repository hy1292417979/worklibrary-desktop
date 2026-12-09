using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using WorkLibrary.Core;

namespace WorkLibrary.App;

internal sealed class ProjectRemovalWindow : Window
{
    private sealed record RemovalRow(string Name, string ActualPath, string Kind, int CategoryCount, int LinkCount);

    public ProjectRemovalWindow(Window owner, WorkspaceStore store, LibraryInfo library, IReadOnlyList<ProjectInfo> projects)
    {
        if (projects.Count == 0 || projects.Any(project => project.LibraryId != library.Id))
            throw new ArgumentException("请选择当前资料库中的项目。");
        Owner = owner; Icon = owner.Icon; Name = "ProjectRemovalWindow"; Title = "移除项目";
        Width = 960; Height = 520; MinWidth = 800; MinHeight = 430;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(243, 243, 243));
        var rows = projects.Select(project =>
        {
            var categories = store.GetCategories(project.Id);
            return new RemovalRow(project.DisplayName, PathRules.Resolve(library.RootPath, project.RelativePath),
                project.IsFile ? "文件项目" : "文件夹项目", categories.Count, categories.Sum(category => store.GetLinks(category.Id).Count));
        }).ToList();
        var layout = new DockPanel { Margin = new Thickness(16) };
        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        heading.Children.Add(new TextBlock { Text = $"从项目中心移除 {projects.Count} 个项目", FontSize = 18, FontWeight = FontWeights.SemiBold });
        heading.Children.Add(new TextBlock
        {
            Text = "以下项目档案（含业务类型、状态、客户及项目备注）、资料分类及分类中的资料入口会移除。磁盘文件和文件夹、资料收藏、资料标签与资料备注会保留。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0)
        });
        heading.Children.Add(new TextBlock
        {
            Text = "移除后，仍可从原始目录浏览资料，也可以重新登记为项目。请核对下方项目名称和实际位置。",
            TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(96, 96, 96)), Margin = new Thickness(0, 6, 0, 0)
        });
        DockPanel.SetDock(heading, Dock.Top); layout.Children.Add(heading);
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var confirm = new Button { Name = "ConfirmRemoveProjectsButton", Content = $"移除这 {projects.Count} 个项目", MinWidth = 140, Padding = new Thickness(12, 5, 12, 5) };
        confirm.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Name = "CancelRemoveProjectsButton", Content = "取消", IsCancel = true, IsDefault = true, MinWidth = 88, Margin = new Thickness(0) };
        cancel.Click += (_, _) => DialogResult = false;
        buttons.Children.Add(confirm); buttons.Children.Add(cancel); DockPanel.SetDock(buttons, Dock.Right); footer.Children.Add(buttons);
        footer.Children.Add(new TextBlock { Text = $"共 {rows.Sum(row => row.CategoryCount)} 个分类 · {rows.Sum(row => row.LinkCount)} 个资料入口", VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(footer, Dock.Bottom); layout.Children.Add(footer);
        var grid = new DataGrid { Name = "ProjectRemovalGrid", ItemsSource = rows, IsReadOnly = true, AutoGenerateColumns = false };
        var textStyle = new Style(typeof(TextBlock));
        textStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        textStyle.Setters.Add(new Setter(TextBlock.ToolTipProperty, new Binding("Text") { RelativeSource = new RelativeSource(RelativeSourceMode.Self) }));
        grid.Columns.Add(new DataGridTextColumn { Header = "项目名称", Binding = new Binding(nameof(RemovalRow.Name)), ElementStyle = textStyle, Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 150 });
        grid.Columns.Add(new DataGridTextColumn { Header = "实际资料位置（保留）", Binding = new Binding(nameof(RemovalRow.ActualPath)), ElementStyle = textStyle, Width = new DataGridLength(2, DataGridLengthUnitType.Star), MinWidth = 200 });
        grid.Columns.Add(new DataGridTextColumn { Header = "类型", Binding = new Binding(nameof(RemovalRow.Kind)), Width = 100 });
        grid.Columns.Add(new DataGridTextColumn { Header = "分类", Binding = new Binding(nameof(RemovalRow.CategoryCount)), Width = 65 });
        grid.Columns.Add(new DataGridTextColumn { Header = "资料入口", Binding = new Binding(nameof(RemovalRow.LinkCount)), Width = 75 });
        layout.Children.Add(grid); Content = layout;
    }
}

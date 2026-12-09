using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using WorkLibrary.Core;

namespace WorkLibrary.App;

/// <summary>Reviews discovered locations without changing the files or writing project records.</summary>
public sealed class ProjectDiscoveryWindow : Window
{
    public sealed class CandidateRow : INotifyPropertyChanged
    {
        private string types;
        public ProjectCandidate Candidate { get; }
        public string DisplayName => Candidate.DisplayName;
        public string ArchiveText => Candidate.Year.HasValue
            ? Candidate.Month.HasValue ? $"{Candidate.Year}-{Candidate.Month:00}" : Candidate.Year.ToString()!
            : "待确认";
        public string RelativePath => Candidate.RelativePath;
        public string ItemKind => Candidate.IsFile ? "文件" : "文件夹";
        public string Types
        {
            get => types;
            set
            {
                var next = value ?? "";
                if (types == next) return;
                types = next;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Types)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        public CandidateRow(ProjectCandidate candidate) { Candidate = candidate; types = candidate.SuggestedTypes ?? ""; }
        public ProjectCandidate ConfirmedCandidate() => Candidate with { SuggestedTypes = Types.Trim() };
    }

    public ObservableCollection<CandidateRow> Rows { get; }
    public DataGrid CandidateGrid { get; }
    public IReadOnlyList<ProjectCandidate> ConfirmedProjects { get; private set; } = [];
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button importButton;

    public ProjectDiscoveryWindow(Window owner, IReadOnlyList<ProjectCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(candidates);
        Owner = owner; Icon = owner.Icon; Title = "确认项目候选"; Width = 1150; Height = 650; MinWidth = 920; MinHeight = 470;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(243, 243, 243));
        Rows = new ObservableCollection<CandidateRow>(candidates.Select(x => new CandidateRow(x)));
        var layout = new DockPanel { Margin = new Thickness(12) };
        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        heading.Children.Add(new TextBlock { Text = "选择要纳入项目库的资料", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        heading.Children.Add(new TextBlock
        {
            Text = "默认不选中任何项目。按 Ctrl / Shift 多选，或使用全选。类型建议来自名称标记，可直接在表格中修改或清空；不会自动改成其他业务类型。",
            TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(96, 96, 96))
        });
        heading.Children.Add(new TextBlock
        {
            Text = "确认只为选中项建立项目档案；原目录、文件和压缩包保持原样，不移动、不解压。",
            TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(96, 96, 96)), Margin = new Thickness(0, 4, 0, 0)
        });
        DockPanel.SetDock(heading, Dock.Top); layout.Children.Add(heading);

        var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var selectAll = new Button { Name = "SelectAllButton", Content = "全选", MinWidth = 72 };
        var clearSelection = new Button { Name = "ClearSelectionButton", Content = "取消选择", MinWidth = 86 };
        importButton = new Button
        {
            Name = "ImportButton", Content = "纳入选中项目", MinWidth = 120, IsEnabled = false,
            Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(0, 120, 212)), Foreground = new SolidColorBrush(Color.FromRgb(0, 103, 192))
        };
        var cancel = new Button { Name = "CancelButton", Content = "取消", IsCancel = true, MinWidth = 88, Margin = new Thickness(0) };
        actions.Children.Add(selectAll); actions.Children.Add(clearSelection); actions.Children.Add(importButton); actions.Children.Add(cancel);
        DockPanel.SetDock(actions, Dock.Right); footer.Children.Add(actions); footer.Children.Add(status);
        DockPanel.SetDock(footer, Dock.Bottom); layout.Children.Add(footer);

        CandidateGrid = new DataGrid
        {
            Name = "CandidateGrid", ItemsSource = Rows, AutoGenerateColumns = false, IsReadOnly = false,
            SelectionMode = DataGridSelectionMode.Extended, SelectionUnit = DataGridSelectionUnit.FullRow,
            CanUserAddRows = false, CanUserDeleteRows = false, CanUserReorderColumns = false,
            EnableRowVirtualization = true, EnableColumnVirtualization = true, Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(209, 209, 209)), BorderThickness = new Thickness(1)
        };
        var cellText = new Style(typeof(TextBlock));
        cellText.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        cellText.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
        cellText.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(TextBlock.Text)) { RelativeSource = new RelativeSource(RelativeSourceMode.Self) }));
        var typeEditor = new Style(typeof(TextBox));
        typeEditor.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(32, 32, 32))));
        typeEditor.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.White));
        typeEditor.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4, 2, 4, 2)));
        typeEditor.Setters.Add(new Setter(MinHeightProperty, 24d));
        CandidateGrid.Columns.Add(new DataGridTextColumn { Header = "项目名称（保留标记）", Binding = new Binding(nameof(CandidateRow.DisplayName)), ElementStyle = cellText, IsReadOnly = true, Width = new DataGridLength(1.5, DataGridLengthUnitType.Star), MinWidth = 200 });
        CandidateGrid.Columns.Add(new DataGridTextColumn { Header = "归档年月", Binding = new Binding(nameof(CandidateRow.ArchiveText)), ElementStyle = cellText, IsReadOnly = true, Width = 98 });
        CandidateGrid.Columns.Add(new DataGridTextColumn
        {
            Header = "类型建议（可修改 / 清空）", ElementStyle = cellText, EditingElementStyle = typeEditor, IsReadOnly = false, Width = 205,
            Binding = new Binding(nameof(CandidateRow.Types)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus, ValidatesOnExceptions = true, NotifyOnValidationError = true }
        });
        CandidateGrid.Columns.Add(new DataGridTextColumn { Header = "项目载体", Binding = new Binding(nameof(CandidateRow.ItemKind)), ElementStyle = cellText, IsReadOnly = true, Width = 80 });
        CandidateGrid.Columns.Add(new DataGridTextColumn { Header = "实际相对位置", Binding = new Binding(nameof(CandidateRow.RelativePath)), ElementStyle = cellText, IsReadOnly = true, Width = new DataGridLength(2, DataGridLengthUnitType.Star), MinWidth = 230 });
        CandidateGrid.SelectionChanged += (_, _) => UpdateSelectionStatus();
        selectAll.Click += (_, _) => CandidateGrid.SelectAll();
        clearSelection.Click += (_, _) => CandidateGrid.UnselectAll();
        importButton.Click += (_, _) => { if (TryPrepareSelection()) DialogResult = true; };
        layout.Children.Add(CandidateGrid);
        var surface = new Grid { Background = new SolidColorBrush(Color.FromRgb(243, 243, 243)) };
        surface.Children.Add(layout); Content = surface;
        UpdateSelectionStatus();
    }

    private void UpdateSelectionStatus()
    {
        var selected = CandidateGrid.SelectedItems.Count;
        status.Text = $"候选 {Rows.Count} 项 · 已选择 {selected} 项";
        importButton.IsEnabled = selected > 0;
    }

    /// <summary>Commits the real grid edit and captures only explicitly selected rows.</summary>
    public bool TryPrepareSelection()
    {
        ConfirmedProjects = [];
        try
        {
            if (!CandidateGrid.CommitEdit(DataGridEditingUnit.Cell, true)
                || !CandidateGrid.CommitEdit(DataGridEditingUnit.Row, true)
                || HasValidationError(CandidateGrid))
            {
                status.Text = "类型修改尚未通过验证，请修正表格中的错误后再纳入。";
                return false;
            }
            var selected = CandidateGrid.SelectedItems.OfType<CandidateRow>().ToHashSet();
            if (selected.Count == 0) { status.Text = "请先选择需要纳入的项目。"; return false; }
            ConfirmedProjects = Rows.Where(selected.Contains).Select(x => x.ConfirmedCandidate()).ToList();
            return true;
        }
        catch (Exception error)
        {
            status.Text = "未完成：" + error.Message;
            return false;
        }
    }

    private static bool HasValidationError(DependencyObject element)
    {
        if (Validation.GetHasError(element)) return true;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (HasValidationError(VisualTreeHelper.GetChild(element, i))) return true;
        return false;
    }
}

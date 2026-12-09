using System.Windows;
using System.Windows.Controls;
using WorkLibrary.Core;

namespace WorkLibrary.App;
internal sealed class FormDialog : Window
{
    private readonly StackPanel fields = new();
    private readonly Dictionary<string, FrameworkElement> controls = new();
    public FormDialog(Window owner, string title, string description = "", double width = 510)
    {
        Owner=owner; Icon=owner.Icon; Title=title; Width=width; SizeToContent=SizeToContent.Height; MaxHeight=owner.ActualHeight-40; WindowStartupLocation=WindowStartupLocation.CenterOwner; ResizeMode=ResizeMode.NoResize;
        Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(243,243,243));
        var panel=new DockPanel { Margin=new Thickness(16) };
        var buttons=new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right, Margin=new Thickness(0,14,0,0) };
        var accent=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0,120,212));
        var ok=new Button { Content="确认", IsDefault=true, MinWidth=88,MinHeight=28,Padding=new Thickness(12,4,12,4),Margin=new Thickness(0,0,8,0),Background=System.Windows.Media.Brushes.White,BorderBrush=accent,Foreground=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0,103,192)) }; ok.Click+=(_,_)=>DialogResult=true;
        var cancel=new Button { Content="取消",IsCancel=true,MinWidth=88,MinHeight=28,Padding=new Thickness(12,4,12,4),Margin=new Thickness(0) }; buttons.Children.Add(ok);buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons,Dock.Bottom);panel.Children.Add(buttons);
        if(description.Length>0) fields.Children.Add(new TextBlock {Text=description,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12),Foreground=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(96,96,96))});
        panel.Children.Add(new ScrollViewer { Content=fields, VerticalScrollBarVisibility=ScrollBarVisibility.Auto }); Content=panel;
    }
    public FormDialog Text(string key,string label,string value="",bool multiline=false)
    {
        fields.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,0,0,4)});
        var input=new TextBox{Text=value,Margin=new Thickness(0,0,0,10),AcceptsReturn=multiline,TextWrapping=multiline?TextWrapping.Wrap:TextWrapping.NoWrap};
        if(multiline)input.Height=90; fields.Children.Add(input);controls[key]=input;return this;
    }
    public FormDialog Choice(string key,string label,IEnumerable<string> choices,string? selected=null)
    {
        fields.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,0,0,4)});
        var input=new ComboBox{ItemsSource=choices.ToList(),Margin=new Thickness(0,0,0,10)};input.SelectedItem=selected; if(input.SelectedIndex<0) input.SelectedIndex=0;fields.Children.Add(input);controls[key]=input;return this;
    }
    public FormDialog Check(string key,string label,bool value=false)
    {var input=new CheckBox{Content=label,IsChecked=value,Margin=new Thickness(0,0,0,10)};fields.Children.Add(input);controls[key]=input;return this;}
    public string Value(string key)=> controls[key] is TextBox t?t.Text.Trim():controls[key] is ComboBox c?c.SelectedItem?.ToString()??"":"";
    public bool Checked(string key)=>(controls[key] as CheckBox)?.IsChecked==true;
}
internal static class Dialogs
{
    public static string? Folder(Window owner,string title,string? initial=null)
    {var dialog=new Microsoft.Win32.OpenFolderDialog {Title=title,Multiselect=false};if(!string.IsNullOrWhiteSpace(initial)&&System.IO.Directory.Exists(initial))dialog.InitialDirectory=initial;return dialog.ShowDialog(owner)==true?dialog.FolderName:null;}
    public static bool Confirm(Window owner,string title,string message)=>MessageBox.Show(owner,message,title,MessageBoxButton.OKCancel,MessageBoxImage.Information)==MessageBoxResult.OK;
    public static bool Preview(Window owner,IReadOnlyList<FilePreview> items)
    {
        var dialog=new Window{Owner=owner,Icon=owner.Icon,Title="确认文件操作",Width=960,Height=550,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(243,243,243))};
        var layout=new DockPanel{Margin=new Thickness(12)};
        var info=new TextBlock{Text=$"共 {items.Count} 项；可执行 {items.Count(x=>x.CanExecute)} 项。请核对源位置与目标位置。\n移动或改名可能影响 CAD 外部引用、快捷方式等文件关联。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10),Foreground=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(96,96,96))};
        DockPanel.SetDock(info,Dock.Top);layout.Children.Add(info);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
        var accent=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0,120,212));
        var ok=new Button{Content="执行以上操作",IsEnabled=items.Any(x=>x.CanExecute),MinHeight=28,Padding=new Thickness(12,4,12,4),Background=System.Windows.Media.Brushes.White,BorderBrush=accent,Foreground=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0,103,192))};ok.Click+=(_,_)=>dialog.DialogResult=true;var cancel=new Button{Content="取消",IsCancel=true,MinWidth=88,MinHeight=28,Padding=new Thickness(12,4,12,4),Margin=new Thickness(8,0,0,0)};buttons.Children.Add(ok);buttons.Children.Add(cancel);DockPanel.SetDock(buttons,Dock.Bottom);layout.Children.Add(buttons);
        var grid=new DataGrid{ItemsSource=items.Select(x=>new{Action=x.Request.Action switch{FileAction.Copy=>"复制",FileAction.Move=>"移动",FileAction.Rename=>"重命名",FileAction.Recycle=>"回收站删除",_=>"新建文件夹"},x.SourceFullPath,x.DestinationFullPath,x.Message})};grid.Columns.Add(new DataGridTextColumn{Header="操作",Binding=new System.Windows.Data.Binding("Action"),Width=90});grid.Columns.Add(new DataGridTextColumn{Header="源位置",Binding=new System.Windows.Data.Binding("SourceFullPath"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});grid.Columns.Add(new DataGridTextColumn{Header="目标位置",Binding=new System.Windows.Data.Binding("DestinationFullPath"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});grid.Columns.Add(new DataGridTextColumn{Header="处理说明",Binding=new System.Windows.Data.Binding("Message"),Width=200});layout.Children.Add(grid);dialog.Content=layout;return dialog.ShowDialog()==true;
    }
    public static void Table(Window owner,string title,System.Collections.IEnumerable data,IEnumerable<(string Header,string Path,double Width)> columns)
    {
        var dialog=new Window{Owner=owner,Icon=owner.Icon,Title=title,Width=1000,Height=600,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(243,243,243))};var grid=new DataGrid{ItemsSource=data,Margin=new Thickness(12)};
        foreach(var c in columns)grid.Columns.Add(new DataGridTextColumn{Header=c.Header,Binding=new System.Windows.Data.Binding(c.Path),Width=c.Width<0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(c.Width)});
        dialog.Content=grid;dialog.ShowDialog();
    }
}

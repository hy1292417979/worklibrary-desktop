using System.Windows;
using System.Windows.Media;
using WorkLibrary.Core;

namespace WorkLibrary.App;

internal sealed class CategoryWindow : Window
{
    public CategoryWindow(Window owner, WorkspaceStore store, LibraryInfo library, ProjectInfo project, Action<string> navigate)
    {
        Owner = owner; Icon = owner.Icon; Title = project.DisplayName + " · 资料分类";
        Width = 1060; Height = 680; MinWidth = 900; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = Brushes.White;
        var workspace = new CategoryWorkspace(this, store, library, project, path => { navigate(path); Close(); })
        { Margin = new Thickness(16) };
        Content = workspace;
        // Keep the original automation names available on this compatibility host.
        NameScope.SetNameScope(this, NameScope.GetNameScope(workspace));
    }
}

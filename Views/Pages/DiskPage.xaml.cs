using System.Windows.Controls;
using System.Windows.Input;
using LiberaEspaco.Services;
using LiberaEspaco.ViewModels;

namespace LiberaEspaco.Views.Pages;

public partial class DiskPage : UserControl
{
    public DiskPage() => InitializeComponent();

    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e) => OpenSelected();

    private void List_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.OriginalSource is ListBoxItem) { OpenSelected(); e.Handled = true; }
        else if (e.Key == Key.Back && DataContext is DiskViewModel vm && vm.UpCommand.CanExecute(null)) { vm.UpCommand.Execute(null); e.Handled = true; }
    }

    private void OpenSelected()
    {
        if (DataContext is DiskViewModel { Selected: DiskNode n } vm && vm.OpenNodeCommand.CanExecute(n)) vm.OpenNodeCommand.Execute(n);
    }

    private void DriveBox_DropDownOpened(object? sender, EventArgs e) => (DataContext as DiskViewModel)?.RefreshDrives();

    // caminho comprido: mostra sempre o fim, que é a pasta atual
    private void Crumbs_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentWidthChange != 0 || e.ViewportWidthChange != 0) Crumbs.ScrollToRightEnd();
    }
}

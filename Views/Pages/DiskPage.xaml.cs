using System.Windows.Controls;
using System.Windows.Input;
using LiberaEspaco.Services;
using LiberaEspaco.ViewModels;

namespace LiberaEspaco.Views.Pages;

public partial class DiskPage : UserControl
{
    public DiskPage() => InitializeComponent();

    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is DiskViewModel vm && vm.Selected is DiskNode n && vm.OpenNodeCommand.CanExecute(n)) vm.OpenNodeCommand.Execute(n);
    }
}

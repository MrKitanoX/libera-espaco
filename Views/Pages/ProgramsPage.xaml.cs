using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LiberaEspaco.ViewModels;

namespace LiberaEspaco.Views.Pages;

public partial class ProgramsPage : UserControl
{
    private bool _loaded;
    private MainViewModel? Vm => DataContext as MainViewModel;

    public ProgramsPage()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (_loaded || Vm is null) return;
            _loaded = true;
            await Vm.LoadAsync();
            if (App.AutoSelectTarget is { Length: > 0 } sel)
                Vm.SelectedApp = Vm.Apps.FirstOrDefault(a => a.Name.Contains(sel, StringComparison.OrdinalIgnoreCase));
            if (App.AutoScanTarget is { Length: > 0 } target)
            {
                Vm.SelectedApp = Vm.Apps.FirstOrDefault(a => a.Name.Contains(target, StringComparison.OrdinalIgnoreCase));
                if (Vm.SelectedApp is not null && Vm.ScanOnlyCommand.CanExecute(null)) Vm.ScanOnlyCommand.Execute(null);
            }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (Vm is null || !IsVisible) return;
            if (e.Key == Key.F5 && Vm.RefreshCommand.CanExecute(null)) { Vm.RefreshCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Key.Escape && Vm.IsResultsOpen && Vm.CloseResultsCommand.CanExecute(null)) { Vm.CloseResultsCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        };
    }

    private void AppList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // só vale na própria linha: a barra de rolagem e a caixa de marcar também recebem cliques rápidos
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source) return;
        for (var d = source; d is not ListBoxItem; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is null or CheckBox) return;
        if (Vm?.SelectedApp is not null && Vm.ScanOnlyCommand.CanExecute(null)) Vm.ScanOnlyCommand.Execute(null);
    }
}

using System.Windows;
using System.Windows.Input;
using LiberaEspaco.ViewModels;

namespace LiberaEspaco.Views;

public partial class MainWindow : Window
{
    private MainViewModel Vm => (MainViewModel)DataContext;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            await Vm.LoadAsync();
            if (App.AutoSelectTarget is { Length: > 0 } sel)
                Vm.SelectedApp = Vm.Apps.FirstOrDefault(a => a.Name.Contains(sel, StringComparison.OrdinalIgnoreCase));
            if (App.AutoOpenCleanup && Vm.OpenCleanupCommand.CanExecute(null)) Vm.OpenCleanupCommand.Execute(null);
            if (App.AutoScanTarget is { Length: > 0 } target)
            {
                Vm.SelectedApp = Vm.Apps.FirstOrDefault(a => a.Name.Contains(target, StringComparison.OrdinalIgnoreCase));
                if (Vm.SelectedApp is not null && Vm.ScanOnlyCommand.CanExecute(null)) Vm.ScanOnlyCommand.Execute(null);
            }
        };
        StateChanged += (_, _) => MaxButton.Content = WindowState == WindowState.Maximized ? "" : "";
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F5 && Vm.RefreshCommand.CanExecute(null)) { Vm.RefreshCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Key.Escape && Vm.IsResultsOpen && Vm.CloseResultsCommand.CanExecute(null)) { Vm.CloseResultsCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        };
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void AppList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Vm.SelectedApp is not null && Vm.ScanOnlyCommand.CanExecute(null)) Vm.ScanOnlyCommand.Execute(null);
    }
}

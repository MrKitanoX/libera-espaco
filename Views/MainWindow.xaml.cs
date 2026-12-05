using System.Windows;
using LiberaEspaco.ViewModels;

namespace LiberaEspaco.Views;

public partial class MainWindow : Window
{
    private ShellViewModel Vm => (ShellViewModel)DataContext;

    public MainWindow()
    {
        InitializeComponent();
        StateChanged += (_, _) => MaxButton.Content = WindowState == WindowState.Maximized ? "" : "";
        Loaded += (_, _) =>
        {
            var start = App.StartPage?.ToLowerInvariant();
            Vm.CurrentKey = start is not null && Vm.Pages.ContainsKey(start) ? start : "inicio";
            if (!App.SkipUpdateCheck)
                _ = Dispatcher.InvokeAsync(async () =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(3));
                    await Vm.CheckForUpdateAsync(manual: false);
                });
        };
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

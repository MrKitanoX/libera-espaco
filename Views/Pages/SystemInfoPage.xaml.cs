using System.Windows;
using System.Windows.Controls;
using LiberaEspaco.ViewModels;

namespace LiberaEspaco.Views.Pages;

public partial class SystemInfoPage : UserControl
{
    private Window? _window;

    public SystemInfoPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (_window is null && Window.GetWindow(this) is { } w)
            {
                _window = w;
                w.StateChanged += OnWindowChanged;
                w.Closed += OnWindowClosed;
            }
            UpdateLive();
        };
        IsVisibleChanged += (_, _) => UpdateLive();
        DataContextChanged += (_, _) => UpdateLive();
    }

    private void OnWindowChanged(object? sender, EventArgs e) => UpdateLive();

    private void OnWindowClosed(object? sender, EventArgs e) => (DataContext as SystemInfoViewModel)?.SetLive(false);

    /// <summary>Só mede com a página à vista e a janela aberta.</summary>
    private void UpdateLive()
        => (DataContext as SystemInfoViewModel)?.SetLive(IsVisible && _window is not null && _window.WindowState != WindowState.Minimized);
}

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LiberaEspaco.Services;
using LiberaEspaco.ViewModels;

namespace LiberaEspaco.Views;

public partial class MainWindow : Window
{
    private ShellViewModel Vm => (ShellViewModel)DataContext;

    public MainWindow()
    {
        InitializeComponent();
        // tela pequena ou com escala alta: o tamanho padrão não pode passar da área de trabalho
        Width = Math.Max(MinWidth, Math.Min(Width, SystemParameters.WorkArea.Width));
        Height = Math.Max(MinHeight, Math.Min(Height, SystemParameters.WorkArea.Height));
        StateChanged += (_, _) => UpdateMaximized();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(UpdateMaximized);
        NavScroll.ScrollChanged += (_, _) => NavScroll.Tag = NavScroll.VerticalOffset < NavScroll.ScrollableHeight - 1 ? "more" : null;
        Vm.PropertyChanged += OnShellChanged;
        Loaded += (_, _) =>
        {
            var start = App.StartPage?.ToLowerInvariant();
            Vm.CurrentKey = start is not null && Vm.Pages.ContainsKey(start) ? start : "inicio";
            if (App.IsInteractive && !App.SkipUpdateCheck)
                _ = Dispatcher.InvokeAsync(async () =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(3));
                    await Vm.CheckForUpdateAsync(manual: false);
                });
        };
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ShellViewModel.CurrentKey)) return;
        if (SystemParameters.ClientAreaAnimation)
            PageHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130)) { FillBehavior = FillBehavior.Stop });
        // com o menu rolado, a página aberta por atalho pode estar fora da vista
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (FindNavItem(NavGroups, Vm.CurrentKey) is { } item) item.BringIntoView(new Rect(0, -48, item.ActualWidth, item.ActualHeight + 96));
        });
    }

    private static FrameworkElement? FindNavItem(DependencyObject parent, string key)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is System.Windows.Controls.RadioButton { DataContext: NavItem item } button && item.Key == key) return button;
            if (FindNavItem(child, key) is { } found) return found;
        }
        return null;
    }

    // ------------------------------------------------------------------------------------------------ teclado

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (ctrl && e.Key == Key.K)
        {
            if (Vm.Search.IsOpen) Vm.Search.CloseCommand.Execute(null); else Vm.Search.Show();
        }
        else if (ctrl && e.Key == Key.OemComma)
        {
            Vm.Search.CloseCommand.Execute(null);
            Vm.CurrentKey = "configuracoes";
        }
        else if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None && !Vm.Search.IsOpen) Vm.RefreshCurrentPage();
        else return;
        e.Handled = true;
    }

    // ------------------------------------------------------------------------------------------------ abrir e fechar

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        // depois da WindowChrome: o último gancho é o primeiro a receber as mensagens
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        var dark = ThemeService.IsLight ? 0 : 1;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        if (!App.IsInteractive) return;
        SingleInstance.Listen(hwnd);
        WindowPlacement.Restore(this, SettingsService.Current.Window);
        UpdateMaximized();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || !App.IsInteractive) return;
        var hide = App.ClosesToTray;
        if (!hide && !App.ConfirmClose()) { e.Cancel = true; return; }
        // escondida, a posição já foi guardada quando ela saiu da tela
        if (IsVisible && WindowPlacement.Capture(this) is { } placement)
        {
            SettingsService.Current.Window = placement;
            SettingsService.Save();
        }
        if (!hide) return;
        e.Cancel = true;
        // esconder dentro do próprio fechamento não é permitido
        Dispatcher.BeginInvoke(App.HideToTray);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (App.IsInteractive) SingleInstance.Release();
    }

    // ------------------------------------------------------------------------------------------------ moldura

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximized();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximized() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>Maximizada, a janela passa da tela pela largura da borda de redimensionar; a margem devolve esse pedaço.</summary>
    private void UpdateMaximized()
    {
        var max = WindowState == WindowState.Maximized;
        MaxButton.Content = max ? "\uE923" : "\uE922";
        MaxButton.ToolTip = max ? L.T("Restaurar tamanho") : L.T("Maximizar");
        if (!max) { Root.Margin = new Thickness(0); return; }
        var dpi = VisualTreeHelper.GetDpi(this);
        var px = (uint)Math.Round(dpi.PixelsPerInchX);
        var padded = GetSystemMetricsForDpi(SM_CXPADDEDBORDER, px);
        var x = (GetSystemMetricsForDpi(SM_CXSIZEFRAME, px) + padded) / dpi.DpiScaleX;
        var y = (GetSystemMetricsForDpi(SM_CYSIZEFRAME, px) + padded) / dpi.DpiScaleY;
        Root.Margin = new Thickness(x, y, x, y);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (SingleInstance.IsActivateMessage(msg))
        {
            handled = true;
            if (!IsVisible) Show(); // guardada perto do relógio
            SingleInstance.BringToFront(hwnd);
            // com um diálogo aberto a página não muda por baixo dele
            var index = (int)wParam - 1;
            if (IsWindowEnabled(hwnd) && index >= 0 && Vm.Nav.All.ElementAtOrDefault(index) is { } page) Vm.CurrentKey = page.Key;
            return IntPtr.Zero;
        }
        // o Windows 11 mostra os layouts de encaixe quando o botão maximizar se declara como tal; em troca, os eventos do mouse sobre ele chegam por aqui
        switch (msg)
        {
            case WM_NCHITTEST when IsOverMaxButton(lParam):
                handled = true;
                return new IntPtr(HTMAXBUTTON);
            case WM_NCMOUSEMOVE:
                if ((int)wParam != HTMAXBUTTON) MaxButton.Tag = null;
                else if (MaxButton.Tag is null) MaxButton.Tag = "hover";
                break;
            case WM_NCMOUSELEAVE:
                MaxButton.Tag = null;
                break;
            case WM_NCLBUTTONDOWN or WM_NCLBUTTONDBLCLK when (int)wParam == HTMAXBUTTON:
                MaxButton.Tag = "pressed";
                handled = true;
                break;
            case WM_NCLBUTTONUP when (int)wParam == HTMAXBUTTON:
                var pressed = MaxButton.Tag is "pressed";
                MaxButton.Tag = null;
                handled = true;
                if (pressed) ToggleMaximized();
                break;
        }
        return IntPtr.Zero;
    }

    private bool IsOverMaxButton(IntPtr lParam)
    {
        if (!MaxButton.IsLoaded || PresentationSource.FromVisual(MaxButton) is null) return false;
        var v = lParam.ToInt64();
        var p = MaxButton.PointFromScreen(new Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF)));
        return p.X >= 0 && p.Y >= 0 && p.X < MaxButton.ActualWidth && p.Y < MaxButton.ActualHeight;
    }

    private const int WM_NCHITTEST = 0x84, WM_NCMOUSEMOVE = 0xA0, WM_NCLBUTTONDOWN = 0xA1, WM_NCLBUTTONUP = 0xA2, WM_NCLBUTTONDBLCLK = 0xA3, WM_NCMOUSELEAVE = 0x2A2;
    private const int HTMAXBUTTON = 9, DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int SM_CXSIZEFRAME = 32, SM_CYSIZEFRAME = 33, SM_CXPADDEDBORDER = 92;

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
}

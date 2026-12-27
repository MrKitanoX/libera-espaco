using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace LiberaEspaco.Services;

/// <summary>Posição da janela em pixels da tela, como o Windows guarda (posição "restaurada", mesmo se maximizada).</summary>
public sealed class SavedWindow
{
    public int Left { get; set; }
    public int Top { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }
}

/// <summary>Área de um monitor, em pixels.</summary>
public readonly record struct ScreenArea(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>Lembra tamanho, posição e estado maximizado da janela principal.</summary>
public static class WindowPlacement
{
    /// <summary>Quanto da barra de título precisa estar visível para dar para arrastar a janela.</summary>
    private const int GrabWidth = 160, GrabHeight = 24;

    /// <summary>
    /// Confere se a janela salva ainda pode ser alcançada em algum monitor e limita o tamanho a ele.
    /// Null: não cabe mais em lugar nenhum (monitor desligado, resolução menor); a janela abre no tamanho e lugar padrão.
    /// </summary>
    public static SavedWindow? Fit(SavedWindow? saved, IReadOnlyList<ScreenArea> screens)
    {
        if (saved is null || saved.Width < 200 || saved.Height < 200) return null;
        ScreenArea? best = null;
        var bestVisible = 0L;
        foreach (var s in screens)
        {
            var w = Math.Min((long)saved.Left + saved.Width, s.Right) - Math.Max(saved.Left, s.Left);
            var h = Math.Min((long)saved.Top + GrabHeight, s.Bottom) - Math.Max(saved.Top, s.Top);
            if (w < GrabWidth || h < GrabHeight || w * h <= bestVisible) continue;
            best = s;
            bestVisible = w * h;
        }
        if (best is not { } screen) return null;
        return new SavedWindow
        {
            Left = saved.Left, Top = saved.Top, Maximized = saved.Maximized,
            Width = Math.Min(saved.Width, screen.Width), Height = Math.Min(saved.Height, screen.Height)
        };
    }

    /// <summary>Aplica a posição salva. Chamar com a janela criada e ainda não mostrada (OnSourceInitialized).</summary>
    public static bool Restore(Window window, SavedWindow? saved)
    {
        try
        {
            if (Fit(saved, Screens()) is not { } fit) return false;
            var hwnd = new WindowInteropHelper(window).Handle;
            var p = new WINDOWPLACEMENT
            {
                length = Marshal.SizeOf<WINDOWPLACEMENT>(), showCmd = SW_HIDE,
                normal = new RECT { Left = fit.Left, Top = fit.Top, Right = fit.Left + fit.Width, Bottom = fit.Top + fit.Height }
            };
            // duas vezes: ao mudar para um monitor de outra escala o Windows redimensiona a janela; na segunda ela já está nele
            if (!SetWindowPlacement(hwnd, ref p) || !SetWindowPlacement(hwnd, ref p)) return false;
            if (fit.Maximized) window.WindowState = WindowState.Maximized;
            return true;
        }
        catch (Exception ex) { Log.Warn("Posição da janela não restaurada: " + ex.Message); return false; }
    }

    public static SavedWindow? Capture(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var p = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (hwnd == IntPtr.Zero || !GetWindowPlacement(hwnd, ref p)) return null;
        return new SavedWindow
        {
            Left = p.normal.Left, Top = p.normal.Top, Width = p.normal.Right - p.normal.Left, Height = p.normal.Bottom - p.normal.Top,
            Maximized = p.showCmd == SW_SHOWMAXIMIZED || (p.showCmd == SW_SHOWMINIMIZED && (p.flags & WPF_RESTORETOMAXIMIZED) != 0)
        };
    }

    private static List<ScreenArea> Screens()
    {
        var list = new List<ScreenArea>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, IntPtr _, IntPtr _) =>
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(monitor, ref info)) list.Add(new ScreenArea(info.work.Left, info.work.Top, info.work.Right, info.work.Bottom));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    // ------------------------------------------------------------------------------------------------ Windows

    private const int SW_HIDE = 0, SW_SHOWMINIMIZED = 2, SW_SHOWMAXIMIZED = 3, WPF_RESTORETOMAXIMIZED = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length, flags, showCmd;
        public int minX, minY, maxX, maxY;
        public RECT normal;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT monitor, work; public int flags; }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT placement);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT placement);
}

using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace LiberaEspaco.Native;

/// <summary>
/// Notificação do Windows (balão da área de notificação, que o Windows 10/11 mostra como notificação normal) sem
/// precisar de janela visível: usada ao terminar a limpeza automática.
/// </summary>
public static class TrayNotification
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    private const int NIM_ADD = 0, NIM_DELETE = 2;
    private const int NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_INFO = 0x10;
    private const int NIIF_USER = 0x4, NIIF_LARGE_ICON = 0x20;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ExtractIcon(IntPtr hInst, string file, int index);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    /// <summary>Mostra a notificação e a mantém por alguns segundos (o Windows guarda no Central de Notificações).</summary>
    public static async Task ShowAsync(string title, string text, int seconds = 8)
    {
        using var source = new HwndSource(new HwndSourceParameters("LiberaEspacoNotify") { Width = 0, Height = 0, WindowStyle = 0 });
        var icon = Environment.ProcessPath is { } exe ? ExtractIcon(IntPtr.Zero, exe, 0) : IntPtr.Zero;
        var data = new NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = source.Handle,
            uID = 1,
            uFlags = NIF_ICON | NIF_TIP | NIF_INFO,
            hIcon = icon,
            szTip = "LiberaEspaço",
            szInfoTitle = Trim(title, 63),
            szInfo = Trim(text, 255),
            dwInfoFlags = NIIF_USER | NIIF_LARGE_ICON,
            hBalloonIcon = icon
        };
        try
        {
            if (!Shell_NotifyIcon(NIM_ADD, ref data)) { Services.Log.Warn("Não foi possível mostrar a notificação."); return; }
            await Task.Delay(TimeSpan.FromSeconds(seconds));
        }
        finally
        {
            Shell_NotifyIcon(NIM_DELETE, ref data);
            if (icon != IntPtr.Zero) DestroyIcon(icon);
        }
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}

using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace LiberaEspaco.Native;

/// <summary>Ícone fixo na área de notificação. Volta sozinho quando o Explorer reinicia.</summary>
public sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8000 + 21, WM_CONTEXTMENU = 0x7B, NIN_SELECT = 0x400, NIN_KEYSELECT = 0x401;
    private const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4, NOTIFYICON_VERSION_4 = 4;
    private const int NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;
    private const int NIIF_USER = 0x4, WS_POPUP = unchecked((int)0x80000000), MSGFLT_ALLOW = 1;

    private readonly HwndSource _source;
    private readonly IntPtr _icon;
    private readonly int _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    private string _tip = "";

    public TrayIcon()
    {
        _source = new HwndSource(new HwndSourceParameters("LiberaEspacoTray") { Width = 0, Height = 0, WindowStyle = WS_POPUP });
        _source.AddHook(WndProc);
        // o Explorer roda sem administrador: sem isto, os cliques não chegariam ao programa elevado
        ChangeWindowMessageFilterEx(_source.Handle, CallbackMessage, MSGFLT_ALLOW, IntPtr.Zero);
        ChangeWindowMessageFilterEx(_source.Handle, _taskbarCreated, MSGFLT_ALLOW, IntPtr.Zero);
        if (Environment.ProcessPath is { } exe) ExtractIconExW(exe, 0, IntPtr.Zero, out _icon, 1);
        Add();
    }

    /// <summary>Clique ou Enter no ícone.</summary>
    public event Action? Opened;
    /// <summary>Botão direito ou tecla de menu.</summary>
    public event Action? MenuRequested;

    /// <summary>Falso se o Windows recusou o ícone: aí a janela não pode se esconder, pois não haveria como voltar.</summary>
    public bool IsShown { get; private set; }

    public void SetTip(string text)
    {
        _tip = Trim(text, 127);
        if (!IsShown) { Add(); return; }
        var d = Data(NIF_TIP | NIF_SHOWTIP);
        Shell_NotifyIconW(NIM_MODIFY, ref d);
    }

    public void Notify(string title, string text)
    {
        var d = Data(NIF_INFO);
        (d.szInfoTitle, d.szInfo, d.dwInfoFlags) = (Trim(title, 63), Trim(text, 255), NIIF_USER);
        if (IsShown) Shell_NotifyIconW(NIM_MODIFY, ref d);
    }

    /// <summary>Dá o foco ao programa; sem isso o menu não fecha ao clicar fora dele.</summary>
    public void Focus() => SetForegroundWindow(_source.Handle);

    private void Add()
    {
        var d = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        IsShown = Shell_NotifyIconW(NIM_ADD, ref d);
        if (!IsShown) { Services.Log.Warn("O Windows não aceitou o ícone perto do relógio."); return; }
        d.uTimeoutOrVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIconW(NIM_SETVERSION, ref d);
    }

    private NOTIFYICONDATA Data(int flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = _source.Handle, uID = 1, uFlags = flags, uCallbackMessage = CallbackMessage, hIcon = _icon, szTip = _tip, szInfo = "", szInfoTitle = ""
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == _taskbarCreated && msg != 0) Add();
        else if (msg == CallbackMessage)
        {
            handled = true;
            switch ((int)(lParam.ToInt64() & 0xFFFF))
            {
                case NIN_SELECT or NIN_KEYSELECT: Opened?.Invoke(); break;
                case WM_CONTEXTMENU: MenuRequested?.Invoke(); break;
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (IsShown) { var d = Data(0); Shell_NotifyIconW(NIM_DELETE, ref d); }
        IsShown = false;
        _source.Dispose();
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
    }

    /// <summary>Para o diagnóstico: o Windows conhece o ícone, e o clique com o botão direito chega.</summary>
    internal bool IsKnownToWindows()
    {
        var id = new NOTIFYICONIDENTIFIER { cbSize = Marshal.SizeOf<NOTIFYICONIDENTIFIER>(), hWnd = _source.Handle, uID = 1 };
        return Shell_NotifyIconGetRect(ref id, out _) == 0;
    }
    internal void SimulateRightClick() => SendMessageW(_source.Handle, CallbackMessage, IntPtr.Zero, WM_CONTEXTMENU);

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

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

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONIDENTIFIER { public int cbSize; public IntPtr hWnd; public int uID; public Guid guidItem; }
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(int message, ref NOTIFYICONDATA data);
    [DllImport("shell32.dll")] private static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER id, out RECT rect);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int ExtractIconExW(string file, int index, IntPtr large, out IntPtr small, int count);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, int msg, int action, IntPtr result);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
}

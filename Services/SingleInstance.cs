using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace LiberaEspaco.Services;

/// <summary>
/// Uma janela só por usuário e pasta de dados (a cópia portable tem as próprias configurações e pode abrir ao lado da instalada).
/// Abrir de novo manda a janela existente para a frente. Os modos sem interface não passam por aqui.
/// </summary>
public static class SingleInstance
{
    private static Mutex? _mutex;
    private static readonly string Id = BuildId(CurrentUserSid(), Log.DataRoot);
    private static readonly int ActivateMessage = RegisterWindowMessage("LiberaEspaco.Ativar." + Id);

    public static string BuildId(string userSid, string dataRoot)
    {
        var text = userSid + "|" + Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot)).ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..24];
    }

    /// <summary>True se esta é a primeira. Em caso de erro inesperado também abre: melhor duas janelas do que nenhuma.</summary>
    public static bool TryAcquire()
    {
        try
        {
            var mutex = new Mutex(false, @"Local\LiberaEspaco." + Id, out var created);
            if (created) { _mutex = mutex; return true; }
            mutex.Dispose();
            return false;
        }
        catch (UnauthorizedAccessException) { return false; } // existe e foi criado por um processo elevado
        catch (Exception ex) { Log.Warn("Verificação de instância única falhou: " + ex.Message); return true; }
    }

    /// <summary>Libera o lugar para outra cópia (ao fechar e antes de reiniciar).</summary>
    public static void Release()
    {
        _mutex?.Dispose();
        _mutex = null;
    }

    /// <summary>Pede à janela já aberta que venha para a frente. pageIndex: posição da página no menu, ou -1.</summary>
    public static void SignalExisting(int pageIndex)
    {
        AllowSetForegroundWindow(ASFW_ANY);
        PostMessage(HWND_BROADCAST, ActivateMessage, new IntPtr(pageIndex + 1), IntPtr.Zero);
    }

    /// <summary>Aceita o pedido mesmo vindo de um processo sem administrador.</summary>
    public static void Listen(IntPtr hwnd) => ChangeWindowMessageFilterEx(hwnd, ActivateMessage, MSGFLT_ALLOW, IntPtr.Zero);

    public static bool IsActivateMessage(int msg) => ActivateMessage != 0 && msg == ActivateMessage;

    /// <summary>Traz a janela, ou o diálogo aberto por cima dela, para a frente.</summary>
    public static void BringToFront(IntPtr hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        SetForegroundWindow(GetLastActivePopup(hwnd));
    }

    private static string CurrentUserSid()
    {
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            return user.User?.Value ?? Environment.UserName;
        }
        catch { return Environment.UserName; }
    }

    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);
    private const int ASFW_ANY = -1, MSGFLT_ALLOW = 1, SW_RESTORE = 9;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterWindowMessageW")] private static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, int msg, int action, IntPtr result);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
}

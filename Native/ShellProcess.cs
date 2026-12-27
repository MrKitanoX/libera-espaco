using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using LiberaEspaco.Services;
using Microsoft.Win32;

namespace LiberaEspaco.Native;

public enum ShellRestartResult { Ok, Elevated, NotClosed, Missing }

/// <summary>
/// Reinicia o Explorador sem deixá-lo com privilégios de administrador (o LiberaEspaço roda elevado e o filho herdaria isso).
/// Sem trabalho no intervalo, quem o abre de novo é o Winlogon (AutoRestartShell), com o usuário e o nível corretos.
/// Se ele não abrir, ou se for preciso manter o Explorador fechado por um instante, usa uma cópia do token do Explorador
/// original, guardada antes de encerrar.
/// </summary>
public static class ShellProcess
{
    // o Winlogon só reabre o shell se o código de saída não for 1
    private const int ExitLetWinlogonRestart = -1, ExitStayClosed = 1;

    private static string ExplorerPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    /// <summary>PID do Explorador que desenha a área de trabalho desta sessão, ou 0.</summary>
    public static int Pid()
    {
        var w = GetShellWindow();
        if (w == IntPtr.Zero) return 0;
        GetWindowThreadProcessId(w, out var pid);
        return (int)pid;
    }

    /// <summary>O app está na mesma conta da área de trabalho? (Num usuário comum, o UAC abre o app com outra conta.)</summary>
    public static bool IsCurrentUser()
    {
        var token = OpenToken(Pid(), TokenQuery);
        if (token == IntPtr.Zero) return true;
        try
        {
            using var shell = new WindowsIdentity(token);
            using var me = WindowsIdentity.GetCurrent();
            return shell.User == me.User;
        }
        catch (Exception ex) { Log.Warn("Conta do Explorador: " + ex.Message); return true; }
        finally { CloseHandle(token); }
    }

    /// <summary>null se não der para saber.</summary>
    public static bool? IsElevated(int pid)
    {
        var token = OpenToken(pid, TokenQuery);
        if (token == IntPtr.Zero) return null;
        try { return GetTokenInformation(token, TokenElevation, out var elevated, sizeof(int), out _) ? elevated != 0 : null; }
        finally { CloseHandle(token); }
    }

    public static bool AutoRestartEnabled()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon");
            return k?.GetValue("AutoRestartShell") is not int v || v != 0;
        }
        catch { return true; }
    }

    /// <summary>Encerra e reabre. whileClosed roda com o Explorador fechado; mesmo que falhe, o Explorador volta.</summary>
    public static ShellRestartResult Restart(Action? whileClosed)
    {
        var shell = Pid();
        var wasElevated = shell != 0 && IsElevated(shell) == true;
        var token = DuplicateToken(shell);
        try
        {
            var closed = false;
            try
            {
                closed = KillAll(shell, whileClosed is null ? ExitLetWinlogonRestart : ExitStayClosed);
                if (!closed) return ShellRestartResult.NotClosed;
                whileClosed?.Invoke();
            }
            finally
            {
                // fechado ou não, sai daqui com um Explorador aberto
                if (closed && whileClosed is null && AutoRestartEnabled()) WaitForShell(TimeSpan.FromSeconds(10));
                if (Pid() == 0) Start(token);
                WaitForShell(TimeSpan.FromSeconds(20));
            }
            var now = Pid();
            if (now == 0) return ShellRestartResult.Missing;
            return !wasElevated && IsElevated(now) == true ? ShellRestartResult.Elevated : ShellRestartResult.Ok;
        }
        finally { if (token != IntPtr.Zero) CloseHandle(token); }
    }

    /// <summary>false se o shell continuou aberto.</summary>
    private static bool KillAll(int shell, int exitCode)
    {
        using var me = Process.GetCurrentProcess();
        // o shell por último, para o Winlogon não reabrir enquanto ainda há janelas antigas
        foreach (var p in Process.GetProcessesByName("explorer").OrderBy(p => p.Id == shell))
        {
            try
            {
                if (p.SessionId != me.SessionId) continue;
                if (!TerminateProcess(p.Handle, exitCode)) throw new Win32Exception();
                p.WaitForExit(5000);
            }
            catch (Exception ex) { Log.Warn("Explorador " + p.Id + " não foi encerrado: " + ex.Message); }
            finally { p.Dispose(); }
        }
        // a janela do shell some logo depois do processo
        for (var i = 0; i < 20 && shell != 0 && Pid() == shell; i++) Thread.Sleep(50);
        return shell == 0 || Pid() != shell;
    }

    private static void WaitForShell(TimeSpan limit)
    {
        var sw = Stopwatch.StartNew();
        while (Pid() == 0 && sw.Elapsed < limit) Thread.Sleep(200);
    }

    private static void Start(IntPtr token)
    {
        if (token != IntPtr.Zero && ViewModels.MainViewModel.IsElevated)
        {
            var env = IntPtr.Zero;
            try
            {
                var haveEnv = CreateEnvironmentBlock(out env, token, false);
                var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), lpDesktop = @"winsta0\default" };
                if (CreateProcessWithTokenW(token, 0, ExplorerPath, null, haveEnv ? CreateUnicodeEnvironment : 0, env, Path.GetDirectoryName(ExplorerPath), ref si, out var pi))
                {
                    CloseHandle(pi.hProcess);
                    CloseHandle(pi.hThread);
                    return;
                }
                Log.Warn("Explorador com o token original falhou: " + new Win32Exception().Message);
            }
            finally { if (env != IntPtr.Zero) DestroyEnvironmentBlock(env); }
        }
        // último recurso: melhor um Explorador aberto por nós do que nenhum (o resultado avisa se ele ficou elevado)
        using var p = Process.Start(new ProcessStartInfo(ExplorerPath) { UseShellExecute = false });
    }

    private static IntPtr OpenToken(int pid, uint access)
    {
        if (pid == 0) return IntPtr.Zero;
        var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == IntPtr.Zero) return IntPtr.Zero;
        try { return OpenProcessToken(process, access, out var token) ? token : IntPtr.Zero; }
        finally { CloseHandle(process); }
    }

    private static IntPtr DuplicateToken(int pid)
    {
        var token = OpenToken(pid, TokenQuery | TokenDuplicate);
        if (token == IntPtr.Zero) return IntPtr.Zero;
        try { return DuplicateTokenEx(token, MaximumAllowed, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out var copy) ? copy : IntPtr.Zero; }
        finally { CloseHandle(token); }
    }

    private const uint TokenDuplicate = 0x2, TokenQuery = 0x8, MaximumAllowed = 0x02000000, ProcessQueryLimitedInformation = 0x1000, CreateUnicodeEnvironment = 0x400;
    private const int SecurityImpersonation = 2, TokenPrimary = 1, TokenElevation = 20;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(IntPtr process, int exitCode);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int needed);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int level, int type, out IntPtr copy);
    [DllImport("userenv.dll", SetLastError = true)] private static extern bool CreateEnvironmentBlock(out IntPtr env, IntPtr token, bool inherit);
    [DllImport("userenv.dll")] private static extern bool DestroyEnvironmentBlock(IntPtr env);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessWithTokenW(IntPtr token, uint logonFlags, string app, string? commandLine, uint flags, IntPtr env, string? cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
}

/// <summary>Para uma ferramenta de console como o Ctrl+C faria, para ela desfazer o que precisar. Só encerra à força se não obedecer.</summary>
public static class ConsoleInterrupt
{
    private static readonly object Gate = new();

    /// <summary>"Ignorar Ctrl+C" é herdado por processos filhos: sem isto, um app aberto por um script passaria isso adiante.</summary>
    public static void AllowInChildren() => SetConsoleCtrlHandler(IntPtr.Zero, false);

    /// <summary>Devolve true se o processo parou sozinho depois do Ctrl+C.</summary>
    public static bool Stop(Process p, TimeSpan grace)
    {
        lock (Gate)
        {
            var graceful = false;
            // o processo filho tem um console oculto próprio (CreateNoWindow); o app não tem nenhum, então pode entrar nele
            if (!p.HasExited && AttachConsole(p.Id))
            {
                SetConsoleCtrlHandler(IntPtr.Zero, true);
                try { graceful = GenerateConsoleCtrlEvent(0, 0) && p.WaitForExit(grace); }
                finally
                {
                    FreeConsole();
                    SetConsoleCtrlHandler(IntPtr.Zero, false);
                }
            }
            if (p.HasExited) return graceful;
            try { p.Kill(true); p.WaitForExit(5000); }
            catch (Exception ex) { Log.Warn("Processo " + p.Id + " não foi encerrado: " + ex.Message); }
            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AttachConsole(int pid);
    [DllImport("kernel32.dll")] private static extern bool FreeConsole();
    [DllImport("kernel32.dll")] private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32.dll")] private static extern bool GenerateConsoleCtrlEvent(uint evt, uint group);
}

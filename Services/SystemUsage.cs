using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media;
using LiberaEspaco.Native;

namespace LiberaEspaco.Services;

public sealed record MemoryUsage(long Used, long Total)
{
    public double Percent => Total > 0 ? Used * 100.0 / Total : 0;
}

/// <summary>Um programa e a soma do que os processos dele usam: bytes, bytes por segundo ou porcentagem, conforme a lista.</summary>
public sealed record ProgramUsage(string Exe, int Count, double Amount, int MainPid);

/// <summary>CPU, memória e lista de processos, por APIs nativas e sem privilégios.</summary>
public sealed class SystemUsage
{
    private (long Idle, long Total)? _last;

    /// <summary>Uso da CPU desde a leitura anterior, ou null na primeira.</summary>
    public double? ReadCpu()
    {
        if (!SystemInfoNative.GetSystemTimes(out var idle, out var kernel, out var user)) return null;
        var now = (idle, kernel + user); // o tempo de kernel já inclui o ocioso
        var pct = _last is { } l ? CpuPercent(l, now) : null;
        _last = now;
        return pct;
    }

    internal static double? CpuPercent((long Idle, long Total) before, (long Idle, long Total) now)
    {
        var total = now.Total - before.Total;
        return total <= 0 ? null : Math.Clamp(100.0 * (total - (now.Idle - before.Idle)) / total, 0, 100);
    }

    public static MemoryUsage? ReadMemory()
    {
        var m = new SystemInfoNative.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<SystemInfoNative.MEMORYSTATUSEX>() };
        return SystemInfoNative.GlobalMemoryStatusEx(ref m) ? new((long)(m.ullTotalPhys - m.ullAvailPhys), (long)m.ullTotalPhys) : null;
    }

    /// <summary>Os maiores valores, somados por nome de programa.</summary>
    internal static IReadOnlyList<ProgramUsage> Group(IEnumerable<(int Pid, string Name, double Amount)> processes, int count)
        => processes.Where(p => p.Amount > 0 && !IsSystem(p.Pid, p.Name))
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProgramUsage(g.Key, g.Count(), g.Sum(p => p.Amount), g.MaxBy(p => p.Amount).Pid))
            .OrderByDescending(p => p.Amount).ThenBy(p => p.Exe, StringComparer.OrdinalIgnoreCase)
            .Take(count).ToList();

    /// <summary>Partes do próprio Windows sem executável (memória comprimida, registro) não são programas.</summary>
    private static bool IsSystem(int pid, string name)
        => pid is 0 or 4 || name.Length == 0 || name is "Memory Compression" or "Registry" or "Secure System" or "MemCompression";

    internal static List<ProcessSample> ReadProcesses()
    {
        const int processInformation = 5, lengthMismatch = unchecked((int)0xC0000004);
        var size = 1 << 20;
        while (true)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var status = SystemInfoNative.NtQuerySystemInformation(processInformation, buffer, size, out var needed);
                if (status == lengthMismatch && size < 64 << 20) { size = Math.Max(size * 2, needed + (64 << 10)); continue; }
                if (status != 0) throw new InvalidOperationException("NtQuerySystemInformation 0x" + status.ToString("X8"));
                // SYSTEM_PROCESS_INFORMATION de 64 bits: memória privada em 8 (a mesma do Gerenciador de Tarefas), abertura em 32,
                // CPU de usuário e de kernel em 40 e 48, nome em 56 (UNICODE_STRING), PID em 80, bytes lidos e gravados em 232 e 240
                var list = new List<ProcessSample>();
                for (var p = buffer; ;)
                {
                    var chars = Marshal.ReadInt16(p, 56) / 2;
                    var text = Marshal.ReadIntPtr(p, 64);
                    list.Add(new((int)Marshal.ReadInt64(p, 80), text == IntPtr.Zero || chars <= 0 ? "" : Marshal.PtrToStringUni(text, chars), Marshal.ReadInt64(p, 8),
                        Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48), Marshal.ReadInt64(p, 232) + Marshal.ReadInt64(p, 240), Marshal.ReadInt64(p, 32)));
                    var next = Marshal.ReadInt32(p);
                    if (next == 0) return list;
                    p += next;
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    // ------------------------------------------------------------------------------------------------ nome e ícone

    private static readonly ConcurrentDictionary<string, (string Name, ImageSource? Icon)> Details = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Nome amigável e ícone do executável, guardados por programa. Sem acesso ao processo, vale o nome do arquivo.</summary>
    public static (string Name, ImageSource? Icon) Describe(ProgramUsage p) => Details.GetOrAdd(p.Exe, _ =>
    {
        if (p.Exe.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase)) return (L.T("Serviços do Windows"), null);
        var name = p.Exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p.Exe[..^4] : p.Exe;
        try
        {
            var path = ProcessPath(p.MainPid);
            if (path is null) return (name, null);
            var description = (FileVersionInfo.GetVersionInfo(path).FileDescription ?? "").Trim();
            return (description.Length > 1 ? description : name, IconExtractor.GetFileIcon(path));
        }
        catch { return (name, null); }
    });

    /// <summary>Executável de cada processo que este usuário consegue consultar.</summary>
    public static List<string> RunningPaths()
        => ReadProcesses().Select(p => p.Pid).Where(pid => pid > 4).Select(ProcessPath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static string? ProcessPath(int pid)
    {
        var h = SystemInfoNative.OpenProcess(SystemInfoNative.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var buf = new char[1024];
            var n = (uint)buf.Length;
            return SystemInfoNative.QueryFullProcessImageNameW(h, 0, buf, ref n) ? new string(buf, 0, (int)n) : null;
        }
        finally { NativeMethods.CloseHandle(h); }
    }
}

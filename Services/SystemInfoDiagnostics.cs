using System.Diagnostics;
using System.Text;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

/// <summary>--diag system: imprime a ficha, os avisos e uma leitura do uso.</summary>
public static class SystemInfoDiagnostics
{
    public static async Task RunAsync(string[] args, StringBuilder sb)
    {
        var sw = Stopwatch.StartNew();
        var fast = SystemInfoService.ReadFast();
        var fastMs = sw.ElapsedMilliseconds;
        var report = await SystemInfoService.CompleteAsync(fast);
        var totalMs = sw.ElapsedMilliseconds;
        var text = report.ToText(SystemInfoService.Uptime);
        sb.AppendLine(text);
        sb.AppendLine("== avisos");
        foreach (var a in report.Advices(SystemInfoService.Uptime)) sb.AppendLine((a.IsWarn ? "! " : "i ") + a.Text);
        foreach (var m in report.Monitors) sb.AppendLine("maior taxa de " + m.Name + ": " + m.MaxHz + " Hz");
        sb.AppendLine("== uso");
        var usage = new SystemUsage();
        usage.ReadCpu();
        await Task.Delay(1000);
        sb.AppendLine("CPU: " + (usage.ReadCpu()?.ToString("0") ?? "?") + "%");
        if (SystemUsage.ReadMemory() is { } mem) sb.AppendLine("memória: " + Format.Bytes(mem.Used) + " de " + Format.Bytes(mem.Total));
        sw.Restart();
        var top = SystemUsage.TopPrograms(8);
        var listMs = sw.Elapsed.TotalMilliseconds;
        foreach (var p in top) sb.AppendLine("  " + Format.Bytes(p.Bytes).PadLeft(10) + "  " + SystemUsage.Describe(p).Name + " (" + p.Exe + ", " + p.Count + ")");
        sb.AppendLine("== tempos: ficha " + fastMs + " ms, completa " + totalMs + " ms, lista de programas " + listMs.ToString("0.0") + " ms");
        sb.AppendLine("contém o nome do PC ou do usuário: "
                      + (text.Contains(Environment.MachineName, StringComparison.OrdinalIgnoreCase) || text.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase)));
    }
}

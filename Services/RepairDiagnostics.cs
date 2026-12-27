using System.Text;
using LiberaEspaco.Native;

namespace LiberaEspaco.Services;

/// <summary>--diag repair: lista as ferramentas e os comandos que seriam rodados. Não roda nenhum.</summary>
public static class RepairDiagnostics
{
    public static Task RunAsync(string[] args, StringBuilder sb)
    {
        sb.AppendLine("administrador: " + ViewModels.MainViewModel.IsElevated + " | bateria: " + RepairService.HasBattery());
        var shell = ShellProcess.Pid();
        sb.AppendLine("Explorador: PID " + shell + " | elevado: " + (ShellProcess.IsElevated(shell)?.ToString() ?? "não informado")
                      + " | mesma conta: " + ShellProcess.IsCurrentUser() + " | AutoRestartShell: " + ShellProcess.AutoRestartEnabled());
        sb.AppendLine("IP fixo em: " + (RepairService.StaticIpAdapters() is { Count: > 0 } a ? string.Join(", ", a) : "nenhuma conexão"));
        foreach (var g in RepairService.Tools().GroupBy(t => t.Group))
        {
            sb.AppendLine("== " + g.Key);
            foreach (var t in g)
            {
                sb.AppendLine("  " + t.Name + " | " + t.Time + (t.RequiresAdmin ? " | admin" : "") + (t.NeedsRestart ? " | reiniciar" : ""));
                foreach (var drive in t.PerDrive ? RepairService.DrivesFor(t.Id) : [""])
                    foreach (var c in RepairService.Commands(t.Id, drive, "relatorio.html"))
                        sb.AppendLine("      " + c + (File.Exists(c.FullPath) ? "" : "  (NÃO EXISTE)"));
                if (t.Id is RepairToolId.RestartExplorer) sb.AppendLine("      encerra explorer.exe; o Winlogon reabre");
                if (t.Id is RepairToolId.IconCache) sb.AppendLine("      encerra explorer.exe; apaga iconcache_*.db, thumbcache_*.db e IconCache.db; reabre com o token original");
                if (t.Id is RepairToolId.PrintQueue) sb.AppendLine("      entre os dois últimos: apaga *.spl e *.shd da pasta da fila");
            }
        }
        return Task.CompletedTask;
    }
}

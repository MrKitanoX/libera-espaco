using System.Text;

namespace LiberaEspaco.Services;

/// <summary>--diag diskhealth: tudo o que foi lido dos discos, com a resposta de cada consulta.</summary>
public static class DiskHealthDiagnostics
{
    public static async Task RunAsync(string[] args, StringBuilder sb)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var disks = await DiskHealthService.ReadAsync();
        sb.AppendLine(disks.Count + " discos, " + sw.Elapsed.TotalSeconds.ToString("0.0") + " s, administrador: " + DiskHealthService.IsElevated);
        sb.AppendLine(DiskHealthService.BuildReport(disks, DiskHealthService.IsElevated));
        foreach (var d in disks)
        {
            sb.AppendLine("== disco " + d.Number + " | barramento " + d.BusType + " | setor " + d.SectorSize);
            foreach (var t in d.Trace) sb.AppendLine("  " + t);
            sb.AppendLine("  limites de temperatura: " + (d.TemperatureInfo?.ToString() ?? "-"));
            sb.AppendLine("  NVMe: " + (d.Nvme?.ToString() ?? "-"));
            sb.AppendLine("  estatísticas ATA: " + (d.Statistics?.ToString() ?? "-"));
            sb.AppendLine("  prevê falha: " + (d.FailurePredicted?.ToString() ?? "-"));
            sb.AppendLine("  Windows: " + (d.Windows is { } w ? w + " op=" + string.Join(",", w.OperationalStatus) : "-"));
        }
        var alerts = await DiskHealthService.GetAlertsAsync();
        sb.AppendLine("alertas: " + alerts.Count);
        foreach (var a in alerts) sb.AppendLine("  " + a.State + " | " + a.Name + " | " + a.Reason);
    }
}

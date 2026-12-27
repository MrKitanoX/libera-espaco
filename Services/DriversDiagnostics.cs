using System.Text;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

/// <summary>--diag drivers [inf]: lista todos os pacotes e o motivo de oferecer ou não. Só leitura. "inf" força a leitura alternativa.</summary>
public static class DriversDiagnostics
{
    public static async Task RunAsync(string[] args, StringBuilder sb)
    {
        var scan = await DriverStoreService.ScanAsync(forceFallback: Diagnostics.Arg(args, 0).Equals("inf", StringComparison.OrdinalIgnoreCase));
        var offered = scan.Decisions.Where(d => d.IsOffered).ToList();
        sb.AppendLine(scan.Decisions.Count + " pacotes (fonte: " + scan.Source + "), " + offered.Count + " oferecidos, " + Format.Bytes(offered.Sum(d => d.Package.SizeBytes ?? 0)));
        sb.AppendLine("registro lido: " + scan.Usage.RegistryChecked + ", dispositivos lidos: " + scan.Usage.DevicesChecked + ", INFs em uso: " + scan.Usage.InstalledInfs.Count);
        foreach (var d in scan.Decisions.OrderByDescending(d => d.IsOffered).ThenBy(d => d.Package.OriginalName, StringComparer.OrdinalIgnoreCase))
        {
            var p = d.Package;
            sb.AppendLine("[" + (d.IsRecommended ? "x" : d.IsOffered ? " " : "-") + "] " + p.PublishedName + " | " + p.OriginalName + " | " + p.Provider + " | " + p.ClassName + " | "
                          + p.Date?.ToString("yyyy-MM-dd") + " " + p.Version + " | " + (p.SizeBytes is { } s ? Format.Bytes(s) : "tamanho não informado")
                          + "\n      " + d.Reason + (d.Kept is { } k ? ", fica " + k.PublishedName + " " + k.Version : "") + (d.Doubts.Count > 0 ? ", dúvidas: " + string.Join(", ", d.Doubts) : ""));
        }
    }
}

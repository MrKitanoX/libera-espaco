using System.Text;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

/// <summary>--diag history: amostras gravadas e tendência de cada unidade. Só lê, não grava amostra nova.</summary>
public static class SpaceHistoryDiagnostics
{
    public static Task RunAsync(string[] args, StringBuilder sb)
    {
        sb.AppendLine("arquivo: " + SpaceHistoryService.FilePath + (File.Exists(SpaceHistoryService.FilePath) ? "" : " (não existe)"));
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            sb.AppendLine("agora: " + d.Name + " " + SpaceHistoryService.VolumeId(d.Name) + " | " + d.AvailableFreeSpace + " livres de " + d.TotalSize);

        var history = SpaceHistoryService.Load();
        if (history is null) { sb.AppendLine("arquivo existe, mas não pôde ser lido"); return Task.CompletedTask; }
        foreach (var v in history)
        {
            sb.AppendLine("== " + v.Name + " " + v.Id + " | " + v.Samples.Count + " amostras");
            foreach (var s in v.Samples)
                sb.AppendLine("  " + s.Date.ToString("yyyy-MM-dd") + "  " + Format.Bytes(s.Free).PadLeft(10) + " livres de " + Format.Bytes(s.Total));
            var known = v.Samples.Where(s => s.Date <= DateOnly.FromDateTime(DateTime.Now)).ToList();
            var change = SpaceTrend.ChangeText(SpaceTrend.Compare(known));
            var forecast = SpaceTrend.ForecastText(SpaceTrend.DaysUntilFull(known));
            sb.AppendLine("  variação: " + (change.Length > 0 ? change : "sem dados suficientes"));
            sb.AppendLine("  previsão: " + (forecast.Length > 0 ? forecast : "sem tendência firme"));
        }
        return Task.CompletedTask;
    }
}

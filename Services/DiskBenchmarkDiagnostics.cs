using System.Diagnostics;
using System.Text;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

/// <summary>--diag diskbench [letra] [MB]: sem letra, só lista as unidades.</summary>
public static class DiskBenchmarkDiagnostics
{
    public static async Task RunAsync(string[] args, StringBuilder sb)
    {
        var letter = Diagnostics.Arg(args, 0);
        var mb = int.TryParse(Diagnostics.Arg(args, 1), out var v) ? Math.Clamp(v, DiskBenchmarkService.MinMB, DiskBenchmarkService.MaxMB) : DiskBenchmarkService.DefaultMB;
        if (letter.Length == 0)
        {
            foreach (var d in await Task.Run(DiskBenchmarkService.ListDrives))
                sb.AppendLine(d.Text + " | " + d.Type + " | livre " + Format.Bytes(d.Free) + " | série " + d.Serial.ToString("X8") + " | " + (DiskBenchmarkService.Blocker(d, mb) ?? "pode testar"));
            return;
        }
        var clock = Stopwatch.StartNew();
        try
        {
            var r = await DiskBenchmarkService.RunAsync(letter, mb, null, CancellationToken.None);
            DiskBenchmarkStore.Save(r);
            sb.AppendLine(r.Root + " arquivo de " + r.FileMB + " MB, " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s");
            sb.AppendLine("sequencial leitura:  " + DiskBenchmarkService.SpeedText(r.SequentialRead) + " | " + DiskBenchmarkService.IopsText(r.SequentialRead));
            sb.AppendLine("sequencial gravação: " + DiskBenchmarkService.SpeedText(r.SequentialWrite) + " | " + DiskBenchmarkService.IopsText(r.SequentialWrite));
            sb.AppendLine("4K leitura:          " + DiskBenchmarkService.SpeedText(r.RandomRead) + " | " + DiskBenchmarkService.IopsText(r.RandomRead));
            sb.AppendLine("4K gravação:         " + DiskBenchmarkService.SpeedText(r.RandomWrite) + " | " + DiskBenchmarkService.IopsText(r.RandomWrite));
            sb.AppendLine(DiskBenchmarkService.Interpret(r));
        }
        catch (DiskBenchmarkException ex) { sb.AppendLine("ERRO: " + ex.Message); }
        if (DiskBenchmarkService.NormalizeRoot(letter) is { } root)
            sb.AppendLine("pasta do teste ainda existe: " + Directory.Exists(Path.Combine(root, DiskBenchmarkService.FolderName)));
    }
}

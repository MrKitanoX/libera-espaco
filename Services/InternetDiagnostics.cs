using System.Diagnostics;
using System.Text;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

/// <summary>--diag speedtest: roda o teste de verdade. "--diag speedtest link" só mostra o adaptador, sem usar a rede.</summary>
public static class InternetDiagnostics
{
    public static async Task RunAsync(string[] args, StringBuilder sb)
    {
        var link = ConnectionInfoService.GetCurrent();
        sb.AppendLine(link is null ? "adaptador: não identificado" : "adaptador: " + link.Kind + " | " + link.Name + " | " + link.Adapter + " | " + SpeedTestMath.FormatLink(link.LinkMbps));
        if (Diagnostics.Arg(args, 0) == "link") return;

        var live = new List<string>();
        var sw = Stopwatch.StartNew();
        double next = 0;
        var progress = new InlineProgress(p =>
        {
            if (sw.Elapsed.TotalSeconds < next) return;
            next = sw.Elapsed.TotalSeconds + 1;
            live.Add("  " + sw.Elapsed.TotalSeconds.ToString("0.0").PadLeft(5) + " s  " + p.Phase + "  " + (p.Value?.ToString("0.0") ?? "–") + "  (" + p.Percent.ToString("0") + "%)");
        });
        var allocated = GC.GetTotalAllocatedBytes();
        try
        {
            var r = await new SpeedTestService().RunAsync(progress, CancellationToken.None);
            foreach (var l in live) sb.AppendLine(l);
            sb.AppendLine("download: " + SpeedTestMath.FormatMbps(r.DownloadMbps) + " Mbps");
            sb.AppendLine("upload: " + SpeedTestMath.FormatMbps(r.UploadMbps) + " Mbps");
            sb.AppendLine("ping: " + SpeedTestMath.FormatMs(r.PingMs) + " ms, oscilação " + SpeedTestMath.FormatMs(r.JitterMs) + " ms, com a rede ocupada " + SpeedTestMath.FormatMs(r.LoadedPingMs) + " ms");
            sb.AppendLine("dados usados: " + Format.Bytes(r.BytesUsed) + " em " + sw.Elapsed.TotalSeconds.ToString("0.0") + " s");
        }
        catch (SpeedTestException ex)
        {
            foreach (var l in live) sb.AppendLine(l);
            sb.AppendLine("FALHA: " + ex.Message + (ex.InnerException is null ? "" : " | " + ex.InnerException.Message));
        }
        sb.AppendLine("memória alocada: " + Format.Bytes(GC.GetTotalAllocatedBytes() - allocated) + ", pico do processo " + Format.Bytes(Process.GetCurrentProcess().PeakWorkingSet64));
    }

    private sealed class InlineProgress(Action<SpeedProgress> report) : IProgress<SpeedProgress>
    {
        public void Report(SpeedProgress value) => report(value);
    }
}

using System.Text;

namespace LiberaEspaco.Services;

/// <summary>--diag dns: mostra o DNS atual e o tempo de cada servidor. Não muda nada.</summary>
public static class DnsDiagnostics
{
    public static async Task RunAsync(StringBuilder sb)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var data = await ConnectionCheck.MeasureAsync(CancellationToken.None);
        sb.AppendLine(data + " em " + sw.ElapsedMilliseconds + " ms");
        sb.AppendLine("conclusão: " + ConnectionCheck.Judge(data).Title);
        var s = DnsService.Read();
        if (s is null) { sb.AppendLine("sem conexão"); return; }
        var providers = DnsService.Providers();
        sb.AppendLine("adaptador: " + s.AdapterName + " | IPv4 " + s.Index4 + " | IPv6 " + s.Index6 + " | DHCP " + s.Dhcp4 + " | rota IPv6 " + s.HasV6Route);
        sb.AppendLine("manual: " + string.Join(", ", s.Manual4.Concat(s.Manual6)) + " | automático: " + string.Join(", ", s.Automatic) + " | em uso: " + string.Join(", ", s.InUse));
        sb.AppendLine("serviço: " + (DnsService.Identify(providers, s)?.Name ?? "outro"));
        var servers = s.Automatic.Concat(providers.SelectMany(p => p.V4)).Distinct().ToList();
        var times = await Task.WhenAll(servers.Select(x => DnsService.MeasureAsync(x, 7, CancellationToken.None)));
        for (var i = 0; i < servers.Count; i++) sb.AppendLine("  " + servers[i].PadRight(18) + (times[i]?.ToString("0.0") ?? "sem resposta"));
    }
}

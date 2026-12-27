using System.Net.Http;

namespace LiberaEspaco.Services;

/// <summary>
/// Servidores públicos do LibreSpeed (projeto aberto), usados quando a Cloudflare recusa o teste. Nenhum fica no Brasil: daqui, o ping
/// sai mais alto e links muito rápidos podem medir menos.
/// </summary>
public static class BackupSpeedServers
{
    private sealed record Entry(string Host, string City, string Company);

    private static readonly Entry[] All =
    [
        new("atl.speedtest.clouvider.net", "Atlanta", "Clouvider"), new("nyc.speedtest.clouvider.net", "Nova York", "Clouvider"),
        new("la.speedtest.clouvider.net", "Los Angeles", "Clouvider"), new("fra.speedtest.clouvider.net", "Frankfurt", "Clouvider"),
        new("lon.speedtest.clouvider.net", "Londres", "Clouvider"), new("chispeed.sharktech.net", "Chicago", "Sharktech"),
    ];

    /// <summary>O servidor que responde mais rápido agora, ou null se nenhum responder.</summary>
    public static async Task<SpeedTestOptions?> FindAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LiberaEspaco-SpeedTest");
        var e = await FastestAsync(http, All, ct);
        ct.ThrowIfCancellationRequested();
        return e is null ? null : new SpeedTestOptions
        {
            BaseUri = new Uri("https://" + e.Host + "/backend/"), Server = L.T(e.City) + " (" + e.Company + ")",
            PingPath = "empty.php", DownloadPath = "garbage.php?ckSize=100", UploadPath = "empty.php",
            UploadRequestBytes = 4_000_000, // acima disso o servidor recusa
            // servidor longe: mais conexões, e elas demoram mais para chegar à velocidade máxima
            DownloadConnections = 16, UploadConnections = 16, WarmupSeconds = 2.5, MinWindowSeconds = 2
        };
    }

    private static async Task<Entry?> FastestAsync(HttpClient http, Entry[] list, CancellationToken ct)
    {
        var pending = list.Select(e => ProbeAsync(http, e, ct)).ToList();
        while (pending.Count > 0)
        {
            var done = await Task.WhenAny(pending);
            pending.Remove(done);
            if (await done is { } found) return found;
        }
        return null;
    }

    private static async Task<Entry?> ProbeAsync(HttpClient http, Entry e, CancellationToken ct)
    {
        try
        {
            using var resp = await http.GetAsync("https://" + e.Host + "/backend/empty.php", HttpCompletionOption.ResponseHeadersRead, ct);
            return resp.IsSuccessStatusCode ? e : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or ObjectDisposedException) { return null; }
    }
}

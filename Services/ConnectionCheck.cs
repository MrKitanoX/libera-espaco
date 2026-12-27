using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

public enum CheckState { Ok, Warn, Bad, Unknown }

/// <summary>Uma parada no caminho até os sites.</summary>
public sealed record CheckStep(string Name, CheckState State, string Detail);

/// <summary>Conclusão em uma frase, o que fazer e as paradas do caminho.</summary>
public sealed record CheckReport(CheckState State, string Title, string Advice, IReadOnlyList<CheckStep> Steps);

public sealed record PingStats(int Sent, int Received, double AverageMs)
{
    public bool Answers => Received > 0;
    /// <summary>Uma resposta perdida acontece; duas já não são acaso.</summary>
    public bool Unstable => Received > 0 && Sent - Received >= 2;
    public double LossPercent => Sent == 0 ? 0 : 100.0 * (Sent - Received) / Sent;
}

public enum SiteResult { Ok, LoginPage, Failed }

/// <summary>O que foi medido. null = não havia o que testar.</summary>
public sealed record CheckData(ConnectionKind Kind, bool Connected, bool HasGateway, PingStats? Router, double? ProviderMs, PingStats? Internet, bool Tcp, double? DnsMs, SiteResult Site);

/// <summary>Testa o caminho por partes (roteador, provedor, internet, DNS, sites) para dizer onde está o problema. Não muda nada no PC.</summary>
public static class ConnectionCheck
{
    private const int Pings = 20;
    private static readonly string[] Targets = ["1.1.1.1", "8.8.8.8"];
    private const string PortalUrl = "http://cp.cloudflare.com/generate_204"; // responde 204 e vazio; rede com tela de login devolve outra coisa

    public static async Task<CheckReport> RunAsync(CancellationToken ct) => Judge(await MeasureAsync(ct));

    internal static async Task<CheckData> MeasureAsync(CancellationToken ct)
    {
        var info = await Task.Run(ConnectionInfoService.GetCurrent, ct);
        var nic = await Task.Run(ConnectionInfoService.ActiveInterface, ct);
        if (nic is null) return new(ConnectionKind.Unknown, false, false, null, null, null, false, null, SiteResult.Failed);
        var props = nic.GetIPProperties();
        var gateway = props.GatewayAddresses.Select(g => g.Address).Where(a => !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any))
            .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).FirstOrDefault();

        var router = gateway is null ? Task.FromResult<PingStats?>(null) : PingAsync(gateway, ct);
        var internet = Task.WhenAll(Targets.Select(t => PingAsync(IPAddress.Parse(t), ct)));
        var tcp = Task.WhenAll(Targets.Select(t => ConnectsAsync(IPAddress.Parse(t), ct)));
        var provider = ProviderAsync(gateway, ct);
        var servers = props.DnsAddresses.Where(a => !a.IsIPv6SiteLocal).Select(a => a.ToString()).Distinct().Take(4);
        var dns = Task.WhenAll(servers.Select(s => DnsService.MeasureAsync(s, 5, ct)));
        var site = SiteAsync(ct);
        await Task.WhenAll(router, internet, tcp, provider, dns, site);
        return new(info?.Kind ?? ConnectionKind.Unknown, true, gateway is not null, router.Result, provider.Result,
            // o melhor dos dois: um servidor fora do ar não é problema da conexão
            internet.Result.OfType<PingStats>().OrderByDescending(p => p.Received).ThenBy(p => p.AverageMs).FirstOrDefault(),
            tcp.Result.Any(x => x), dns.Result.Min(), site.Result);
    }

    private static async Task<PingStats?> PingAsync(IPAddress address, CancellationToken ct)
    {
        var replies = await Task.WhenAll(Enumerable.Range(0, Pings).Select(async i =>
        {
            await Task.Delay(i * 150, ct);
            try
            {
                using var ping = new Ping();
                var r = await ping.SendPingAsync(address, 1500);
                return r.Status == IPStatus.Success ? r.RoundtripTime : -1;
            }
            catch (PingException) { return -1; }
        }));
        var good = replies.Where(r => r >= 0).ToList();
        return new(Pings, good.Count, good.Count == 0 ? 0 : good.Average());
    }

    private static async Task<bool> ConnectsAsync(IPAddress address, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(4000);
        try
        {
            using var s = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            await s.ConnectAsync(new IPEndPoint(address, 443), limit.Token);
            return true;
        }
        catch (SocketException) { return false; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    /// <summary>Tempo até o primeiro equipamento depois do roteador, ou null se nenhum respondeu (muitos provedores não respondem).</summary>
    private static async Task<double?> ProviderAsync(IPAddress? gateway, CancellationToken ct)
    {
        var target = IPAddress.Parse(Targets[0]);
        var hops = await Task.WhenAll(Enumerable.Range(2, 5).Select(async ttl =>
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var ping = new Ping();
                    var sw = Stopwatch.StartNew();
                    var r = await ping.SendPingAsync(target, 1500, new byte[32], new PingOptions(ttl, true));
                    if (r.Status is IPStatus.TtlExpired or IPStatus.TimeExceeded && r.Address is not null) return (Address: (IPAddress?)r.Address, Ms: sw.Elapsed.TotalMilliseconds);
                }
                catch (PingException) { }
            }
            return (null, 0);
        }));
        return hops.Where(h => h.Address is not null && !h.Address.Equals(gateway) && !IsHome(h.Address)).Select(h => (double?)h.Ms).FirstOrDefault();
    }

    /// <summary>192.168.x.x só existe dentro de casa: é um segundo roteador, não o provedor.</summary>
    internal static bool IsHome(IPAddress a) => a.GetAddressBytes() is [192, 168, _, _];

    private static async Task<SiteResult> SiteAsync(CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(6) };
            using var r = await http.GetAsync(PortalUrl, ct);
            return r.StatusCode == HttpStatusCode.NoContent ? SiteResult.Ok : SiteResult.LoginPage;
        }
        catch (HttpRequestException) { return SiteResult.Failed; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return SiteResult.Failed; }
    }

    // ------------------------------------------------------------------------------------------------ conclusão

    private const double SlowRouterMs = 20, SlowInternetMs = 150, SlowDnsMs = 200;

    internal static CheckReport Judge(CheckData d)
    {
        if (!d.Connected)
            return new(CheckState.Bad, L.T("Este PC não está conectado a uma rede com internet"), L.T("Confira o cabo de rede ou o Wi-Fi do Windows e se o roteador está ligado."),
                [new(L.T("Este PC"), CheckState.Bad, L.T("sem conexão"))]);

        var online = d.Internet?.Answers == true || d.Tcp;
        var local = d.Kind == ConnectionKind.WiFi ? L.T("Wi-Fi") : L.T("cabo");
        var wifi = d.Kind == ConnectionKind.WiFi;
        // roteador que ignora ping é comum: sem resposta só é problema se nada passa dele
        var routerState = d.Router is null ? CheckState.Unknown : !d.Router.Answers ? online ? CheckState.Unknown : CheckState.Bad
            : d.Router.Unstable || d.Router.AverageMs > SlowRouterMs ? CheckState.Warn : CheckState.Ok;
        var internetState = !online ? CheckState.Bad : d.Internet is not { Answers: true } i ? CheckState.Ok : i.Unstable || i.AverageMs > SlowInternetMs ? CheckState.Warn : CheckState.Ok;
        var dnsState = d.DnsMs is null ? online && d.Site == SiteResult.Ok ? CheckState.Unknown : CheckState.Bad : d.DnsMs > SlowDnsMs ? CheckState.Warn : CheckState.Ok;
        var siteState = d.Site == SiteResult.Ok ? CheckState.Ok : CheckState.Bad;

        List<CheckStep> steps = [];
        if (d.HasGateway) steps.Add(new(L.T("Roteador"), routerState, PingText(d.Router, routerState == CheckState.Unknown ? L.T("não responde ao teste, o que é comum") : L.T("não responde"))));
        steps.Add(new(L.T("Provedor"), d.ProviderMs is not null ? CheckState.Ok : online ? CheckState.Unknown : CheckState.Bad,
            d.ProviderMs is { } p ? Ms(p) : online ? L.T("não responde ao teste, o que é comum") : L.T("não responde")));
        steps.Add(new(L.T("Internet"), internetState, PingText(d.Internet, online ? L.T("conecta, mas ignora o teste de tempo") : L.T("não responde"))));
        steps.Add(new(L.T("DNS"), dnsState, d.DnsMs is { } ms ? Ms(ms) : L.T("não responde")));
        steps.Add(new(L.T("Sites"), siteState, d.Site switch { SiteResult.Ok => L.T("abrem"), SiteResult.LoginPage => L.T("a rede pede login"), _ => L.T("não abrem") }));

        var (state, title, advice) = 0 switch
        {
            _ when !online && routerState == CheckState.Bad => (CheckState.Bad, L.T("O PC não chega até o roteador"),
                wifi ? L.T("Reconecte o Wi-Fi. Se não resolver, tire o roteador da tomada por 30 segundos.") : L.T("Confira o cabo dos dois lados. Se não resolver, tire o roteador da tomada por 30 segundos.")),
            _ when !online && d.ProviderMs is not null => (CheckState.Bad, L.T("O problema está no provedor"), L.T("O sinal sai da sua casa, mas não passa do provedor. Espere alguns minutos ou ligue para ele.")),
            _ when !online => (CheckState.Bad, L.T("O roteador está sem internet"), L.T("Tire o modem e o roteador da tomada por 30 segundos. Se continuar, o problema é do provedor.")),
            _ when d.Site == SiteResult.LoginPage => (CheckState.Bad, L.T("Esta rede pede login"), L.T("Abra qualquer site no navegador e entre na página que aparecer.")),
            _ when dnsState == CheckState.Bad => (CheckState.Bad, L.T("O problema é o servidor DNS"), L.T("A internet funciona, mas os nomes dos sites não são encontrados. Troque o servidor DNS logo abaixo.")),
            _ when d.Site == SiteResult.Failed => (CheckState.Bad, L.T("Algo neste PC pode estar bloqueando os sites"), L.T("A rede funciona até o fim. Confira antivírus, firewall, VPN e proxy.")),
            _ when routerState == CheckState.Warn => (CheckState.Warn, L.F("O ponto fraco é o {0} até o roteador", local),
                wifi ? L.T("Chegue mais perto do roteador, use a rede de 5 GHz ou ligue o PC por cabo.") : L.T("Troque o cabo ou a porta do roteador. Muitos downloads ao mesmo tempo também causam isso.")),
            _ when internetState == CheckState.Warn => (CheckState.Warn, L.T("A conexão está instável do roteador para fora"), L.T("Pare downloads e vídeos e teste de novo. Se repetir em horários diferentes, fale com o provedor.")),
            _ when dnsState == CheckState.Warn => (CheckState.Warn, L.T("O servidor DNS está lento"), L.T("Os sites demoram para começar a abrir. Compare os servidores logo abaixo.")),
            _ => (CheckState.Ok, L.T("Nenhum problema na conexão"), L.T("Se um site específico não abre, o problema é dele. Se está lento, meça a velocidade acima.")),
        };
        return new(state, title, advice, steps);
    }

    private static string Ms(double ms) => ms < 1 ? L.T("menos de 1 ms") : L.F("{0} ms", ms.ToString("0"));

    private static string PingText(PingStats? p, string silent)
        => p is not { Answers: true } ? silent : Ms(p.AverageMs) + (p.Received < p.Sent ? ", " + L.F("{0}% perdido", p.LossPercent.ToString("0")) : "");
}

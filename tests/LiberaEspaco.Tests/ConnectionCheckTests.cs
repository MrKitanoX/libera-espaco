using System.Net;
using LiberaEspaco.Models;
using LiberaEspaco.Services;
using Xunit;

namespace LiberaEspaco.Tests;

public class ConnectionCheckTests
{
    private static readonly PingStats Good = new(20, 20, 5), Silent = new(20, 0, 0), Lossy = new(20, 15, 5);

    private static CheckData Data(PingStats? router = null, double? provider = 8, PingStats? internet = null, bool tcp = true, double? dns = 12, SiteResult site = SiteResult.Ok, ConnectionKind kind = ConnectionKind.Cable, bool gateway = true)
        => new(kind, true, gateway, gateway ? router ?? Good : null, provider, internet ?? Good, tcp, dns, site);

    private static readonly CheckData Offline = Data(provider: null, internet: Silent, tcp: false, dns: null, site: SiteResult.Failed);

    [Fact]
    public void Tudo_bem_mesmo_com_quem_ignora_ping()
    {
        Assert.Equal(CheckState.Ok, ConnectionCheck.Judge(Data()).State);
        Assert.Equal(CheckState.Ok, ConnectionCheck.Judge(Data(router: Silent, provider: null)).State);
        Assert.Equal(CheckState.Ok, ConnectionCheck.Judge(Data(internet: Silent)).State); // ping bloqueado, mas conecta
        Assert.Equal(CheckState.Ok, ConnectionCheck.Judge(Data(internet: new(20, 19, 9))).State); // um pacote perdido não é problema
        Assert.Equal(CheckState.Ok, ConnectionCheck.Judge(Data(dns: null)).State); // o DNS responde por outro caminho: os sites abrem
        Assert.DoesNotContain(ConnectionCheck.Judge(Data(gateway: false)).Steps, s => s.Name == "Roteador"); // VPN
    }

    [Fact]
    public void Aponta_a_primeira_parte_que_falha()
    {
        Assert.Contains("não chega até o roteador", ConnectionCheck.Judge(Offline with { Router = Silent }).Title);
        Assert.Contains("roteador está sem internet", ConnectionCheck.Judge(Offline).Title);
        Assert.Contains("está no provedor", ConnectionCheck.Judge(Offline with { ProviderMs = 9 }).Title);
        Assert.Contains("servidor DNS", ConnectionCheck.Judge(Data(dns: null, site: SiteResult.Failed)).Title);
        Assert.Contains("pede login", ConnectionCheck.Judge(Data(site: SiteResult.LoginPage)).Title);
        Assert.Contains("neste PC", ConnectionCheck.Judge(Data(site: SiteResult.Failed)).Title);
        Assert.Contains("não está conectado", ConnectionCheck.Judge(new(ConnectionKind.Unknown, false, false, null, null, null, false, null, SiteResult.Failed)).Title);
    }

    [Fact]
    public void Conexao_ruim_mas_funcionando()
    {
        var wifi = ConnectionCheck.Judge(Data(router: Lossy, internet: Lossy, kind: ConnectionKind.WiFi));
        Assert.Contains("Wi-Fi até o roteador", wifi.Title);
        Assert.Contains("25%", wifi.Steps[0].Detail);
        Assert.Contains("cabo até o roteador", ConnectionCheck.Judge(Data(router: new(20, 20, 60))).Title);
        Assert.Contains("do roteador para fora", ConnectionCheck.Judge(Data(internet: Lossy)).Title);
        Assert.Contains("DNS está lento", ConnectionCheck.Judge(Data(dns: 400)).Title);
        Assert.True(ConnectionCheck.IsHome(IPAddress.Parse("192.168.0.1")));
        Assert.False(ConnectionCheck.IsHome(IPAddress.Parse("100.64.0.1")));
    }
}

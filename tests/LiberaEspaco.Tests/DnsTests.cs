using LiberaEspaco.Services;
using Xunit;

namespace LiberaEspaco.Tests;

public class DnsTests
{
    private static DnsState State(string[] v4, string[] v6) => new("{id}", "Ethernet", 12, 12, true, true, v4, v6, ["192.168.0.1"], []);

    [Theory]
    [InlineData(" 1.1.1.1 ", "1.1.1.1")]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("2606:4700:4700:0:0:0:0:1111", "2606:4700:4700::1111")]
    [InlineData("1.1", null)]
    [InlineData("0.0.0.0", null)]
    [InlineData("255.255.255.255", null)]
    [InlineData("224.0.0.1", null)]
    [InlineData("::", null)]
    [InlineData("fe80::1%12", null)]
    [InlineData("1.1.1.1 validate=yes", null)]
    [InlineData("dns.google", null)]
    [InlineData("", null)]
    public void So_aceita_IP_completo(string text, string? expected) => Assert.Equal(expected, DnsService.Normalize(text));

    [Fact]
    public void Todos_os_servicos_tem_enderecos_validos_e_canonicos()
    {
        var all = DnsService.Providers();
        Assert.Equal(all.Count, all.Select(p => p.Id).Distinct().Count());
        foreach (var p in all.Where(p => p.Id != DnsService.AutomaticId))
        {
            Assert.Equal(2, p.V4.Count);
            Assert.Equal(2, p.V6.Count);
            Assert.All(p.V4, a => { Assert.Equal(a, DnsService.Normalize(a)); Assert.DoesNotContain(":", a); });
            Assert.All(p.V6, a => { Assert.Equal(a, DnsService.Normalize(a)); Assert.Contains(":", a); });
        }
    }

    [Fact]
    public void Comandos_do_netsh()
    {
        Assert.Equal(["interface ipv4 set dnsservers name=12 source=dhcp"], DnsService.Commands("ipv4", 12, []));
        Assert.Equal(
        [
            "interface ipv6 set dnsservers name=7 source=static address=2620:fe::fe validate=no",
            "interface ipv6 add dnsservers name=7 address=2620:fe::9 index=2 validate=no"
        ], DnsService.Commands("ipv6", 7, ["2620:fe::fe", "2620:fe::9"]));
    }

    [Fact]
    public void Reconhece_o_servico_configurado()
    {
        var all = DnsService.Providers();
        Assert.Equal("auto", DnsService.Identify(all, State([], []))!.Id);
        Assert.Equal("cloudflare", DnsService.Identify(all, State(["1.1.1.1"], []))!.Id);
        Assert.Equal("google", DnsService.Identify(all, State(["8.8.4.4", "8.8.8.8"], ["2001:4860:4860::8888"]))!.Id);
        Assert.Null(DnsService.Identify(all, State(["1.1.1.1", "8.8.8.8"], [])));
        Assert.Null(DnsService.Identify(all, State(["10.0.0.2"], [])));
        Assert.Null(DnsService.Identify(all, State([], ["2606:4700:4700::1111"])));
    }

    [Fact]
    public async Task IP_fixo_nao_vira_automatico()
        => Assert.NotNull(await DnsService.ApplyAsync(State(["1.1.1.1"], []) with { Dhcp4 = false }, [], [], CancellationToken.None));

    [Fact]
    public void Lista_do_registro() => Assert.Equal(["1.1.1.1", "8.8.8.8"], DnsService.ParseServers("1.1.1.1,8.8.8.8 lixo"));

    [Fact]
    public void Pergunta_e_resposta()
    {
        var q = DnsService.BuildQuery(0x1234, "a.bc");
        Assert.Equal(new byte[] { 0x12, 0x34, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 1, (byte)'a', 2, (byte)'b', (byte)'c', 0, 0, 1, 0, 1 }, q);
        Assert.False(DnsService.IsAnswer(q, 0x1234)); // é pergunta
        byte[] ok = [0x12, 0x34, 0x81, 0x80, 0, 1, 0, 1, 0, 0, 0, 0];
        Assert.True(DnsService.IsAnswer(ok, 0x1234));
        Assert.False(DnsService.IsAnswer(ok, 0x1235));
        ok[3] = 0x83; // nome inexistente
        Assert.False(DnsService.IsAnswer(ok, 0x1234));
        Assert.False(DnsService.IsAnswer([1, 2], 0x0102));
    }
}

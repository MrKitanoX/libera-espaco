using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using LiberaEspaco.Models;
using LiberaEspaco.Services;
using Xunit;

namespace LiberaEspaco.Tests;

public class InternetTests
{
    // ------------------------------------------------------------------------------------------------ contas

    [Fact]
    public void Mediana_e_oscilacao()
    {
        Assert.Null(SpeedTestMath.Median([]));
        Assert.Equal(20, SpeedTestMath.Median([500, 10, 20]));
        Assert.Equal(15, SpeedTestMath.Median([20, 10]));
        Assert.Null(SpeedTestMath.Jitter([10]));
        Assert.Equal(7.5, SpeedTestMath.Jitter([10, 20, 15]));
    }

    [Fact]
    public void Velocidade_descarta_o_aquecimento()
    {
        // 1 s lento e depois 12,5 MB/s = 100 Mbps
        var samples = Enumerable.Range(0, 81).Select(i => new ByteSample(i / 10.0, i <= 10 ? i * 1000 : 10_000 + (i - 10) * 1_250_000L)).ToList();
        Assert.Equal(100, SpeedTestMath.Throughput(samples, 2, 2)!.Value, 3);
        Assert.Equal(100, SpeedTestMath.LiveRate(samples, 1), 3);
    }

    [Fact]
    public void Velocidade_precisa_de_janela_minima()
    {
        var samples = Enumerable.Range(0, 31).Select(i => new ByteSample(i / 10.0, i * 1000L)).ToList();
        Assert.Null(SpeedTestMath.Throughput(samples, 2, 2));
        Assert.Null(SpeedTestMath.Throughput([], 2, 2));
        Assert.Null(SpeedTestMath.Throughput([new(0, 0), new(1, 10)], 2, 0));
        Assert.Equal(0, SpeedTestMath.LiveRate([new(0, 0)], 1));
    }

    [Theory]
    [InlineData("cfSpeedEdge;dur=4, cfSpeedWorker;dur=25.5", 29.5)]
    [InlineData("cfL4;desc=\"?proto=TCP&rtt=23656\"", 0)]
    [InlineData("cfRequestDuration;dur=12", 12)]
    [InlineData("cfSpeedEdge;dur=abc, outro;dur=99", 0)]
    [InlineData("", 0)]
    public void Tempo_do_servidor(string header, double expected) => Assert.Equal(expected, SpeedTestMath.ServerMilliseconds([header]));

    [Fact]
    public void Criterios_de_uso()
    {
        Assert.Equal(UsageLevel.Good, SpeedTestMath.Video4K(25));
        Assert.Equal(UsageLevel.Limited, SpeedTestMath.Video4K(15));
        Assert.Equal(UsageLevel.Poor, SpeedTestMath.Video4K(14.9));
        Assert.Equal(UsageLevel.Good, SpeedTestMath.VideoCalls(100, 10, 30, 5));
        Assert.Equal(UsageLevel.Poor, SpeedTestMath.VideoCalls(100, 0.5, 30, 5));
        Assert.Equal(UsageLevel.Limited, SpeedTestMath.VideoCalls(100, 10, 200, 5));
        Assert.Equal(UsageLevel.Unknown, SpeedTestMath.VideoCalls(100, null, 30, 5));
        Assert.Equal(UsageLevel.Good, SpeedTestMath.OnlineGames(50, 10, 20, 3));
        Assert.Equal(UsageLevel.Limited, SpeedTestMath.OnlineGames(500, 100, 20, 15));
        Assert.Equal(UsageLevel.Poor, SpeedTestMath.OnlineGames(500, 100, 600, 3));
        Assert.Equal(UsageLevel.Unknown, SpeedTestMath.OnlineGames(500, 100, null, null));
    }

    [Fact]
    public void Tempo_de_download()
    {
        Assert.Equal(4000, SpeedTestMath.DownloadTime(100)!.Value.TotalSeconds, 3);
        Assert.Null(SpeedTestMath.DownloadTime(0));
        Assert.Null(SpeedTestMath.DownloadTime(null));
        Assert.Equal("1 h 7 min", SpeedTestMath.FormatDuration(SpeedTestMath.DownloadTime(100)));
        Assert.Equal("2 h", SpeedTestMath.FormatDuration(TimeSpan.FromSeconds(7199)));
        Assert.Equal("1 h", SpeedTestMath.FormatDuration(TimeSpan.FromMinutes(59.6)));
    }

    [Fact]
    public void Aviso_do_link_local()
    {
        Assert.NotEmpty(SpeedTestMath.LinkWarning(ConnectionKind.Cable, 100, null));
        Assert.Empty(SpeedTestMath.LinkWarning(ConnectionKind.Cable, 1000, 500));
        Assert.NotEmpty(SpeedTestMath.LinkWarning(ConnectionKind.Cable, 1000, 930));
        Assert.Empty(SpeedTestMath.LinkWarning(ConnectionKind.WiFi, 866, 200));
        Assert.NotEmpty(SpeedTestMath.LinkWarning(ConnectionKind.WiFi, 866, 450));
        Assert.Empty(SpeedTestMath.LinkWarning(ConnectionKind.WiFi, 866, null));
        Assert.Empty(SpeedTestMath.LinkWarning(ConnectionKind.Virtual, null, 100));
    }

    [Fact]
    public void Tipo_de_conexao()
    {
        Assert.Equal(ConnectionKind.Cable, ConnectionInfoService.Classify(NetworkInterfaceType.Ethernet, true));
        Assert.Equal(ConnectionKind.Virtual, ConnectionInfoService.Classify(NetworkInterfaceType.Ethernet, false));
        Assert.Equal(ConnectionKind.WiFi, ConnectionInfoService.Classify(NetworkInterfaceType.Wireless80211, true));
        Assert.Equal(ConnectionKind.Mobile, ConnectionInfoService.Classify(NetworkInterfaceType.Wwanpp, false));
        Assert.Equal(ConnectionKind.Virtual, ConnectionInfoService.Classify(NetworkInterfaceType.Tunnel, true));
    }

    [Fact]
    public void Dado_ausente_nao_vira_zero()
    {
        Assert.Equal("–", SpeedTestMath.FormatMbps(null));
        Assert.Equal("–", SpeedTestMath.FormatMs(null));
        Assert.Equal("não informado", SpeedTestMath.FormatLink(0));
        Assert.Equal("1 Gbps", SpeedTestMath.FormatLink(1000));
    }

    [Theory]
    [InlineData(0, 1), InlineData(0.8, 1), InlineData(100, 100), InlineData(101, 200), InlineData(230, 250), InlineData(803, 1000)]
    public void Topo_do_grafico(double value, double expected) => Assert.Equal(expected, LiberaEspaco.Views.Controls.SpeedHistoryChart.NiceMax(value), 6);

    [Fact]
    public void Erros_viram_mensagens_distintas()
    {
        var texts = new[]
        {
            SpeedTestService.Describe(new HttpRequestException("x", new SocketException((int)SocketError.HostNotFound))).Message,
            SpeedTestService.Describe(new HttpRequestException("x", new AuthenticationException("y"))).Message,
            SpeedTestService.Describe(new HttpRequestException(HttpRequestError.ProxyTunnelError)).Message,
            SpeedTestService.Describe(new TaskCanceledException()).Message,
            SpeedTestService.Describe(new IOException("z")).Message,
            SpeedTestService.StatusMessage(429), SpeedTestService.StatusMessage(407), SpeedTestService.StatusMessage(302), SpeedTestService.StatusMessage(503)
        };
        Assert.Equal(texts.Length, texts.Distinct().Count());
    }

    // ------------------------------------------------------------------------------------------------ histórico

    [Fact]
    public void Historico_guarda_os_50_mais_recentes()
    {
        using var temp = new TestSetup.TempFolder();
        var file = Path.Combine(temp.Path, "h.json");
        var start = new DateTime(2026, 1, 1);
        for (var i = 0; i < 53; i++) SpeedHistoryService.Add(new SpeedTestResult { When = start.AddDays(i), DownloadMbps = i, Connection = ConnectionKind.WiFi }, file);
        var all = SpeedHistoryService.Load(file);
        Assert.Equal(50, all.Count);
        Assert.Equal(52, all[0].DownloadMbps);
        Assert.Null(all[0].UploadMbps);
        Assert.Equal(ConnectionKind.WiFi, all[0].Connection);
        SpeedHistoryService.Clear(file);
        Assert.Empty(SpeedHistoryService.Load(file));
    }

    [Fact]
    public void Historico_corrompido_e_preservado()
    {
        using var temp = new TestSetup.TempFolder();
        var file = temp.Write("h.json", "{ quebrado");
        Assert.Empty(SpeedHistoryService.Load(file));
        Assert.True(File.Exists(file + ".bad"));
    }

    // ------------------------------------------------------------------------------------------------ serviço contra um servidor local (só 127.0.0.1)

    private static SpeedTestOptions Quick(FakeServer s) => new()
    {
        BaseUri = s.Uri, PingSamples = 5, PhaseSeconds = 0.8, WarmupSeconds = 0.2, MinWindowSeconds = 0.2, StallSeconds = 1,
        DownloadConnections = 2, UploadConnections = 2, RequestBytes = 2_000_000
    };

    [Fact]
    public async Task Teste_completo_no_servidor_local()
    {
        using var server = new FakeServer();
        var r = await new SpeedTestService(Quick(server)).RunAsync(null, CancellationToken.None);
        Assert.True(r.DownloadMbps > 0);
        Assert.True(r.UploadMbps > 0);
        Assert.NotNull(r.PingMs);
        Assert.True(r.BytesUsed > 0);
    }

    [Fact]
    public async Task Upload_recusado_mantem_o_download()
    {
        using var server = new FakeServer { UploadStatus = 429 };
        var r = await new SpeedTestService(Quick(server)).RunAsync(null, CancellationToken.None);
        Assert.True(r.DownloadMbps > 0);
        Assert.Null(r.UploadMbps);
    }

    [Fact]
    public async Task Download_recusado_explica_o_limite()
    {
        using var server = new FakeServer { DownloadStatus = 429 };
        var ex = await Assert.ThrowsAsync<SpeedTestException>(() => new SpeedTestService(Quick(server)).RunAsync(null, CancellationToken.None));
        Assert.Equal(TimeSpan.FromSeconds(3571), ex.RetryAfter);
        Assert.Contains("1 h", ex.Message);
    }

    [Fact]
    public async Task Recusa_da_Cloudflare_usa_o_segundo_servidor()
    {
        using var main = new FakeServer { DownloadStatus = 429 };
        using var other = new FakeServer();
        SpeedTestException? refused = null;
        var r = await new SpeedTestService(Quick(main), _ => Task.FromResult<SpeedTestOptions?>(Quick(other) with { Server = "Outro" })).RunAsync(null, CancellationToken.None, onRefused: e => refused = e);
        Assert.Equal("Outro", r.Server);
        Assert.True(r.DownloadMbps > 0 && r.UploadMbps > 0);
        Assert.Equal(TimeSpan.FromSeconds(3571), refused!.RetryAfter);
    }

    [Fact]
    public async Task Upload_recusado_e_completado_no_segundo_servidor()
    {
        using var main = new FakeServer { UploadStatus = 429 };
        using var other = new FakeServer { DownloadStatus = 500 };
        var r = await new SpeedTestService(Quick(main), _ => Task.FromResult<SpeedTestOptions?>(Quick(other) with { Server = "Outro" })).RunAsync(null, CancellationToken.None);
        Assert.Null(r.Server);
        Assert.Equal("Outro", r.UploadServer);
        Assert.True(r.DownloadMbps > 0 && r.UploadMbps > 0);
    }

    [Fact]
    public async Task Bloqueio_em_vigor_nem_procura_o_principal_e_falha_dupla_explica()
    {
        SpeedTestOptions closed;
        using (var s = new FakeServer()) closed = Quick(s);
        using var other = new FakeServer();
        var blocked = new SpeedTestException("limite", retryAfter: TimeSpan.FromMinutes(5), refused: true);
        var r = await new SpeedTestService(closed, _ => Task.FromResult<SpeedTestOptions?>(Quick(other) with { Server = "Outro" })).RunAsync(null, CancellationToken.None, blocked);
        Assert.Equal("Outro", r.Server);
        var ex = await Assert.ThrowsAsync<SpeedTestException>(() => new SpeedTestService(closed, _ => Task.FromResult<SpeedTestOptions?>(null)).RunAsync(null, CancellationToken.None, blocked));
        Assert.StartsWith("limite", ex.Message);
        // sem rede não é recusa: não troca de servidor
        await Assert.ThrowsAsync<SpeedTestException>(() => new SpeedTestService(closed, _ => throw new InvalidOperationException()).RunAsync(null, CancellationToken.None));
    }

    [Fact]
    public async Task Link_rapido_termina_antes_para_poupar_dados()
    {
        using var server = new FakeServer();
        var sw = Stopwatch.StartNew();
        await new SpeedTestService(Quick(server) with { PhaseSeconds = 20, MaxPhaseBytes = 1 }).RunAsync(null, CancellationToken.None);
        Assert.True(sw.Elapsed.TotalSeconds < 10, "levou " + sw.Elapsed.TotalSeconds + " s");
    }

    [Fact]
    public async Task Upload_nao_conta_o_que_ficou_no_buffer()
    {
        // o servidor aceita a conexão e nunca lê: só cabe o que está nos buffers, a velocidade cai a zero e o upload não é medido
        using var server = new FakeServer { NeverReadUpload = true };
        var ex = await Assert.ThrowsAsync<SpeedTestException>(() => new SpeedTestService(Quick(server) with { PhaseSeconds = 5 }).RunAsync(null, CancellationToken.None));
        Assert.Contains("parou de responder", ex.Message);
    }

    [Fact]
    public async Task Cancelar_para_na_hora()
    {
        using var server = new FakeServer();
        using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        var run = new SpeedTestService(Quick(server) with { PhaseSeconds = 30 }).RunAsync(new InlineProgress(p => { if (p.Phase == SpeedPhase.Download) started.TrySetResult(); }), cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var sw = Stopwatch.StartNew();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.True(sw.ElapsedMilliseconds < 1500, "levou " + sw.ElapsedMilliseconds + " ms");
    }

    [Fact]
    public async Task Porta_fechada_vira_mensagem()
    {
        SpeedTestOptions o;
        using (var server = new FakeServer()) o = Quick(server);
        await Assert.ThrowsAsync<SpeedTestException>(() => new SpeedTestService(o).RunAsync(null, CancellationToken.None));
    }

    private sealed class InlineProgress(Action<SpeedProgress> a) : IProgress<SpeedProgress> { public void Report(SpeedProgress p) => a(p); }

    /// <summary>HTTP mínimo em 127.0.0.1 com __down e __up.</summary>
    private sealed class FakeServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        public int DownloadStatus { get; init; } = 200;
        public int UploadStatus { get; init; } = 200;
        public bool NeverReadUpload { get; init; }
        public Uri Uri { get; }

        public FakeServer()
        {
            _listener.Start();
            Uri = new Uri("http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port + "/");
            _ = Task.Run(async () =>
            {
                try { while (true) { var c = await _listener.AcceptTcpClientAsync(_cts.Token); _ = Task.Run(() => ServeAsync(c)); } }
                catch { /* encerrado */ }
            });
        }

        private async Task ServeAsync(TcpClient client)
        {
            try
            {
                using var _ = client;
                var s = client.GetStream();
                var buffer = new byte[64 * 1024];
                while (true)
                {
                    var head = new StringBuilder();
                    var one = new byte[1];
                    while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                    {
                        if (await s.ReadAsync(one, _cts.Token) == 0) return;
                        head.Append((char)one[0]);
                    }
                    var text = head.ToString();
                    var up = text.StartsWith("POST", StringComparison.Ordinal);
                    if (up && NeverReadUpload) { await Task.Delay(-1, _cts.Token); }
                    long Number(string key)
                    {
                        var i = text.IndexOf(key, StringComparison.OrdinalIgnoreCase);
                        return i < 0 ? 0 : long.Parse(string.Concat(text[(i + key.Length)..].TrimStart().TakeWhile(char.IsDigit)));
                    }
                    var size = up ? 0 : Number("bytes=");
                    var status = up ? UploadStatus : size > 0 ? DownloadStatus : 200;
                    if (status != 200) size = 0;
                    for (var left = Number("Content-Length:"); left > 0;)
                    {
                        var n = await s.ReadAsync(buffer.AsMemory(0, (int)Math.Min(left, buffer.Length)), _cts.Token);
                        if (n == 0) return;
                        left -= n;
                    }
                    await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 " + status + " X\r\n" + (status == 429 ? "Retry-After: 3571\r\n" : "") + "Content-Length: " + size + "\r\n\r\n"), _cts.Token);
                    for (; size > 0; size -= Math.Min(size, buffer.Length)) await s.WriteAsync(buffer.AsMemory(0, (int)Math.Min(size, buffer.Length)), _cts.Token);
                }
            }
            catch { /* o cliente abortou a conexão */ }
        }

        public void Dispose() { _cts.Cancel(); _listener.Stop(); }
    }
}

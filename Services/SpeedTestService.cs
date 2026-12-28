using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Authentication;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

public enum SpeedPhase { Ping, Download, Upload }

/// <summary>Andamento: valor ao vivo (ms no ping, Mbps nas outras) e 0..100 do teste inteiro.</summary>
public sealed record SpeedProgress(SpeedPhase Phase, double? Value, double Percent, double? PingMs = null, double? JitterMs = null, double? DownloadMbps = null, string? Server = null);

/// <summary>Falha com mensagem pronta para mostrar ao usuário.</summary>
public sealed class SpeedTestException(string message, Exception? inner = null, TimeSpan? retryAfter = null, bool refused = false) : Exception(message, inner)
{
    /// <summary>O servidor respondeu recusando o teste (limite de uso ou erro dele): outro servidor pode funcionar.</summary>
    public bool Refused { get; } = refused;
    /// <summary>Quanto o servidor pediu para esperar antes de outro teste.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

public sealed record SpeedTestOptions
{
    public Uri BaseUri { get; init; } = new("https://speed.cloudflare.com/");
    /// <summary>Nome para mostrar. Null = Cloudflare.</summary>
    public string? Server { get; init; }
    public string PingPath { get; init; } = "__down?bytes=0";
    /// <summary>Null = caminho da Cloudflare com <see cref="RequestBytes"/>.</summary>
    public string? DownloadPath { get; init; }
    public string UploadPath { get; init; } = "__up";
    /// <summary>Null = <see cref="RequestBytes"/>.</summary>
    public long? UploadRequestBytes { get; init; }
    public int PingSamples { get; init; } = 20;
    public double PingSeconds { get; init; } = 4;
    public double PhaseSeconds { get; init; } = 8;
    public double WarmupSeconds { get; init; } = 1.2;
    public double MinWindowSeconds { get; init; } = 1.3;
    public double StallSeconds { get; init; } = 5;
    public int DownloadConnections { get; init; } = 6;
    public int UploadConnections { get; init; } = 6;
    /// <summary>A Cloudflare recusa pedidos perto de 100 MB; 25 MB é aceito.</summary>
    public long RequestBytes { get; init; } = 25_000_000;
    /// <summary>
    /// Acima disto a fase termina assim que a janela mínima foi medida. Poupa dados em links rápidos e a cota da Cloudflare,
    /// que recusa testes por cerca de uma hora depois de muitos pedidos grandes da mesma rede.
    /// </summary>
    public long MaxPhaseBytes { get; init; } = 150_000_000;
}

/// <summary>
/// Teste de velocidade contra os servidores públicos da Cloudflare. Só roda quando o usuário pede.
/// Se ela recusar, o que falta é medido num segundo servidor (<paramref name="backup"/>), sem insistir na Cloudflare.
/// Download conta os bytes lidos da conexão; upload conta os bytes que o outro lado confirmou (TCP), não os que só entraram no buffer.
/// </summary>
public sealed class SpeedTestService(SpeedTestOptions? options = null, Func<CancellationToken, Task<SpeedTestOptions?>>? backup = null)
{
    private const double SampleMs = 100;
    private readonly SpeedTestOptions _o = options ?? new SpeedTestOptions();

    /// <param name="blocked">Recusa ainda em vigor: vai direto ao segundo servidor.</param>
    /// <param name="onRefused">Avisado quando o servidor principal recusa.</param>
    public async Task<SpeedTestResult> RunAsync(IProgress<SpeedProgress>? progress, CancellationToken ct, SpeedTestException? blocked = null, Action<SpeedTestException>? onRefused = null)
    {
        SpeedTestResult? partial = null;
        if (blocked is null)
        {
            try
            {
                var (result, uploadError) = await MeasureAsync(progress, null, ct);
                if (uploadError is not { Refused: true }) return result;
                (partial, blocked) = (result, uploadError);
            }
            catch (SpeedTestException ex) when (ex.Refused) { blocked = ex; }
            onRefused?.Invoke(blocked);
        }
        if (backup is null) return partial ?? throw blocked;
        Log.Info("Servidor principal recusou: " + blocked.Message + " Usando o segundo servidor.");
        try
        {
            if (await backup(ct) is not { } other) throw new SpeedTestException("Nenhum servidor reserva respondeu.");
            Log.Info("Segundo servidor: " + other.Server);
            return (await new SpeedTestService(other).MeasureAsync(progress, partial, ct)).Result;
        }
        catch (SpeedTestException ex)
        {
            Log.Warn("Segundo servidor falhou: " + ex.Message);
            return partial ?? throw new SpeedTestException(blocked.Message + " " + L.T("O segundo servidor também não respondeu."), ex, blocked.RetryAfter);
        }
    }

    /// <param name="partial">Resultado sem upload de outro servidor: mede só o upload e completa.</param>
    private async Task<(SpeedTestResult Result, SpeedTestException? UploadError)> MeasureAsync(IProgress<SpeedProgress>? progress, SpeedTestResult? partial, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!_o.BaseUri.IsLoopback && !NetworkInterface.GetIsNetworkAvailable())
            throw new SpeedTestException(L.T("Sem rede. Confira o cabo ou o Wi-Fi e tente de novo."));
        try
        {
            using var pingClient = NewClient(1, null);
            if (partial is not null)
            {
                var rest = await UploadAsync(pingClient, progress, partial.PingMs, partial.JitterMs, partial.DownloadMbps, ct);
                return (partial with { UploadMbps = rest.Mbps, UploadServer = rest.Mbps is null ? null : _o.Server, BytesUsed = partial.BytesUsed + rest.Bytes }, null);
            }
            var pings = await PingPhaseAsync(pingClient, progress, ct);
            var ping = SpeedTestMath.Median(pings);
            var jitter = SpeedTestMath.Jitter(pings);

            var down = await LoadPhaseAsync(SpeedPhase.Download, pingClient, v => progress?.Report(new(SpeedPhase.Download, v.Mbps, 15 + v.Part * 42, ping, jitter, null, _o.Server)), ct);
            if (down.Mbps is null) throw down.Error ?? new SpeedTestException(L.T("Não foi possível medir o download. Tente de novo."));

            // se o servidor recusar só o upload, o download medido continua valendo
            var up = await UploadAsync(pingClient, progress, ping, jitter, down.Mbps, ct);
            if (up.Mbps is null) Log.Warn("Upload não medido: " + (up.Error?.Message ?? "sem amostras"));

            var link = ConnectionInfoService.GetCurrent();
            return (new SpeedTestResult
            {
                When = DateTime.Now,
                DownloadMbps = down.Mbps.Value, UploadMbps = up.Mbps, PingMs = ping, JitterMs = jitter,
                LoadedPingMs = down.LoadedPing is null ? up.LoadedPing : up.LoadedPing is null ? down.LoadedPing : Math.Max(down.LoadedPing.Value, up.LoadedPing.Value),
                BytesUsed = down.Bytes + up.Bytes,
                Connection = link?.Kind ?? ConnectionKind.Unknown, LinkMbps = link?.LinkMbps, Server = _o.Server
            }, up.Mbps is null ? up.Error as SpeedTestException : null);
        }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (SpeedTestException) { throw; }
        catch (Exception ex) { throw Describe(ex); }
    }

    // ------------------------------------------------------------------------------------------------ ping

    private async Task<List<double>> PingPhaseAsync(HttpClient client, IProgress<SpeedProgress>? progress, CancellationToken ct)
    {
        // a primeira resposta inclui DNS, conexão e TLS: só aquece
        await PingAsync(client, 15, ct);
        var list = new List<double>();
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < _o.PingSamples && clock.Elapsed.TotalSeconds < _o.PingSeconds; i++)
        {
            if (await PingAsync(client, 5, ct) is { } ms) list.Add(ms);
            progress?.Report(new(SpeedPhase.Ping, SpeedTestMath.Median(list), 15.0 * (i + 1) / _o.PingSamples, Server: _o.Server));
        }
        return list;
    }

    /// <summary>Ida e volta de um pedido vazio numa conexão já aberta, sem o tempo gasto dentro do servidor.</summary>
    private async Task<double?> PingAsync(HttpClient client, double timeoutSeconds, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var start = Stopwatch.GetTimestamp();
        using var resp = await client.GetAsync(new Uri(_o.BaseUri, _o.PingPath), HttpCompletionOption.ResponseHeadersRead, limit.Token);
        var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        EnsureOk(resp);
        await resp.Content.CopyToAsync(Stream.Null, limit.Token);
        if (resp.Headers.TryGetValues("Server-Timing", out var timing)) ms -= SpeedTestMath.ServerMilliseconds(timing);
        return ms > 0 ? ms : null;
    }

    // ------------------------------------------------------------------------------------------------ download e upload

    private sealed record PhaseResult(double? Mbps, double? LoadedPing, long Bytes, Exception? Error);

    /// <summary>Estado compartilhado pelas conexões de uma fase.</summary>
    private sealed class PhaseState
    {
        public long Bytes;
        /// <summary>O servidor recusou (429, 403…) uma conexão, que não insiste.</summary>
        public volatile SpeedTestException? Refused;
        /// <summary>Conexões que ainda não foram recusadas.</summary>
        public int Active;
        public volatile Exception? LastError;
    }

    private async Task<PhaseResult> LoadPhaseAsync(SpeedPhase phase, HttpClient pingClient, Action<(double Mbps, double Part)> report, CancellationToken ct)
    {
        var upload = phase == SpeedPhase.Upload;
        var state = new PhaseState();
        var tcp = upload ? new TcpCounters() : null;
        var samples = new List<ByteSample>();
        var loadedPings = new List<double>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var connections = upload ? _o.UploadConnections : _o.DownloadConnections;
        state.Active = connections;
        var client = NewClient(connections, tcp);
        var workers = new List<Task>();
        Exception? error = null;
        try
        {
            var payload = upload ? RandomPayload() : null;
            for (var i = 0; i < connections; i++)
                workers.Add(Task.Run(() => WorkerAsync(client, payload, state, stop.Token), CancellationToken.None));

            var clock = Stopwatch.StartNew();
            workers.Add(Task.Run(() => LoadedPingAsync(pingClient, loadedPings, stop.Token), CancellationToken.None));
            samples.Add(new(0, 0));
            double lastProgress = 0;
            while (true)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(SampleMs), ct);
                var written = Interlocked.Read(ref state.Bytes);
                // o menor dos dois: o TCP conta também cabeçalhos e TLS; o aplicativo conta o que ainda está no buffer
                var total = Math.Max(samples[^1].Bytes, tcp?.Acknowledged() is { } acked ? Math.Min(acked, written) : written);
                var t = clock.Elapsed.TotalSeconds;
                if (total > samples[^1].Bytes) lastProgress = t;
                samples.Add(new(t, total));
                report((SpeedTestMath.LiveRate(samples, 1), Math.Min(1, t / _o.PhaseSeconds)));

                var measured = t >= _o.WarmupSeconds + _o.MinWindowSeconds;
                // recusa no meio: vale o que já foi medido, desde que a maior parte das conexões tenha seguido até a janela mínima
                if (state.Refused is { } refused && (measured || Volatile.Read(ref state.Active) * 2 <= connections)) { error = refused; break; }
                if (t - lastProgress > _o.StallSeconds)
                    throw state.LastError is { } last ? Describe(last) : new SpeedTestException(L.T("A conexão parou de responder no meio do teste. Tente de novo."));
                // PC engasgado: a fase pode chegar ao fim com uma leitura só depois do aquecimento, e aí espera a próxima
                var enough = t >= _o.PhaseSeconds * 3 || SpeedTestMath.Throughput(samples, _o.WarmupSeconds, _o.MinWindowSeconds) is not null;
                if (enough && (t >= _o.PhaseSeconds || written >= _o.MaxPhaseBytes && measured)) break;
            }
        }
        finally
        {
            stop.Cancel();
            client.Dispose();
            // as conexões abortam na hora; o limite é só garantia
            await Task.WhenAny(Task.WhenAll(workers), Task.Delay(1000, CancellationToken.None));
        }
        if (upload) Log.Info("Upload: " + samples[^1].Bytes + " bytes confirmados de " + Interlocked.Read(ref state.Bytes) + " escritos");
        double? loaded;
        lock (loadedPings) loaded = loadedPings.Count >= 5 ? SpeedTestMath.Median(loadedPings) : null;
        return new(SpeedTestMath.Throughput(samples, _o.WarmupSeconds, _o.MinWindowSeconds), loaded, Interlocked.Read(ref state.Bytes), error);
    }

    private Task<PhaseResult> UploadAsync(HttpClient pingClient, IProgress<SpeedProgress>? progress, double? ping, double? jitter, double? down, CancellationToken ct)
        => LoadPhaseAsync(SpeedPhase.Upload, pingClient, v => progress?.Report(new(SpeedPhase.Upload, v.Mbps, 57 + v.Part * 43, ping, jitter, down, _o.Server)), ct);

    private async Task WorkerAsync(HttpClient client, byte[]? payload, PhaseState state, CancellationToken ct)
    {
        var buffer = payload is null ? new byte[128 * 1024] : null;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (buffer is not null)
                {
                    using var resp = await client.GetAsync(new Uri(_o.BaseUri, _o.DownloadPath ?? "__down?bytes=" + _o.RequestBytes), HttpCompletionOption.ResponseHeadersRead, ct);
                    EnsureOk(resp);
                    await using var s = await resp.Content.ReadAsStreamAsync(ct);
                    int n;
                    while ((n = await s.ReadAsync(buffer, ct)) > 0) Interlocked.Add(ref state.Bytes, n);
                }
                else
                {
                    using var content = new RepeatedContent(payload!, _o.UploadRequestBytes ?? _o.RequestBytes, n => Interlocked.Add(ref state.Bytes, n));
                    using var resp = await client.PostAsync(new Uri(_o.BaseUri, _o.UploadPath), content, ct);
                    EnsureOk(resp);
                }
            }
            catch (Exception) when (ct.IsCancellationRequested) { return; }
            catch (SpeedTestException ex) { state.Refused = ex; Interlocked.Decrement(ref state.Active); return; }
            catch (Exception ex)
            {
                state.LastError = ex;
                try { await Task.Delay(300, ct); } catch (OperationCanceledException) { return; }
            }
        }
    }

    /// <summary>Ping com a rede ocupada, numa conexão separada e já aberta.</summary>
    private async Task LoadedPingAsync(HttpClient client, List<double> list, CancellationToken ct)
    {
        try
        {
            // a conexão pode ter sido encerrada no fim da fase anterior: reabre antes de medir
            await PingAsync(client, 15, ct);
            await Task.Delay(TimeSpan.FromSeconds(_o.WarmupSeconds), ct);
            while (!ct.IsCancellationRequested)
            {
                if (await PingAsync(client, 5, ct) is { } ms) lock (list) list.Add(ms);
                await Task.Delay(200, ct);
            }
        }
        catch (Exception ex) { if (!ct.IsCancellationRequested) Log.Warn("Ping sob carga interrompido: " + ex.Message); }
    }

    // ------------------------------------------------------------------------------------------------ rede

    private static HttpClient NewClient(int connections, TcpCounters? counters)
    {
        var handler = new SocketsHttpHandler
        {
            MaxConnectionsPerServer = connections,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = false,
            UseCookies = false,
            MaxResponseDrainSize = 0,
            ConnectCallback = async (ctx, ct) =>
            {
                // fechar aborta a conexão: cancelar para o tráfego na hora
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true, LingerState = new LingerOption(true, 0) };
                try
                {
                    await socket.ConnectAsync(ctx.DnsEndPoint, ct);
                    counters?.Add(socket);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }
        };
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LiberaEspaco-SpeedTest");
        return http;
    }

    private static byte[] RandomPayload()
    {
        // aleatório para nenhum equipamento no caminho conseguir comprimir
        var b = new byte[64 * 1024];
        Random.Shared.NextBytes(b);
        return b;
    }

    private static void EnsureOk(HttpResponseMessage resp)
    {
        if (resp.IsSuccessStatusCode) return;
        var header = resp.Headers.RetryAfter;
        var wait = header?.Delta ?? (header?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
        if (wait <= TimeSpan.Zero) wait = null;
        throw new SpeedTestException(StatusMessage((int)resp.StatusCode, wait), retryAfter: wait, refused: (int)resp.StatusCode is 429 or 403 or >= 500 and not 511);
    }

    public static string StatusMessage(int status, TimeSpan? wait = null) => status switch
    {
        429 when wait is not null => LimitMessage(wait.Value),
        429 or 403 => L.T("A Cloudflare limitou os testes desta rede por um tempo. Espere alguns minutos e tente de novo."),
        407 => L.T("O proxy da rede pede senha e bloqueou o teste."),
        >= 300 and < 400 or 511 => L.T("A rede pede login antes de liberar a internet. Abra o navegador, entre e tente de novo."),
        >= 500 => L.F("O servidor de teste está com problema (erro {0}). Tente mais tarde.", status),
        _ => L.F("O servidor de teste recusou o pedido (erro {0}).", status)
    };

    public static string LimitMessage(TimeSpan wait) => L.F("A Cloudflare limitou os testes desta rede. Tente de novo em {0}.", SpeedTestMath.FormatDuration(wait));

    /// <summary>Transforma a exceção de rede numa mensagem clara.</summary>
    public static SpeedTestException Describe(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case SpeedTestException known: return known;
                case AuthenticationException:
                    return new(L.T("Não foi possível abrir uma conexão segura. Confira a data do Windows, o antivírus e o proxy."), ex);
                case HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError }:
                    return new(L.T("O proxy da rede bloqueou o teste. Confira as configurações de proxy do Windows."), ex);
                case SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData }:
                    return new(L.T("Sem internet: o servidor de teste não foi encontrado. Confira a conexão e o DNS."), ex);
                case SocketException { SocketErrorCode: SocketError.NetworkUnreachable or SocketError.HostUnreachable or SocketError.NetworkDown }:
                    return new(L.T("Sem internet. Confira a conexão e tente de novo."), ex);
                case SocketException { SocketErrorCode: SocketError.AccessDenied }:
                    return new(L.T("O firewall ou o antivírus bloqueou o teste."), ex);
                case SocketException { SocketErrorCode: SocketError.TimedOut } or TimeoutException or OperationCanceledException:
                    return new(L.T("O servidor de teste demorou demais para responder. Tente de novo."), ex);
            }
        }
        return new(L.T("A conexão com o servidor de teste falhou. Tente de novo."), ex);
    }

    /// <summary>Corpo de upload de tamanho fixo que repete o mesmo bloco, sem alocar o arquivo inteiro.</summary>
    private sealed class RepeatedContent(byte[] block, long length, Action<int> written) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            for (var left = length; left > 0;)
            {
                var n = (int)Math.Min(block.Length, left);
                await stream.WriteAsync(block.AsMemory(0, n), ct);
                left -= n;
                written(n);
            }
        }

        protected override bool TryComputeLength(out long result) { result = length; return true; }
    }

    /// <summary>Soma os bytes confirmados pelo outro lado em cada conexão (SIO_TCP_INFO, Windows 10 1703 ou mais novo).</summary>
    private sealed class TcpCounters
    {
        private const int SioTcpInfo = unchecked((int)0xD8000027);
        private readonly List<(Socket Socket, long Last)> _sockets = [];
        private readonly byte[] _version = new byte[4];
        private readonly byte[] _info = new byte[88];
        private bool _unsupported;

        public void Add(Socket s) { lock (_sockets) _sockets.Add((s, 0)); }

        /// <summary>Null se o Windows não informa; aí vale a contagem do aplicativo.</summary>
        public long? Acknowledged()
        {
            lock (_sockets)
            {
                if (_unsupported) return null;
                long total = 0;
                for (var i = 0; i < _sockets.Count; i++)
                {
                    var (socket, last) = _sockets[i];
                    try
                    {
                        if (socket.IOControl(SioTcpInfo, _version, _info) >= 56)
                            // TCP_INFO_v0: BytesOut em 48, BytesInFlight em 28
                            last = Math.Max(last, BitConverter.ToInt64(_info, 48) - BitConverter.ToUInt32(_info, 28));
                        _sockets[i] = (socket, last);
                    }
                    catch (ObjectDisposedException) { /* conexão encerrada: vale a última leitura */ }
                    catch (SocketException ex) when (ex.SocketErrorCode is SocketError.OperationNotSupported or SocketError.InvalidArgument)
                    {
                        _unsupported = true;
                        return null;
                    }
                    catch (SocketException) { /* conexão caindo: vale a última leitura */ }
                    total += last;
                }
                return total;
            }
        }
    }
}

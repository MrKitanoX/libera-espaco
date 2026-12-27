using System.Collections.ObjectModel;
using System.Windows.Data;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;
using LiberaEspaco.Services;
using LiberaEspaco.Views;

namespace LiberaEspaco.ViewModels;

/// <summary>Para que a conexão serve: nome, situação e critério (na dica).</summary>
public sealed record UsageRow(string Glyph, string Name, UsageLevel Level, string LevelText, string Hint);

/// <summary>Linha do histórico.</summary>
public sealed class SpeedHistoryRow(SpeedTestResult r)
{
    public SpeedTestResult Result { get; } = r;
    public string WhenText { get; } = InternetViewModel.WhenText(r.When);
    public string ServerText { get; } = L.F("Medido em: {0}", InternetViewModel.ServerText(r));
    public string ConnectionText { get; } = InternetViewModel.KindText(r.Connection);
    public string DownloadText { get; } = SpeedTestMath.FormatMbps(r.DownloadMbps) + " Mbps";
    public string UploadText { get; } = r.UploadMbps is null ? "–" : SpeedTestMath.FormatMbps(r.UploadMbps) + " Mbps";
    public string PingText { get; } = r.PingMs is null ? "–" : SpeedTestMath.FormatMs(r.PingMs) + " ms";
}

public sealed class InternetViewModel : PageViewModel
{
    private SpeedTestResult? _last;
    /// <summary>A Cloudflare pediu para esperar até esta hora: antes disso o teste vai direto ao segundo servidor.</summary>
    private DateTime _blockedUntil;
    private SpeedTestException? Blocked => _blockedUntil > DateTime.Now ? new(SpeedTestService.LimitMessage(_blockedUntil - DateTime.Now), retryAfter: _blockedUntil - DateTime.Now, refused: true) : null;

    public InternetViewModel()
    {
        Sort = new ListSort(CollectionViewSource.GetDefaultView(History), null, r => ((SpeedHistoryRow)r).WhenText,
            SortOption.By<SpeedHistoryRow>(L.T("Data"), r => r.Result.When, descending: true),
            SortOption.By<SpeedHistoryRow>(L.T("Download"), r => r.Result.DownloadMbps, descending: true),
            SortOption.By<SpeedHistoryRow>(L.T("Upload"), r => r.Result.UploadMbps, descending: true),
            SortOption.By<SpeedHistoryRow>(L.T("Ping"), r => r.Result.PingMs),
            SortOption.By<SpeedHistoryRow>(L.T("Conexão"), r => r.ConnectionText));
        StartCommand = new RelayCommand(() => _ = StartAsync(), () => !IsBusy);
        ClearHistoryCommand = new RelayCommand(ClearHistory, () => History.Count > 0 && !IsBusy);
        ShowResult(null);
    }

    public RelayCommand StartCommand { get; }
    public RelayCommand ClearHistoryCommand { get; }

    public ObservableCollection<SpeedHistoryRow> History { get; } = [];
    public ListSort Sort { get; }
    /// <summary>Troca do servidor DNS.</summary>
    public DnsViewModel Dns { get; } = new();
    public ConnectionCheckViewModel Check { get; } = new();

    protected override async Task OnFirstShowAsync()
    {
        Dns.EnsureLoaded();
        var (history, link) = await Task.Run(() => (SpeedHistoryService.Load(), ConnectionInfoService.GetCurrent()));
        SetHistory(history);
        if (IsBusy) return;
        ShowResult(history.FirstOrDefault());
        ShowConnection(link);
    }

    // ------------------------------------------------------------------------------------------------ teste

    private async Task StartAsync()
    {
        ErrorText = "";
        await RunBusyAsync(L.T("Medindo o ping"), async ct =>
        {
            Progress = 0;
            Headline = L.T("Medindo o ping");
            LiveValue = "–"; LiveUnit = "ms";
            DownloadText = UploadText = PingText = JitterText = "–";
            PingNote = "";
            try
            {
                var result = await Task.Run(() => new SpeedTestService(backup: BackupSpeedServers.FindAsync).RunAsync(new Progress<SpeedProgress>(ShowProgress), ct, Blocked,
                    refused => { if (refused.RetryAfter is { } wait) _blockedUntil = DateTime.Now + wait; }), CancellationToken.None);
                var (history, link) = await Task.Run(() =>
                {
                    List<SpeedTestResult>? saved = null;
                    try { saved = SpeedHistoryService.Add(result); }
                    catch (Exception ex) { Log.Error("Falha ao salvar o histórico de internet", ex); }
                    return (saved, ConnectionInfoService.GetCurrent());
                });
                _last = result;
                if (history is not null) SetHistory(history);
                else ErrorText = L.T("Não foi possível salvar este teste no histórico.");
                if (result.UploadMbps is null) ErrorText = L.T("O upload não pôde ser medido desta vez. Tente de novo mais tarde.");
                ShowConnection(link);
                Log.Info("Teste de velocidade: " + result.DownloadMbps.ToString("0.0") + " / " + (result.UploadMbps?.ToString("0.0") ?? "–") + " Mbps");
                Status(L.F("Teste de velocidade concluído: {0} Mbps de download.", SpeedTestMath.FormatMbps(result.DownloadMbps)));
            }
            catch (SpeedTestException ex)
            {
                Log.Error("Teste de velocidade", ex.InnerException ?? ex);
                ErrorText = ex.Message;
                ShowConnection(await Task.Run(ConnectionInfoService.GetCurrent));
            }
        }, readOnly: true);
        // IsBusy já é falso: um aviso de andamento atrasado não mexe mais na tela
        ShowResult(_last);
    }

    private void ShowProgress(SpeedProgress p)
    {
        if (!IsBusy) return;
        Progress = p.Percent;
        Headline = p.Phase switch
        {
            SpeedPhase.Ping => L.T("Medindo o ping"),
            SpeedPhase.Download => L.T("Medindo o download"),
            _ => L.T("Medindo o upload")
        };
        if (p.Server is not null) Headline += "  •  " + p.Server;
        var ping = p.Phase == SpeedPhase.Ping;
        LiveValue = ping ? SpeedTestMath.FormatMs(p.Value) : SpeedTestMath.FormatMbps(p.Value);
        LiveUnit = ping ? "ms" : "Mbps";
        PingText = SpeedTestMath.FormatMs(ping ? p.Value : p.PingMs);
        JitterText = SpeedTestMath.FormatMs(p.JitterMs);
        DownloadText = SpeedTestMath.FormatMbps(p.DownloadMbps);
    }

    private void ShowResult(SpeedTestResult? r)
    {
        _last = r;
        HasResult = r is not null;
        Headline = r is null ? L.T("Nenhum teste ainda") : SpeedTestMath.Headline(r.DownloadMbps);
        Detail = r is null ? L.T("Leva cerca de 20 segundos.")
            : WhenText(r.When) + "  •  " + KindText(r.Connection) + "  •  " + ServerText(r) + "  •  " + L.F("{0} usados", Format.Bytes(r.BytesUsed));
        DownloadText = SpeedTestMath.FormatMbps(r?.DownloadMbps);
        UploadText = SpeedTestMath.FormatMbps(r?.UploadMbps);
        PingText = SpeedTestMath.FormatMs(r?.PingMs);
        JitterText = SpeedTestMath.FormatMs(r?.JitterMs);
        SlowsUnderLoad = SpeedTestMath.SlowsUnderLoad(r?.PingMs, r?.LoadedPingMs);
        PingNote = r?.LoadedPingMs is null || r.PingMs is null ? ""
            : r.LoadedPingMs > r.PingMs ? L.F("{0} ms com a rede ocupada", SpeedTestMath.FormatMs(r.LoadedPingMs))
            : L.T("Não sobe com a rede ocupada");
        // de um servidor em outro país, o ping não diz nada sobre jogos daqui
        if (r?.Server is { } far) PingNote = L.F("até {0}", far);
        ServerNotice = r is null || r.Server is null && r.UploadServer is null ? ""
            : r.Server is null ? L.F("A Cloudflare recusou o upload, medido então em {0}.", r.UploadServer)
            : L.F("A Cloudflare recusou o teste, feito então em {0}. Por ser longe, o ping sai mais alto e a velocidade pode sair bem menor que a real.", r.Server);
        Usages = r is null ? [] :
        [
            Usage("\uE7F4", L.T("Vídeo em 4K"), SpeedTestMath.Video4K(r.DownloadMbps), L.T("Bom a partir de 25 Mbps de download; no limite a partir de 15.")),
            Usage("\uE8AA", L.T("Chamadas de vídeo"), SpeedTestMath.VideoCalls(r.DownloadMbps, r.UploadMbps, r.Server is null ? r.PingMs : null, r.JitterMs),
                L.T("Bom com 4 Mbps de download e de upload, ping até 150 ms e oscilação até 30 ms.")),
            Usage("\uE7FC", L.T("Jogos online"), SpeedTestMath.OnlineGames(r.DownloadMbps, r.UploadMbps, r.Server is null ? r.PingMs : null, r.JitterMs),
                L.T("Bom com 10 Mbps de download, 2 de upload, ping até 50 ms e oscilação até 10 ms. O ping até o servidor do jogo pode ser maior.")),
            new("\uE896", L.T("Baixar 50 GB"), UsageLevel.Unknown, SpeedTestMath.FormatDuration(SpeedTestMath.DownloadTime(r.DownloadMbps)),
                L.T("Tempo se o servidor do download acompanhar a sua velocidade."))
        ];
        UpdateLinkWarning();
    }

    private static UsageRow Usage(string glyph, string name, UsageLevel level, string hint) => new(glyph, name, level, level switch
    {
        UsageLevel.Good => L.T("Funciona bem"),
        UsageLevel.Limited => L.T("No limite"),
        UsageLevel.Poor => L.T("Deve travar"),
        _ => L.T("não informado")
    }, hint);

    // ------------------------------------------------------------------------------------------------ conexão e histórico

    private ConnectionInfo? _link;

    private void ShowConnection(ConnectionInfo? link)
    {
        _link = link;
        ConnectionGlyph = link?.Kind switch
        {
            ConnectionKind.WiFi => "\uE701",
            ConnectionKind.Mobile => "\uEC3B",
            ConnectionKind.Virtual => "\uE705",
            null => "\uF384",
            _ => "\uE839"
        };
        ConnectionTitle = link is null ? L.T("Sem conexão com a internet") : KindText(link.Kind);
        ConnectionAdapter = link?.Adapter ?? "";
        LinkText = link is null ? "" : SpeedTestMath.FormatLink(link.LinkMbps);
        UpdateLinkWarning();
    }

    /// <summary>O resultado só entra na conta se foi medido no mesmo tipo de conexão de agora.</summary>
    private void UpdateLinkWarning()
        => LinkWarning = _link is null ? "" : SpeedTestMath.LinkWarning(_link.Kind, _link.LinkMbps, _last?.Connection == _link.Kind ? _last.DownloadMbps : null);

    private void SetHistory(List<SpeedTestResult> all)
    {
        History.Clear();
        foreach (var r in all) History.Add(new SpeedHistoryRow(r));
        ChartItems = all.Take(30).Reverse().ToList();
        HasHistory = all.Count > 0;
        HasChart = all.Count > 1;
        RelayCommand.Refresh();
    }

    private void ClearHistory()
    {
        if (!ConfirmDialog.Ask("internet.clear-history", L.T("Limpar o histórico"), L.T("Os testes de velocidade guardados neste PC serão apagados."), L.T("Limpar histórico"), danger: true)) return;
        try
        {
            SpeedHistoryService.Clear();
            SetHistory([]);
            ShowResult(null);
            Status(L.T("Histórico de testes apagado."));
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao apagar o histórico de internet", ex);
            Status(L.T("Erro: ") + ex.Message);
        }
    }

    public static string ServerText(SpeedTestResult r) => r.Server ?? (r.UploadServer is null ? "Cloudflare" : L.F("Cloudflare e {0}", r.UploadServer));

    public static string WhenText(DateTime when) => when.Date == DateTime.Today ? L.F("Hoje, {0}", when.ToString("HH:mm")) : when.ToString("g");

    public static string KindText(ConnectionKind kind) => kind switch
    {
        ConnectionKind.Cable => L.T("Cabo"),
        ConnectionKind.WiFi => "Wi-Fi",
        ConnectionKind.Mobile => L.T("Rede móvel"),
        ConnectionKind.Virtual => L.T("VPN ou adaptador virtual"),
        _ => L.T("Conexão não identificada")
    };

    // ------------------------------------------------------------------------------------------------ propriedades

    private string _headline = "", _detail = "", _error = "", _live = "–", _liveUnit = "Mbps";
    public string Headline { get => _headline; private set => Set(ref _headline, value); }
    public string Detail { get => _detail; private set => Set(ref _detail, value); }
    private string _serverNotice = "";
    public string ServerNotice { get => _serverNotice; private set => Set(ref _serverNotice, value); }
    public string ErrorText { get => _error; private set => Set(ref _error, value); }
    public string LiveValue { get => _live; private set => Set(ref _live, value); }
    public string LiveUnit { get => _liveUnit; private set => Set(ref _liveUnit, value); }

    private string _download = "–", _upload = "–", _ping = "–", _jitter = "–", _pingNote = "";
    public string DownloadText { get => _download; private set => Set(ref _download, value); }
    public string UploadText { get => _upload; private set => Set(ref _upload, value); }
    public string PingText { get => _ping; private set => Set(ref _ping, value); }
    public string JitterText { get => _jitter; private set => Set(ref _jitter, value); }
    public string PingNote { get => _pingNote; private set => Set(ref _pingNote, value); }

    private bool _hasResult, _slows, _hasHistory, _hasChart;
    public bool HasResult { get => _hasResult; private set => Set(ref _hasResult, value); }
    public bool SlowsUnderLoad { get => _slows; private set => Set(ref _slows, value); }
    public bool HasHistory { get => _hasHistory; private set => Set(ref _hasHistory, value); }
    public bool HasChart { get => _hasChart; private set => Set(ref _hasChart, value); }

    private IReadOnlyList<UsageRow> _usages = [];
    public IReadOnlyList<UsageRow> Usages { get => _usages; private set => Set(ref _usages, value); }
    private IReadOnlyList<SpeedTestResult> _chart = [];
    public IReadOnlyList<SpeedTestResult> ChartItems { get => _chart; private set => Set(ref _chart, value); }

    private string _connectionGlyph = "\uE839", _connectionTitle = "", _adapter = "", _linkText = "", _linkWarning = "";
    public string ConnectionGlyph { get => _connectionGlyph; private set => Set(ref _connectionGlyph, value); }
    public string ConnectionTitle { get => _connectionTitle; private set => Set(ref _connectionTitle, value); }
    public string ConnectionAdapter { get => _adapter; private set => Set(ref _adapter, value); }
    public string LinkText { get => _linkText; private set => Set(ref _linkText, value); }
    public string LinkWarning { get => _linkWarning; private set => Set(ref _linkWarning, value); }
}

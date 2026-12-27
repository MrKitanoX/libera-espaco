using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;
using LiberaEspaco.Services;
using LiberaEspaco.Views.Controls;

namespace LiberaEspaco.ViewModels;

/// <summary>Linha da lista de programas; é reaproveitada a cada leitura para a lista não piscar.</summary>
public sealed class ProgramUsageRow : ObservableObject
{
    private string _name = "", _toolTip = "", _sizeText = "";
    private ImageSource? _icon;
    private double _percent;

    public string Name { get => _name; set => Set(ref _name, value); }
    public string ToolTip { get => _toolTip; set => Set(ref _toolTip, value); }
    public string SizeText { get => _sizeText; set => Set(ref _sizeText, value); }
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }
    /// <summary>Tamanho da barra: parte do total do PC ou, no disco, do programa que mais usa.</summary>
    public double Percent { get => _percent; set => Set(ref _percent, value); }
}

/// <summary>Um medidor circular de uso ao vivo.</summary>
public sealed class UsageGauge(string title, bool autoScale = false) : ObservableObject
{
    /// <summary>Título já traduzido.</summary>
    public string Title { get; } = title;
    /// <summary>Topo do gráfico; zero ajusta ao maior valor do minuto.</summary>
    public double ChartMaximum { get; } = autoScale ? 0 : 100;
    private string _extra = "";
    /// <summary>Segunda linha, quando há algo mais a dizer (temperatura).</summary>
    public string Extra { get => _extra; private set => Set(ref _extra, value); }
    private IReadOnlyList<LivePoint> _points = [];
    /// <summary>Leituras do último minuto.</summary>
    public IReadOnlyList<LivePoint> Points { get => _points; private set => Set(ref _points, value); }

    public void ClearHistory() => Points = [];
    private double _percent;
    private string _text = "…", _detail = "", _toolTip = "";
    public double Percent { get => _percent; private set => Set(ref _percent, value); }
    public string Text { get => _text; private set => Set(ref _text, value); }
    public string Detail { get => _detail; private set => Set(ref _detail, value); }
    public string ToolTip { get => _toolTip; private set => Set(ref _toolTip, value); }

    /// <param name="chart">Valor do gráfico quando ele não é a porcentagem (rede, em Mbps).</param>
    public void Show(double? percent, string detail, string toolTip, string extra = "", double? chart = null)
    {
        Extra = extra;
        if ((chart ?? percent) is { } value)
        {
            var now = DateTime.UtcNow;
            Points = [.. Points.Where(p => (now - p.Time).TotalSeconds <= LiveChart.Seconds + 3), new(now, value, chart is null ? value.ToString("0") + "%" : detail)];
        }
        Percent = percent ?? 0;
        Text = percent is { } p ? p.ToString("0") + "%" : "–";
        Detail = percent is null && detail.Length == 0 ? L.T("não informado") : detail;
        ToolTip = toolTip;
    }
}

/// <summary>Página Meu computador: ficha das peças e uso ao vivo enquanto está à vista.</summary>
public sealed class SystemInfoViewModel : PageViewModel
{
    private const int TopCount = 8;
    private CancellationTokenSource? _live;
    private SystemReport? _report;

    public SystemInfoViewModel()
    {
        CopyCommand = new RelayCommand(Copy, () => _report is { IsPartial: false });
    }

    public RelayCommand CopyCommand { get; }

    public ObservableCollection<ProgramUsageRow> Programs { get; } = [];

    private IReadOnlyList<SpecRow> _rows = [];
    public IReadOnlyList<SpecRow> Rows { get => _rows; private set => Set(ref _rows, value); }

    private IReadOnlyList<SystemAdvice> _advices = [];
    public IReadOnlyList<SystemAdvice> Advices { get => _advices; private set { if (Set(ref _advices, value)) OnPropertyChanged(nameof(HasAdvices)); } }
    public bool HasAdvices => Advices.Count > 0;

    private UsageKind _kind = UsageKind.Memory;
    /// <summary>Aba da lista de programas.</summary>
    public UsageKind Kind { get => _kind; set { if (Set(ref _kind, value)) UpdatePrograms(); } }

    private bool _programsEmpty;
    public bool ProgramsEmpty { get => _programsEmpty; private set => Set(ref _programsEmpty, value); }

    public UsageGauge Cpu { get; } = new(L.T("Processador"));
    public UsageGauge Memory { get; } = new(L.T("Memória"));
    /// <summary>Medidores que dependem do Windows informar; sem leitura, o anel fica vazio com um traço.</summary>
    public UsageGauge Gpu { get; } = new(L.T("Placa de vídeo"));
    public UsageGauge Disk { get; } = new(L.T("Disco"));
    public UsageGauge Network { get; } = new(L.T("Rede"), autoScale: true);
    private UsageGauge[] Gauges => [Cpu, Memory, Gpu, Disk, Network];

    private void ShowHardware(HardwareSample s)
    {
        var vram = _report?.Gpus.FirstOrDefault()?.VramBytes;
        Gpu.Show(s.Gpu?.Percent, s.Gpu?.MemoryUsed is not { } used ? "" : vram >= used ? L.F("{0} de {1}", Format.Bytes(used), SystemReport.VramText(vram.Value)) : L.F("{0} de vídeo", Format.Bytes(used)),
            L.T("Memória de vídeo em uso") + (s.Gpu?.Temperature is null ? "" : "\n" + L.T("Temperatura informada pela própria placa. Em jogos, até uns 85 °C é normal.")),
            s.Gpu?.Temperature is { } t ? L.F("{0} °C", t.ToString("0")) : "");
        Disk.Show(s.Disk?.Percent, s.Disk is null ? "" : L.F("{0}/s", Format.Bytes((long)(s.Disk.ReadBps + s.Disk.WriteBps))),
            s.Disk is null ? "" : L.F("Lendo {0}/s, gravando {1}/s", Format.Bytes((long)s.Disk.ReadBps), Format.Bytes((long)s.Disk.WriteBps))
                + (s.Disk.Busiest.Length > 0 ? "\n" + L.F("Disco mais ocupado: {0}", s.Disk.Busiest) : ""));
        Network.Show(s.Network?.Percent, s.Network is null ? L.T("Sem conexão") : "↓ " + SpeedTestMath.FormatMbps(s.Network.DownMbps) + "  ↑ " + SpeedTestMath.FormatMbps(s.Network.UpMbps) + " Mbps",
            L.T("Download e upload agora. A porcentagem é da velocidade do cabo ou do Wi-Fi até o roteador, não do seu plano."),
            chart: s.Network is null ? null : Math.Max(s.Network.DownMbps, s.Network.UpMbps));
    }

    private string _uptimeText = SystemReport.UptimeText(SystemInfoService.Uptime);
    public string UptimeText { get => _uptimeText; private set => Set(ref _uptimeText, value); }
    public string BootText { get; } = L.F("desde {0}", (DateTime.Now - SystemInfoService.Uptime).ToString("g"));

    protected override async Task OnFirstShowAsync()
    {
        var fast = await Task.Run(SystemInfoService.ReadFast);
        Show(fast);
        Show(await SystemInfoService.CompleteAsync(fast));
    }

    private void Show(SystemReport report)
    {
        _report = report;
        Rows = report.Rows();
        if (!report.IsPartial) Advices = report.Advices(SystemInfoService.Uptime);
        RelayCommand.Refresh();
    }

    /// <summary>Liga e desliga a leitura ao vivo. A página chama quando aparece, some ou a janela é minimizada.</summary>
    public void SetLive(bool on)
    {
        if (on == _live is not null) return;
        if (!on)
        {
            _live?.Cancel();
            _live = null;
            return;
        }
        _live = new CancellationTokenSource();
        foreach (var g in Gauges) g.ClearHistory(); // nada foi medido enquanto a página estava fechada
        _ = SafeAsync(() => LiveAsync(_live.Token));
    }

    private async Task LiveAsync(CancellationToken ct)
    {
        try
        {
            var usage = new SystemUsage();
            usage.ReadCpu();
            using var hardware = await Task.Run(() => { var h = new HardwareUsage(); h.Read(); return h; }, CancellationToken.None);
            var programs = await Task.Run(() => new ProgramMonitor(), ct);
            await Task.Delay(400, ct);
            while (true)
            {
                var (cpu, memory, sample, top) = await Task.Run(() =>
                {
                    var hw = hardware.Read();
                    var lists = programs.Read(hw.GpuByProcess ?? new Dictionary<int, double>(), TopCount);
                    foreach (var p in lists.Values.SelectMany(l => l)) SystemUsage.Describe(p); // nome e ícone ficam guardados
                    return (usage.ReadCpu(), SystemUsage.ReadMemory(), hw, lists);
                }, ct);
                ct.ThrowIfCancellationRequested();
                if (cpu is { } c) Cpu.Show(c, L.T("em uso agora"), "");
                if (memory is not null) Memory.Show(memory.Percent, L.F("{0} de {1}", Format.Bytes(memory.Used), Format.Bytes(memory.Total)), "");
                ShowHardware(sample);
                UptimeText = SystemReport.UptimeText(SystemInfoService.Uptime);
                (_top, _memoryTotal) = (top, memory?.Total ?? 0);
                UpdatePrograms();
                await Task.Delay(1500, ct);
            }
        }
        catch (OperationCanceledException) { /* a página saiu da vista */ }
    }

    private IReadOnlyDictionary<UsageKind, IReadOnlyList<ProgramUsage>>? _top;
    private long _memoryTotal;

    private void UpdatePrograms()
    {
        if (_top is null) return;
        var list = _top[Kind].Where(p => AmountText(Kind, p.Amount).Length > 0).ToList();
        ProgramsEmpty = list.Count == 0;
        while (Programs.Count > list.Count) Programs.RemoveAt(Programs.Count - 1);
        for (var i = 0; i < list.Count; i++)
        {
            if (i == Programs.Count) Programs.Add(new ProgramUsageRow());
            var usage = list[i];
            var row = Programs[i];
            (row.Name, row.Icon) = SystemUsage.Describe(usage);
            row.ToolTip = usage.Exe + " • " + L.P(usage.Count, "{0} processo", "{0} processos");
            row.SizeText = AmountText(Kind, usage.Amount);
            row.Percent = Kind switch
            {
                UsageKind.Memory => _memoryTotal > 0 ? usage.Amount * 100 / _memoryTotal : 0,
                UsageKind.Disk => usage.Amount * 100 / list[0].Amount,
                _ => Math.Min(100, usage.Amount),
            };
        }
    }

    /// <summary>Vazio quando o uso é pequeno demais para aparecer na lista.</summary>
    internal static string AmountText(UsageKind kind, double amount) => kind switch
    {
        UsageKind.Memory => Format.Bytes((long)amount),
        UsageKind.Disk => amount < 1024 ? "" : L.F("{0}/s", Format.Bytes((long)amount)),
        _ => amount < 0.05 ? "" : Math.Min(100, amount).ToString("0.0") + "%",
    };

    private void Copy()
    {
        if (_report is null) return;
        try
        {
            Clipboard.SetText(_report.ToText(SystemInfoService.Uptime));
            Status(L.T("Ficha copiada. Cole na conversa com o suporte."));
        }
        catch (Exception ex)
        {
            Log.Warn("Meu computador: falha ao copiar a ficha: " + ex.Message);
            Status(L.T("Não foi possível copiar: outro programa está usando a área de transferência. Tente de novo."));
        }
    }
}

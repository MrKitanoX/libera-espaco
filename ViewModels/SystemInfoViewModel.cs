using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;
using LiberaEspaco.Services;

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
    /// <summary>Parte da memória total do PC, em %.</summary>
    public double Percent { get => _percent; set => Set(ref _percent, value); }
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

    private string _cpuText = "…";
    public string CpuText { get => _cpuText; private set => Set(ref _cpuText, value); }
    private double _cpuPercent;
    public double CpuPercent { get => _cpuPercent; private set => Set(ref _cpuPercent, value); }

    private string _memoryText = "…";
    public string MemoryText { get => _memoryText; private set => Set(ref _memoryText, value); }
    private string _memoryDetail = "";
    public string MemoryDetail { get => _memoryDetail; private set => Set(ref _memoryDetail, value); }
    private double _memoryPercent;
    public double MemoryPercent { get => _memoryPercent; private set => Set(ref _memoryPercent, value); }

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
        _ = SafeAsync(() => LiveAsync(_live.Token));
    }

    private async Task LiveAsync(CancellationToken ct)
    {
        try
        {
            var usage = new SystemUsage();
            usage.ReadCpu();
            await Task.Delay(400, ct);
            while (true)
            {
                var (cpu, memory, programs) = await Task.Run(() =>
                    (usage.ReadCpu(), SystemUsage.ReadMemory(), SystemUsage.TopPrograms(TopCount).Select(p => (Usage: p, Details: SystemUsage.Describe(p))).ToList()), ct);
                ct.ThrowIfCancellationRequested();
                if (cpu is { } c) { CpuPercent = c; CpuText = c.ToString("0") + "%"; }
                if (memory is not null)
                {
                    MemoryPercent = memory.Percent;
                    MemoryText = memory.Percent.ToString("0") + "%";
                    MemoryDetail = L.F("{0} de {1}", Format.Bytes(memory.Used), Format.Bytes(memory.Total));
                }
                UptimeText = SystemReport.UptimeText(SystemInfoService.Uptime);
                UpdatePrograms(programs, memory?.Total ?? 0);
                await Task.Delay(1500, ct);
            }
        }
        catch (OperationCanceledException) { /* a página saiu da vista */ }
    }

    private void UpdatePrograms(IReadOnlyList<(ProgramUsage Usage, (string Name, ImageSource? Icon) Details)> list, long total)
    {
        while (Programs.Count > list.Count) Programs.RemoveAt(Programs.Count - 1);
        for (var i = 0; i < list.Count; i++)
        {
            if (i == Programs.Count) Programs.Add(new ProgramUsageRow());
            var (usage, details) = list[i];
            var row = Programs[i];
            row.Name = details.Name;
            row.Icon = details.Icon;
            row.ToolTip = usage.Exe + " • " + L.P(usage.Count, "{0} processo", "{0} processos");
            row.SizeText = Format.Bytes(usage.Bytes);
            row.Percent = total > 0 ? usage.Bytes * 100.0 / total : 0;
        }
    }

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

using System.Collections.ObjectModel;
using System.Windows;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Services;

namespace LiberaEspaco.ViewModels;

/// <summary>Cartão de um disco na página.</summary>
public sealed class DiskCard(DiskHealth disk) : ObservableObject
{
    public string Model => disk.Model;
    public string Glyph => disk.Kind == DiskKind.Usb ? "\uE88E" : "\uEDA2";
    public string Subtitle => string.Join("  •  ", new[]
    {
        DiskHealthService.KindText(disk.Kind), DiskHealthService.SizeText(disk.Size), DiskHealthService.LettersText(disk)
    }.Where(s => s.Length > 0));

    public DiskState State => disk.State;
    public string StateText => DiskHealthService.StateText(disk.State);
    public string Reason => string.Join(" ", disk.Reasons);
    public bool NeedsBackup => disk.State is DiskState.Attention or DiskState.Critical;
    public string Advice => disk.State == DiskState.Critical
        ? L.T("Faça backup agora e planeje trocar o disco.")
        : L.T("Mantenha um backup em dia e acompanhe.");

    /// <summary>Sem nenhum número para mostrar, o cartão traz só o motivo.</summary>
    public bool HasNumbers => disk.LifeLeft is not null || disk.Temperature is not null || disk.PowerOnHours is not null || disk.BytesWritten is not null;
    public bool ShowPlainReason => !HasNumbers && !NeedsBackup;
    public bool HasLife => disk.LifeLeft is not null;
    // sem dado, o anel fica vazio com um traço no meio
    public double LifeValue => disk.LifeLeft ?? double.NaN;
    public string LifeText => disk.LifeLeft is { } l ? l + "%" : "–";
    public string? LifeTip => HasLife ? null : DiskHealthService.NotReported;
    public double TemperatureValue => disk.Temperature ?? double.NaN;
    public double TemperatureLimit => DiskHealthRules.TemperatureLimit(disk);
    public string TemperatureText => disk.Temperature is { } t ? t + "°" : "–";
    public string TemperatureTip => disk.Temperature is { } t ? L.F("{0} °C. O arco completo é {1} °C, quando o disco já está quente demais.", t, TemperatureLimit) : DiskHealthService.NotReported;
    public bool IsHot => disk.Temperature >= TemperatureLimit;
    /// <summary>Tempo ligado e total gravado (vida útil e temperatura têm medidor próprio).</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Main { get; } = DiskHealthService.MainRows(disk).Skip(2).ToList();
    public IReadOnlyList<KeyValuePair<string, string>> Details { get; } = DiskHealthService.DetailRows(disk);
    public IReadOnlyList<SmartAttribute> Attributes => disk.Smart;
    public bool HasAttributes => disk.Smart.Count > 0;

    private bool _isExpanded;
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
}

public sealed class DiskHealthViewModel : PageViewModel
{
    private IReadOnlyList<DiskHealth> _disks = [];

    public DiskHealthViewModel()
    {
        RefreshCommand = new RelayCommand(() => _ = LoadAsync(), () => !IsBusy);
        CopyCommand = new RelayCommand(Copy, () => !IsBusy && _disks.Count > 0);
    }

    public ObservableCollection<DiskCard> Disks { get; } = [];
    public RelayCommand RefreshCommand { get; }
    public RelayCommand CopyCommand { get; }

    private bool _isEmpty;
    public bool IsEmpty { get => _isEmpty; private set => Set(ref _isEmpty, value); }

    private string _notice = "";
    public string Notice { get => _notice; private set => Set(ref _notice, value); }

    protected override Task OnFirstShowAsync() => LoadAsync();

    private Task LoadAsync() => RunBusyAsync(L.T("Lendo a saúde dos discos…"), async ct =>
    {
        var open = Disks.Where(d => d.IsExpanded).Select(d => d.Model).ToHashSet();
        _disks = await DiskHealthService.ReadAsync(ct);
        Disks.Clear();
        foreach (var d in _disks) Disks.Add(new DiskCard(d) { IsExpanded = open.Contains(d.Model) });
        IsEmpty = Disks.Count == 0;
        Notice = DiskHealthService.IsElevated || IsEmpty ? "" : L.T("Abra o LiberaEspaço como administrador para ler todos os dados.");
        var alerts = _disks.Count(d => d.State is DiskState.Attention or DiskState.Critical);
        Status(alerts == 0 ? L.P(_disks.Count, "{0} disco lido.", "{0} discos lidos.") : L.P(alerts, "{0} disco precisa de atenção.", "{0} discos precisam de atenção."));
    }, readOnly: true);

    private void Copy()
    {
        try
        {
            Clipboard.SetText(DiskHealthService.BuildReport(_disks, DiskHealthService.IsElevated));
            Status(L.T("Relatório copiado."));
        }
        catch (Exception ex)
        {
            // outro programa pode estar segurando a área de transferência
            Log.Warn("Copiar relatório dos discos: " + ex.Message);
            Status(L.T("Não foi possível copiar. Tente de novo."));
        }
    }
}

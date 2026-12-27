using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Data;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Services;
using LiberaEspaco.Views;

namespace LiberaEspaco.ViewModels;

public sealed class DiskHealthViewModel : PageViewModel
{
    private IReadOnlyList<DiskHealth> _disks = [];

    public DiskHealthViewModel()
    {
        Sort = new ListSort(CollectionViewSource.GetDefaultView(Disks), null, d => ((DiskCard)d).Model,
            SortOption.Original(L.T("Ordem padrão")),
            SortOption.By<DiskCard>(L.T("Nome"), d => d.Model),
            SortOption.By<DiskCard>(L.T("Vida útil"), d => d.LifeLeft),
            SortOption.By<DiskCard>(L.T("Temperatura"), d => d.Temperature, descending: true),
            SortOption.By<DiskCard>(L.T("Tempo ligado"), d => d.PowerOnHours, descending: true),
            SortOption.By<DiskCard>(L.T("Capacidade"), d => d.Size, descending: true));
        RefreshCommand = new RelayCommand(() => _ = LoadAsync(), () => !IsBusy);
        CopyCommand = new RelayCommand(Copy, () => !IsBusy && _disks.Count > 0);
    }

    public ObservableCollection<DiskCard> Disks { get; } = [];
    public ListSort Sort { get; }
    public bool CanSort => Disks.Count > 1;
    public RelayCommand RefreshCommand { get; }
    public RelayCommand CopyCommand { get; }

    private bool _isEmpty;
    public bool IsEmpty { get => _isEmpty; private set => Set(ref _isEmpty, value); }

    private string _notice = "";
    public string Notice { get => _notice; private set => Set(ref _notice, value); }

    private bool _watch, _watchReady;
    /// <summary>Tarefa diária do Windows que avisa se um disco piorar.</summary>
    public bool Watch { get => _watch; set { if (value != _watch) _ = SafeAsync(() => SetWatchAsync(value)); } }
    public bool WatchReady { get => _watchReady; private set => Set(ref _watchReady, value); }

    private async Task SetWatchAsync(bool on)
    {
        WatchReady = false;
        try
        {
            var error = await Task.Run(() => on ? DiskWatch.Enable() : DiskWatch.Disable());
            if (error is not null) ConfirmDialog.Show(Owner, L.T("Não foi possível salvar"), error, "OK", info: true);
            else
            {
                Log.Info("Aviso de disco " + (on ? "ligado." : "desligado."));
                Status(on ? L.T("Aviso ligado. O Windows confere os discos uma vez por dia.") : L.T("Aviso desligado."));
            }
        }
        finally { await ReadWatchAsync(); }
    }

    private async Task ReadWatchAsync()
    {
        _watch = await Task.Run(DiskWatch.IsEnabled);
        OnPropertyChanged(nameof(Watch));
        WatchReady = true;
    }

    protected override Task OnFirstShowAsync()
    {
        _ = SafeAsync(ReadWatchAsync);
        return LoadAsync();
    }

    private Task LoadAsync() => RunBusyAsync(L.T("Lendo a saúde dos discos…"), async ct =>
    {
        var open = Disks.Where(d => d.IsExpanded).Select(d => d.Model).ToHashSet();
        _disks = await DiskHealthService.ReadAsync(ct);
        var today = DateOnly.FromDateTime(DateTime.Now);
        var extra = await Task.Run(() => _disks.Select(d => (Space: DiskCard.ReadSpace(d), History: DiskHistoryService.SamplesOf(d, _disks, today))).ToList(), ct);
        await Task.Run(() => DiskHistoryService.MarkSeen(_disks), ct);
        Disks.Clear();
        foreach (var (d, x) in _disks.Zip(extra)) Disks.Add(new DiskCard(d, x.Space, x.History) { IsExpanded = open.Contains(d.Model) });
        OnPropertyChanged(nameof(CanSort));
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

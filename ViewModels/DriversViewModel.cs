using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;
using LiberaEspaco.Services;
using LiberaEspaco.Views;

namespace LiberaEspaco.ViewModels;

public sealed class DriverItem : ObservableObject
{
    public DriverItem(DriverDecision decision, DriverUsage usage)
    {
        Decision = decision;
        IsOffered = decision.IsOffered;
        _isSelected = decision.IsRecommended;
        var p = decision.Package;
        // o nome do dispositivo que usa este driver, ou a versão que fica, diz mais que o nome do INF
        Name = usage.DeviceNames.GetValueOrDefault(p.PublishedName)
               ?? (decision.Kept is { } k ? usage.DeviceNames.GetValueOrDefault(k.PublishedName) : null)
               ?? (p.OriginalName.Length > 0 ? p.OriginalName : p.PublishedName);
        Detail = string.Join("  •  ", new[] { p.Provider, ClassLabel(p.ClassName), p.OriginalName }.Where(s => s.Length > 0));
    }

    public DriverDecision Decision { get; }
    public string Name { get; }
    public string Detail { get; }
    public string Tooltip => Decision.Package.PublishedName + (Decision.Package.StoreFolder.Length > 0 ? "\n" + Decision.Package.StoreFolder : "");
    public long SizeBytes => Decision.Package.SizeBytes ?? 0;
    public string SizeText => Decision.Package.SizeBytes is { } s ? Format.Bytes(s) : L.T("não informado");
    public string Group => IsOffered ? L.T("Podem sair") : L.T("Ficam");

    public string VersionText => Decision.Kept is { } k
        ? L.F("Versão {0} de {1}. Fica a {2} de {3}.", Version(Decision.Package), Date(Decision.Package), Version(k), Date(k))
        : L.F("Versão {0} de {1}. {2}", Version(Decision.Package), Date(Decision.Package), ReasonText(Decision.Reason));

    public bool HasDoubt => IsOffered && Decision.Doubts.Count > 0;
    public string DoubtText => string.Join("\n", Decision.Doubts.Select(DoubtLabel));

    private bool _isOffered;
    /// <summary>Vira falso depois de removido.</summary>
    public bool IsOffered { get => _isOffered; set => Set(ref _isOffered, value); }

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _failed;
    public bool Failed { get => _failed; set => Set(ref _failed, value); }

    private static string Version(DriverPackage p) => p.Version?.ToString() ?? L.T("não informada");
    private static string Date(DriverPackage p) => p.Date?.ToString(L.T("dd/MM/yyyy")) ?? L.T("data não informada");

    internal static string ReasonText(DriverReason reason) => reason switch
    {
        DriverReason.InUse => L.T("Em uso."),
        DriverReason.Preferred => L.T("O Windows prefere este driver para um dispositivo."),
        DriverReason.Microsoft => L.T("Driver da Microsoft."),
        DriverReason.ExtensionOrComponent => L.T("Complementa outro driver."),
        DriverReason.CriticalClass => L.T("Ligado ao armazenamento, à inicialização ou à segurança."),
        DriverReason.BootStart => L.T("Carrega na inicialização do Windows."),
        DriverReason.NoNewerVersion => L.T("Não há versão mais nova deste mesmo pacote."),
        DriverReason.UncertainOrder => L.T("Não dá para saber qual versão é a mais nova."),
        DriverReason.UsageUnknown => L.T("Não deu para conferir se está em uso."),
        _ => L.T("Faltam dados para comparar.")
    };

    internal static string DoubtLabel(DriverDoubt doubt) => doubt switch
    {
        DriverDoubt.DevicesNotChecked => L.T("Este Windows não informa todos os dispositivos que usam o driver."),
        DriverDoubt.ReplacementNotInUse => L.T("A versão mais nova também não está em uso."),
        DriverDoubt.SensitiveClass => L.T("Driver de chipset, impressora ou rede do sistema."),
        DriverDoubt.UnknownClass => L.T("Tipo de driver pouco comum."),
        _ => L.T("Não deu para saber quando este driver carrega.")
    };

    private static string ClassLabel(string name) => name.ToLowerInvariant() switch
    {
        "display" => L.T("Vídeo"),
        "media" or "audioendpoint" or "audioprocessingobject" => L.T("Áudio"),
        "net" or "netservice" or "nettrans" or "netclient" => L.T("Rede"),
        "system" => L.T("Chipset e sistema"),
        "hidclass" or "keyboard" or "mouse" => L.T("Teclado, mouse e controles"),
        "printer" => L.T("Impressora"),
        "image" or "camera" => L.T("Câmera e scanner"),
        "monitor" => L.T("Monitor"),
        _ => name
    };
}

public sealed class DriversViewModel : PageViewModel
{
    public DriversViewModel()
    {
        ItemsView = CollectionViewSource.GetDefaultView(Items);
        ItemsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DriverItem.Group)));
        Sort = new ListSort(ItemsView, o => ((DriverItem)o).Group, o => ((DriverItem)o).Name,
            SortOption.By<DriverItem>(L.T("Tamanho"), i => i.Decision.Package.SizeBytes, descending: true),
            SortOption.By<DriverItem>(L.T("Nome"), i => i.Name),
            SortOption.By<DriverItem>(L.T("Fabricante"), i => i.Decision.Package.Provider.Length > 0 ? i.Decision.Package.Provider : null),
            SortOption.By<DriverItem>(L.T("Data"), i => i.Decision.Package.Date, descending: true));
        ItemsView.Filter = o => o is DriverItem i && (ShowAll || i.Decision.IsOffered);

        RefreshCommand = new RelayCommand(() => _ = LoadAsync(), () => !IsBusy);
        RemoveCommand = new RelayCommand(() => _ = RemoveAsync(), () => !IsBusy && IsElevated && Selected.Any());
        OpenBackupCommand = new RelayCommand(() =>
        {
            try { Directory.CreateDirectory(Log.BackupDirectory); }
            catch (Exception ex) { Log.Error("Drivers: pasta de backup", ex); }
            ProcessUtil.OpenFolder(_lastBackup.Length > 0 && Directory.Exists(_lastBackup) ? _lastBackup : Log.BackupDirectory);
        });
    }

    protected override Task OnFirstShowAsync() => LoadAsync();

    public ObservableCollection<DriverItem> Items { get; } = [];
    public ICollectionView ItemsView { get; }
    public ListSort Sort { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand OpenBackupCommand { get; }

    private string _lastBackup = "";
    private IEnumerable<DriverItem> Selected => Items.Where(i => i.IsOffered && i.IsSelected);

    public bool IsElevated => MainViewModel.IsElevated;

    private bool _showAll;
    public bool ShowAll
    {
        get => _showAll;
        set { if (Set(ref _showAll, value)) { ItemsView.Refresh(); OnPropertyChanged(nameof(IsEmpty)); } }
    }

    private bool _createRestorePoint = true;
    public bool CreateRestorePoint { get => _createRestorePoint; set => Set(ref _createRestorePoint, value); }

    private bool _scanned;
    /// <summary>A leitura terminou e nada pode sair. Falha de leitura não conta como "nenhum driver antigo".</summary>
    public bool IsEmpty => _scanned && !ShowAll && !Items.Any(i => i.Decision.IsOffered);

    private string _problem = "";
    /// <summary>Motivo de não haver resultado confiável.</summary>
    public string Problem { get => _problem; private set => Set(ref _problem, value); }

    private string _selectionText = "";
    public string SelectionText { get => _selectionText; private set => Set(ref _selectionText, value); }

    private void UpdateSelection()
    {
        var selected = Selected.ToList();
        SelectionText = !Items.Any(i => i.IsOffered) ? ""
            : selected.Count == 0 ? L.T("Nada selecionado")
            : L.P(selected.Count, "{0} driver selecionado", "{0} drivers selecionados") + "  •  " + Format.Bytes(selected.Sum(i => i.SizeBytes));
        RelayCommand.Refresh();
    }

    public Task LoadAsync() => RunBusyAsync(L.T("Procurando drivers antigos…"), LoadCoreAsync, readOnly: true);

    private async Task LoadCoreAsync(CancellationToken ct)
    {
        _scanned = false;
        Problem = "";
        OnPropertyChanged(nameof(IsEmpty));
        DriverScan scan;
        try { scan = await DriverStoreService.ScanAsync(ct); }
        catch (Exception ex)
        {
            Clear();
            Problem = ex is OperationCanceledException ? L.T("Busca cancelada. Clique em Verificar de novo.") : L.T("Não foi possível ler os drivers instalados.");
            throw;
        }
        Show(scan);
    }

    private void Clear()
    {
        foreach (var i in Items) i.PropertyChanged -= OnItemChanged;
        Items.Clear();
        UpdateSelection();
    }

    private void Show(DriverScan scan)
    {
        Clear();
        foreach (var d in scan.Decisions.OrderByDescending(d => d.IsOffered).ThenByDescending(d => d.Package.SizeBytes ?? 0))
        {
            var item = new DriverItem(d, scan.Usage);
            item.PropertyChanged += OnItemChanged;
            Items.Add(item);
        }
        if (!scan.Usage.RegistryChecked) Problem = L.T("Não deu para conferir quais drivers estão em uso, então nada será sugerido.");
        else _scanned = true;
        OnPropertyChanged(nameof(IsEmpty));
        UpdateSelection();
        var n = Items.Count(i => i.IsOffered);
        if (_scanned) Status(n == 0 ? L.T("Nenhum driver antigo encontrado") : L.P(n, "{0} driver antigo encontrado.", "{0} drivers antigos encontrados."));
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DriverItem.IsSelected) or nameof(DriverItem.IsOffered)) UpdateSelection();
    }

    private async Task RemoveAsync()
    {
        var chosen = Selected.ToList();
        if (chosen.Count == 0 || IsBusy || !IsElevated) return;
        var size = Format.Bytes(chosen.Sum(i => i.SizeBytes));
        if (!ConfirmDialog.Ask("drivers.remove", L.T("Remover drivers antigos"),
                L.P(chosen.Count, "Remover {0} driver antigo?", "Remover {0} drivers antigos?") + "\n\n"
                + L.F("Antes, cada um é copiado para a pasta de backup. A cópia ocupa cerca de {0} até você apagá-la na página Backups.", size) + "\n\n"
                + L.T("Depois disso, o botão Reverter Driver do Windows pode não funcionar para esses dispositivos."),
                L.T("Remover"), danger: true)) return;

        await RunBusyAsync(L.T("Conferindo de novo o que está em uso…"), async ct =>
        {
            if (!HasRoomForBackup(chosen.Sum(i => i.SizeBytes)))
            {
                ConfirmDialog.Show(Owner, L.T("Falta espaço para o backup"), L.F("O backup precisa de cerca de {0} livres. Libere espaço e tente de novo.", size), "OK", info: true);
                return;
            }
            if (CreateRestorePoint)
            {
                BusyText = L.T("Criando ponto de restauração…");
                var (ok, message) = await UninstallService.CreateRestorePointAsync(L.T("LiberaEspaço: drivers antigos"));
                ct.ThrowIfCancellationRequested();
                if (!ok && !ConfirmDialog.Show(Owner, L.T("Não foi possível criar o ponto"), message + "\n\n" + L.T("Continuar só com o backup dos drivers?"), L.T("Continuar"))) return;
            }

            // a lista pode ter mudado desde a leitura (um driver instalado agora pode reaproveitar o mesmo oemNN.inf)
            BusyText = L.T("Conferindo de novo o que está em uso…");
            var fresh = await DriverStoreService.ScanAsync(ct);
            var session = DriverStoreService.NewBackupSession();
            int removed = 0, done = 0;
            long freed = 0;
            var restart = false;
            try
            {
                foreach (var item in chosen)
                {
                    // cancelar vale entre um driver e outro; o que começou vai até o fim
                    ct.ThrowIfCancellationRequested();
                    BusyText = L.F("Removendo {0}…", item.Name);
                    Progress = 100.0 * done++ / chosen.Count;
                    if (!DriverRules.StillOffered(item.Decision.Package, fresh.Decisions))
                    {
                        item.Failed = true;
                        item.Status = L.T("Mudou desde a leitura. Verifique de novo.");
                        item.IsSelected = false;
                        continue;
                    }
                    DriverRemoval result;
                    try { result = await Task.Run(() => DriverStoreService.RemoveAsync(item.Decision.Package, session)); }
                    catch (Exception ex)
                    {
                        Log.Error("Drivers: falha ao remover " + item.Decision.Package.PublishedName, ex);
                        result = new DriverRemoval(false, false, L.T("Falhou: ") + ex.Message, "");
                    }
                    item.Failed = !result.Ok;
                    item.Status = result.Message;
                    item.IsSelected = false;
                    if (!result.Ok) continue;
                    item.IsOffered = false;
                    _lastBackup = session.Folder;
                    removed++;
                    freed += item.SizeBytes;
                    restart |= result.NeedsRestart;
                }
            }
            finally
            {
                if (removed > 0) ReportRemoved(removed, freed, restart);
            }
            if (removed == 0) Status(L.T("Nenhum driver foi removido."));
        });
    }

    private static void ReportRemoved(int removed, long size, bool restart)
        => Status(L.P(removed, "{0} driver removido.", "{0} drivers removidos.") + " "
                  + L.F("A cópia de {0} está em Backups: apague quando estiver tudo certo.", Format.Bytes(size))
                  + (restart ? " " + L.T("Reinicie o computador para concluir.") : ""));

    /// <summary>Folga de 500 MB além do backup. Sem conseguir medir, segue: a exportação é conferida antes de remover.</summary>
    private static bool HasRoomForBackup(long bytes)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Log.BackupDirectory))!).AvailableFreeSpace > bytes + 500L * 1024 * 1024; }
        catch (Exception ex) { Log.Warn("Drivers: espaço livre não medido: " + ex.Message); return true; }
    }
}

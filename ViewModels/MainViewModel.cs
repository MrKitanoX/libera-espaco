using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;
using LiberaEspaco.Services;
using LiberaEspaco.Views;

namespace LiberaEspaco.ViewModels;

public enum FilterMode { All, Programs, Store, Broken }
public enum SortMode { Name, Publisher, Size, Date }

public sealed class MainViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _loadCts;
    private InstalledApp? _resultsApp;
    /// <summary>Programas dos resultados em lote (null quando é um programa só).</summary>
    private IReadOnlyList<InstalledApp>? _batchApps;
    /// <summary>Programas do lote removidos à força, por não terem desinstalador que funcione.</summary>
    private HashSet<string> _batchForced = [];
    /// <summary>O lote só varreu: os programas continuam instalados.</summary>
    private bool _batchScanOnly;
    private bool _resultsForceRemoval;
    /// <summary>O programa varrido continua instalado e funcionando: a lista vem desmarcada e o aviso é mais forte.</summary>
    private bool _resultsStillInstalled;

    public MainViewModel()
    {
        AppsView = CollectionViewSource.GetDefaultView(Apps);
        AppsView.Filter = FilterApp;
        ApplySort();

        RefreshCommand = new RelayCommand(() => _ = LoadAsync(), () => !IsBusy && !IsLoading);
        BatchUninstallCommand = new RelayCommand(() => _ = BatchUninstallAsync(), () => CheckedCount > 0 && !IsBusy);
        BatchScanCommand = new RelayCommand(() => _ = BatchScanAsync(), () => CheckedCount > 0 && !IsBusy);
        ClearCheckedCommand = new RelayCommand(() => SetChecked(Apps, false), () => CheckedCount > 0);
        UninstallCommand = new RelayCommand(() => _ = UninstallFlowAsync(scanOnly: false, forceRemoval: false), () => SelectedApp is not null && !IsBusy);
        ScanOnlyCommand = new RelayCommand(() => _ = UninstallFlowAsync(scanOnly: true, forceRemoval: false), () => SelectedApp is not null && !IsBusy);
        ForceRemoveCommand = new RelayCommand(() => _ = UninstallFlowAsync(scanOnly: false, forceRemoval: true), () => SelectedApp is not null && !IsBusy);
        GoogleCommand = new RelayCommand(p =>
        {
            var app = p as InstalledApp ?? SelectedApp;
            if (app is null) return;
            var q = app.Name + (app.Publisher.Length > 0 && !app.Name.Contains(app.Publisher, StringComparison.OrdinalIgnoreCase) ? " " + app.Publisher : "");
            ProcessUtil.GoogleSearch(q);
        }, p => (p as InstalledApp ?? SelectedApp) is not null);
        GoogleWhatIsCommand = new RelayCommand(() =>
        {
            if (SelectedApp is null) return;
            ProcessUtil.GoogleSearch(L.F("o que é {0} é seguro remover", SelectedApp.Name));
        }, () => SelectedApp is not null);
        NeverSuggestCommand = new RelayCommand(p =>
        {
            if (p is not LeftoverItem item || !ExclusionPrompt.Confirm(item.Path, "leftovers")) return;
            Leftovers.Remove(item);
            UpdateResultsSummary();
        }, p => p is LeftoverItem && !IsBusy);
        GoogleLeftoverCommand = new RelayCommand(p =>
        {
            if (p is not LeftoverItem item) return;
            var term = item.Kind switch
            {
                LeftoverKind.RegistryValue => item.ValueName.Length > 0 ? item.ValueName : item.Path[(item.Path.LastIndexOf('\\') + 1)..],
                LeftoverKind.PathEntry => item.Path,
                LeftoverKind.Service or LeftoverKind.ScheduledTask => item.Path.TrimStart('\\'),
                _ => Path.GetFileName(item.Path.TrimEnd('\\'))
            };
            ProcessUtil.GoogleSearch("\"" + term + "\" " + (item.Owner.Length > 0 ? item.Owner : _resultsApp?.Name ?? ""));
        });
        OpenFolderCommand = new RelayCommand(() =>
        {
            if (SelectedApp is null) return;
            var p = SelectedApp.InstallLocation;
            if (p.Length == 0 && SelectedApp.UninstallString.Length > 0)
                p = Path.GetDirectoryName(CommandLine.Split(Environment.ExpandEnvironmentVariables(SelectedApp.UninstallString)).Exe) ?? "";
            ProcessUtil.OpenFolder(p);
        }, () => SelectedApp is not null && (Directory.Exists(SelectedApp.InstallLocation) || SelectedApp.UninstallString.Length > 0));
        OpenRegistryCommand = new RelayCommand(() =>
        {
            if (SelectedApp?.RegistryKey.Length > 0) ProcessUtil.OpenRegistryKey(SelectedApp.RegistryKey);
        }, () => SelectedApp?.RegistryKey.Length > 0);
        OpenLeftoverCommand = new RelayCommand(p =>
        {
            if (p is not LeftoverItem item) return;
            switch (item.Kind)
            {
                case LeftoverKind.Folder or LeftoverKind.File or LeftoverKind.Shortcut: ProcessUtil.OpenFolder(item.Path); break;
                case LeftoverKind.RegistryKey or LeftoverKind.RegistryValue: ProcessUtil.OpenRegistryKey(item.Path); break;
                case LeftoverKind.Service: ProcessUtil.OpenRegistryKey(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + item.Path); break;
                case LeftoverKind.PathEntry: ProcessUtil.OpenRegistryKey(item.ValueName); break;
                case LeftoverKind.ScheduledTask: ProcessUtil.OpenFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "Tasks", item.Path.TrimStart('\\'))); break;
            }
        });
        RestorePointCommand = new RelayCommand(() => _ = CreateRestorePointAsync(), () => !IsBusy);
        CancelCommand = new RelayCommand(() => { _cts?.Cancel(); BusyText = L.T("Cancelando…"); }, () => IsBusy && _cts is { IsCancellationRequested: false });
        CloseResultsCommand = new RelayCommand(() => IsResultsOpen = false, () => !IsBusy);
        SelectAllCommand = new RelayCommand(() => SetSelection(_ => true));
        SelectNoneCommand = new RelayCommand(() => SetSelection(_ => false));
        SelectSafeCommand = new RelayCommand(() => SetSelection(i => i.Confidence != Confidence.Low));
        RemoveSelectedCommand = new RelayCommand(() => _ = RemoveSelectedAsync(), () => IsResultsOpen && !IsBusy && Leftovers.Any(i => i.IsSelected && !IsDone(i)));
        RescanCommand = new RelayCommand(() =>
        {
            if (_resultsApp is not null) _ = ScanAndShowAsync(_resultsApp, _resultsForceRemoval, _resultsStillInstalled);
            else if (_batchApps is not null) _ = ScanBatchAndShowAsync(_batchApps, _batchForced, _batchScanOnly);
        }, () => (_resultsApp is not null || _batchApps is not null) && !IsBusy);
        OpenLogCommand = new RelayCommand(() => ProcessUtil.OpenFolder(Log.LogDirectory));

        OpenBackupsCommand = new RelayCommand(() => { Directory.CreateDirectory(Log.BackupDirectory); ProcessUtil.OpenFolder(Log.BackupDirectory); });
        ClearSearchCommand = new RelayCommand(() => SearchText = "");
        ClearFiltersCommand = new RelayCommand(() => { Filter = FilterMode.All; SearchText = ""; });
        ExportCommand = new RelayCommand(Export, () => !AppsView.IsEmpty);

        Log.MessageLogged += line => Application.Current?.Dispatcher.BeginInvoke(() => LastLog = line);
    }

    // ------------------------------------------------------------------------------------------------ apps list

    public ObservableCollection<InstalledApp> Apps { get; } = [];
    public ICollectionView AppsView { get; }

    private string _searchText = "";
    public string SearchText
    {
        get => _searchText;
        set { if (Set(ref _searchText, value)) { AppsView.Refresh(); UpdateCounts(); } }
    }

    private FilterMode _filter = FilterMode.All;
    public FilterMode Filter
    {
        get => _filter;
        set
        {
            if (!Set(ref _filter, value)) return;
            OnPropertyChanged(nameof(FilterAll)); OnPropertyChanged(nameof(FilterPrograms));
            OnPropertyChanged(nameof(FilterStore)); OnPropertyChanged(nameof(FilterBroken));
            AppsView.Refresh();
            UpdateCounts();
        }
    }
    public bool FilterAll { get => Filter == FilterMode.All; set { if (value) Filter = FilterMode.All; } }
    public bool FilterPrograms { get => Filter == FilterMode.Programs; set { if (value) Filter = FilterMode.Programs; } }
    public bool FilterStore { get => Filter == FilterMode.Store; set { if (value) Filter = FilterMode.Store; } }
    public bool FilterBroken { get => Filter == FilterMode.Broken; set { if (value) Filter = FilterMode.Broken; } }

    public IReadOnlyList<KeyValuePair<SortMode, string>> SortOptions { get; } =
    [
        new(SortMode.Name, L.T("Nome")),
        new(SortMode.Publisher, L.T("Fabricante")),
        new(SortMode.Size, L.T("Tamanho")),
        new(SortMode.Date, L.T("Data de instalação")),
    ];

    private KeyValuePair<SortMode, string> _selectedSort = new(SortMode.Name, L.T("Nome"));
    public KeyValuePair<SortMode, string> SelectedSort
    {
        get => _selectedSort;
        set { if (Set(ref _selectedSort, value)) ApplySort(); }
    }

    private void ApplySort()
    {
        using (AppsView.DeferRefresh())
        {
            AppsView.SortDescriptions.Clear();
            switch (SelectedSort.Key)
            {
                case SortMode.Publisher:
                    AppsView.SortDescriptions.Add(new SortDescription(nameof(InstalledApp.PublisherText), ListSortDirection.Ascending));
                    AppsView.SortDescriptions.Add(new SortDescription(nameof(InstalledApp.Name), ListSortDirection.Ascending));
                    break;
                case SortMode.Size:
                    AppsView.SortDescriptions.Add(new SortDescription(nameof(InstalledApp.EstimatedSizeBytes), ListSortDirection.Descending));
                    AppsView.SortDescriptions.Add(new SortDescription(nameof(InstalledApp.Name), ListSortDirection.Ascending));
                    break;
                case SortMode.Date:
                    AppsView.SortDescriptions.Add(new SortDescription(nameof(InstalledApp.InstallDate), ListSortDirection.Descending));
                    AppsView.SortDescriptions.Add(new SortDescription(nameof(InstalledApp.Name), ListSortDirection.Ascending));
                    break;
                default:
                    AppsView.SortDescriptions.Add(new SortDescription(nameof(InstalledApp.Name), ListSortDirection.Ascending));
                    break;
            }
        }
    }

    private bool FilterApp(object o)
    {
        if (o is not InstalledApp app) return false;
        switch (Filter)
        {
            case FilterMode.Programs when app.Kind != AppKind.Program: return false;
            case FilterMode.Store when app.Kind != AppKind.StoreApp: return false;
            case FilterMode.Broken when !app.IsBroken: return false;
        }
        if (string.IsNullOrWhiteSpace(SearchText)) return true;
        var terms = SearchText.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var blob = app.SearchBlob;
        return terms.All(blob.Contains);
    }

    private InstalledApp? _selectedApp;
    public InstalledApp? SelectedApp
    {
        get => _selectedApp;
        set { if (Set(ref _selectedApp, value)) { OnPropertyChanged(nameof(HasSelection)); OnPropertyChanged(nameof(SelectedCommandText)); OnPropertyChanged(nameof(InstallFolderText)); RelayCommand.Refresh(); } }
    }
    public bool HasSelection => SelectedApp is not null;
    public string InstallFolderText => SelectedApp?.InstallLocation is { Length: > 0 } p ? p : L.T("não informada pelo programa");
    public string SelectedCommandText
    {
        get
        {
            if (SelectedApp is null) return "";
            if (SelectedApp.Kind == AppKind.StoreApp) return L.T("Remove-AppxPackage ") + SelectedApp.PackageFullName;
            return SelectedApp.UninstallString.Length > 0 ? SelectedApp.UninstallString : L.T("(nenhum comando de desinstalação registrado)");
        }
    }

    private string _countText = "";
    public string CountText { get => _countText; private set => Set(ref _countText, value); }

    public static bool IsElevated
    {
        get
        {
            try
            {
                using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }
    }
    public string ElevationText => IsElevated ? L.T("Executando como administrador") : L.T("Sem privilégios de administrador: remoções podem falhar");

    private void UpdateCounts()
    {
        var shown = AppsView.Cast<object>().Count();
        var total = Apps.Count;
        var bytes = Apps.Sum(a => a.EstimatedSizeBytes);
        CountText = shown == total
            ? total + L.T(" aplicativos • ") + Format.Bytes(bytes)
            : shown + L.T(" de ") + total + L.T(" aplicativos");
        IsListEmpty = shown == 0 && !IsLoading;
        OnPropertyChanged(nameof(ShowFirstLoad));
        OnPropertyChanged(nameof(AllVisibleChecked));
    }

    // ------------------------------------------------------------------------------------------------ options

    private bool _quietMode;
    public bool QuietMode { get => _quietMode; set => Set(ref _quietMode, value); }

    private bool _forceMode;
    public bool ForceMode
    {
        get => _forceMode;
        set
        {
            if (value && !_forceMode && !ConfirmDialog.Ask("programs.force-mode", L.T("Ativar o modo forçado"),
                    L.T("No modo forçado, a remoção de resquícios finaliza os processos que estiverem usando os arquivos, toma posse de pastas protegidas ") +
                    L.T("e agenda para a próxima reinicialização o que não puder ser apagado na hora.\n\nUse só quando a remoção normal falhar."),
                    L.T("Ativar modo forçado"), danger: true))
            {
                // devolve o interruptor para desligado depois que o WPF terminar de aplicar o clique
                Application.Current?.Dispatcher.BeginInvoke(() => OnPropertyChanged(nameof(ForceMode)));
                return;
            }
            Set(ref _forceMode, value);
        }
    }

    // ------------------------------------------------------------------------------------------------ busy / status

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set { if (!Set(ref _isBusy, value)) return; if (!value) _busyReadOnly = false; RelayCommand.Refresh(); } }

    private bool _busyReadOnly;
    /// <summary>Desinstalação ou remoção em andamento: fechar o app agora a deixaria pela metade. Uma varredura só lê.</summary>
    public bool WarnBeforeClosing => IsBusy && !_busyReadOnly;

    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set { if (Set(ref _isLoading, value)) { OnPropertyChanged(nameof(ShowFirstLoad)); RelayCommand.Refresh(); } } }

    /// <summary>Indicador no meio da lista: só enquanto não há nada para mostrar.</summary>
    public bool ShowFirstLoad => IsLoading && Apps.Count == 0;

    private bool _isListEmpty;
    /// <summary>Lista carregada, mas a pesquisa ou o filtro não deixou nada visível.</summary>
    public bool IsListEmpty { get => _isListEmpty; private set => Set(ref _isListEmpty, value); }

    private string _busyTitle = "";
    public string BusyTitle { get => _busyTitle; private set => Set(ref _busyTitle, value); }

    private string _busyText = "";
    public string BusyText { get => _busyText; private set => Set(ref _busyText, value); }

    private string _statusText = L.T("Pronto.");
    public string StatusText { get => _statusText; private set { Set(ref _statusText, value); AppStatus.Set(value); } }

    private string _lastLog = "";
    public string LastLog { get => _lastLog; private set => Set(ref _lastLog, value); }

    // ------------------------------------------------------------------------------------------------ results

    public ObservableCollection<LeftoverItem> Leftovers { get; } = [];

    private bool _isResultsOpen;
    public bool IsResultsOpen { get => _isResultsOpen; private set { if (Set(ref _isResultsOpen, value)) RelayCommand.Refresh(); } }

    private string _resultsTitle = "";
    public string ResultsTitle { get => _resultsTitle; private set => Set(ref _resultsTitle, value); }

    private string _resultsSubtitle = "";
    public string ResultsSubtitle { get => _resultsSubtitle; private set => Set(ref _resultsSubtitle, value); }

    private string _resultsSummary = "";
    public string ResultsSummary { get => _resultsSummary; private set => Set(ref _resultsSummary, value); }

    private string _removalReport = "";
    public string RemovalReport { get => _removalReport; private set => Set(ref _removalReport, value); }

    private bool _resultsForceLabel;
    public bool ResultsIsForce { get => _resultsForceLabel; private set => Set(ref _resultsForceLabel, value); }

    private int _highCount, _mediumCount, _lowCount;
    public int HighCount { get => _highCount; private set => Set(ref _highCount, value); }
    public int MediumCount { get => _mediumCount; private set => Set(ref _mediumCount, value); }
    public int LowCount { get => _lowCount; private set => Set(ref _lowCount, value); }

    private static bool IsDone(LeftoverItem i) => i.IsDone;

    private void SetSelection(Func<LeftoverItem, bool> predicate)
    {
        foreach (var i in Leftovers.Where(i => !IsDone(i))) i.IsSelected = predicate(i);
        UpdateResultsSummary();
    }

    private void UpdateResultsSummary()
    {
        var pending = Leftovers.Where(i => !IsDone(i)).ToList();
        var selected = pending.Where(i => i.IsSelected).ToList();
        HighCount = pending.Count(i => i.Confidence == Confidence.High);
        MediumCount = pending.Count(i => i.Confidence == Confidence.Medium);
        LowCount = pending.Count(i => i.Confidence == Confidence.Low);
        var bytes = selected.Sum(i => i.SizeBytes);
        ResultsSummary = selected.Count == 0
            ? L.T("Nenhum item selecionado")
            : selected.Count + L.T(" de ") + pending.Count + L.T(" itens selecionados") + (bytes > 0 ? " • " + Format.Bytes(bytes) : "");
        RelayCommand.Refresh();
    }

    // ------------------------------------------------------------------------------------------------ commands

    public RelayCommand RefreshCommand { get; }
    public RelayCommand UninstallCommand { get; }
    public RelayCommand BatchUninstallCommand { get; }
    public RelayCommand BatchScanCommand { get; }
    public RelayCommand ClearCheckedCommand { get; }

    private int _checkedCount;
    public int CheckedCount { get => _checkedCount; private set { if (Set(ref _checkedCount, value)) { OnPropertyChanged(nameof(CheckedText)); OnPropertyChanged(nameof(HasChecked)); RelayCommand.Refresh(); } } }
    public bool HasChecked => CheckedCount > 0;
    public string CheckedText => L.P(CheckedCount, "{0} programa marcado", "{0} programas marcados");

    private bool _settingChecks;

    private void OnAppChecked(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InstalledApp.IsChecked) && !_settingChecks) UpdateChecked();
    }

    private void UpdateChecked()
    {
        CheckedCount = Apps.Count(a => a.IsChecked);
        OnPropertyChanged(nameof(AllVisibleChecked));
    }

    private void SetChecked(IEnumerable<InstalledApp> apps, bool value)
    {
        _settingChecks = true;
        try { foreach (var a in apps) a.IsChecked = value; }
        finally { _settingChecks = false; }
        UpdateChecked();
    }

    /// <summary>Programas que "marcar todos" alcança: os visíveis na pesquisa e no filtro atuais, menos o próprio LiberaEspaço.</summary>
    private List<InstalledApp> CheckableApps() => AppsView.Cast<InstalledApp>().Where(a => a.Name != "LiberaEspaço").ToList();

    /// <summary>Caixa do cabeçalho da lista: true = todos os visíveis marcados, false = nenhum, null = alguns.</summary>
    public bool? AllVisibleChecked
    {
        get
        {
            var apps = CheckableApps();
            var n = apps.Count(a => a.IsChecked);
            return n == 0 ? false : n == apps.Count ? true : null;
        }
        // o WPF manda false ao clicar numa caixa parcial; aqui parcial vira "todos"
        set => SetChecked(CheckableApps(), AllVisibleChecked != true);
    }

    public RelayCommand ScanOnlyCommand { get; }
    public RelayCommand ForceRemoveCommand { get; }
    public RelayCommand GoogleCommand { get; }
    public RelayCommand GoogleWhatIsCommand { get; }
    public RelayCommand GoogleLeftoverCommand { get; }
    public RelayCommand NeverSuggestCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
    public RelayCommand OpenRegistryCommand { get; }
    public RelayCommand OpenLeftoverCommand { get; }
    public RelayCommand RestorePointCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand CloseResultsCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand SelectNoneCommand { get; }
    public RelayCommand SelectSafeCommand { get; }
    public RelayCommand RemoveSelectedCommand { get; }
    public RelayCommand RescanCommand { get; }
    public RelayCommand OpenLogCommand { get; }
    public RelayCommand OpenBackupsCommand { get; }
    public RelayCommand ClearSearchCommand { get; }
    public RelayCommand ClearFiltersCommand { get; }
    public RelayCommand ExportCommand { get; }

    // ------------------------------------------------------------------------------------------------ loading

    public async Task LoadAsync()
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var ct = cts.Token;
        IsLoading = true;
        StatusText = L.T("Lendo programas instalados…");
        var previous = SelectedApp;
        try
        {
            var programs = await InstalledAppsService.GetProgramsAsync();
            if (ct.IsCancellationRequested) return;
            foreach (var old in Apps) old.PropertyChanged -= OnAppChecked;
            Apps.Clear();
            SelectedApp = null;
            CheckedCount = 0;
            foreach (var a in programs) { a.PropertyChanged += OnAppChecked; Apps.Add(a); }
            UpdateCounts();
            Reselect(previous);
            StatusText = programs.Count + L.T(" programas encontrados. Consultando a Microsoft Store…");
            _ = LoadIconsAsync(programs, ct);

            var store = await InstalledAppsService.GetStoreAppsAsync(ct);
            if (ct.IsCancellationRequested) return;
            foreach (var a in store) { a.PropertyChanged += OnAppChecked; Apps.Add(a); }
            UpdateCounts();
            Reselect(previous);
            StatusText = programs.Count + L.T(" programas e ") + store.Count + L.T(" apps da Microsoft Store.");
            _ = LoadIconsAsync(store, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error("Falha ao carregar lista", ex);
            StatusText = L.T("Erro ao carregar a lista: ") + ex.Message;
        }
        finally
        {
            // uma recarga mais nova pode ter cancelado esta: quem apaga o indicador é a última
            if (ReferenceEquals(_loadCts, cts))
            {
                IsLoading = false;
                UpdateCounts();
            }
        }
    }

    /// <summary>Volta a selecionar o programa que estava aberto antes de recarregar (os da Store chegam depois).</summary>
    private void Reselect(InstalledApp? previous)
    {
        if (previous is null || SelectedApp is not null) return;
        SelectedApp = Apps.FirstOrDefault(a => a.Name == previous.Name && a.Version == previous.Version && a.Kind == previous.Kind);
    }

    /// <summary>Salva em CSV ou texto a lista que está na tela (pesquisa, filtro e ordem atuais).</summary>
    private void Export()
    {
        var apps = AppsView.Cast<InstalledApp>().ToList();
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = L.T("Exportar lista de programas"),
            FileName = L.T("Programas instalados") + " " + DateTime.Now.ToString("yyyy-MM-dd"),
            Filter = L.T("Planilha CSV") + " (*.csv)|*.csv|" + L.T("Texto") + " (*.txt)|*.txt",
            AddExtension = true
        };
        if (dlg.ShowDialog(Owner) != true) return;
        try
        {
            ProgramListExport.Save(dlg.FileName, apps);
            StatusText = L.P(apps.Count, "{0} programa exportado para ", "{0} programas exportados para ") + dlg.FileName;
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao exportar a lista de programas", ex);
            ConfirmDialog.Show(Owner, L.T("Não foi possível exportar"), ex.Message, "OK", info: true);
        }
    }

    private static Task LoadIconsAsync(IEnumerable<InstalledApp> apps, CancellationToken ct) => Task.Run(() =>
    {
        foreach (var app in apps)
        {
            if (ct.IsCancellationRequested) return;
            var icon = IconExtractor.GetIcon(app);
            if (icon is null) continue;
            Application.Current?.Dispatcher.BeginInvoke(() => app.Icon = icon, System.Windows.Threading.DispatcherPriority.Background);
        }
    }, ct);

    // ------------------------------------------------------------------------------------------------ uninstall flow

    private Window? Owner => Application.Current?.MainWindow;

    private async Task UninstallFlowAsync(bool scanOnly, bool forceRemoval)
    {
        var app = SelectedApp;
        if (app is null || IsBusy) return;

        if (!scanOnly)
        {
            var title = forceRemoval ? L.T("Remover à força") : L.T("Desinstalar");
            var msg = forceRemoval
                ? L.T("O desinstalador oficial será ignorado. O LiberaEspaço vai finalizar processos, varrer o sistema e remover diretamente os arquivos, pastas e chaves de registro de:\n\n") + app.Name +
                  L.T("\n\nUse isto quando o desinstalador original estiver quebrado ou ausente.")
                : L.T("Executar o desinstalador de:\n\n") + app.Name + (app.Publisher.Length > 0 ? "\n" + app.Publisher : "") +
                  "\n\n" + (QuietMode ? L.T("Modo silencioso ativado: o desinstalador tentará rodar sem perguntas.") : L.T("O desinstalador do fabricante será aberto; siga as instruções dele.")) +
                  L.T("\n\nAo terminar, será feita a varredura profunda de resquícios.");
            if (!ConfirmDialog.Ask(forceRemoval ? "programs.force-remove" : "programs.uninstall", title, msg, forceRemoval ? L.T("Remover à força") : L.T("Desinstalar"), danger: forceRemoval)) return;
        }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsBusy = true;
        try
        {
            var notRemoved = false;
            if (!scanOnly && !forceRemoval)
            {
                BusyTitle = L.T("Desinstalando ") + app.Name;
                BusyText = app.Kind == AppKind.StoreApp
                    ? L.T("Removendo o pacote da Microsoft Store…")
                    : L.T("Aguardando o desinstalador do fabricante terminar…");
                var outcome = await UninstallService.RunAsync(app, QuietMode, ct);
                StatusText = outcome.Message;
                if (!outcome.Started)
                {
                    IsBusy = false;
                    var go = ConfirmDialog.Show(Owner, L.T("Desinstalador indisponível"),
                        outcome.Message + L.T("\n\nDeseja remover à força? Processos serão finalizados e os arquivos e registros do programa serão apagados diretamente."),
                        L.T("Remover à força"), danger: true);
                    if (!go) return;
                    forceRemoval = true;
                    IsBusy = true;
                }
                else if (outcome.Result == UninstallResult.Interrupted) ct.ThrowIfCancellationRequested();
                else if (outcome.Result != UninstallResult.Removed)
                {
                    notRemoved = true;
                    IsBusy = false;
                    var cancelled = outcome.Result == UninstallResult.Cancelled;
                    if (!ConfirmDialog.Show(Owner, cancelled ? L.T("Desinstalação cancelada") : L.T("O programa continua instalado"),
                            cancelled ? L.T("O desinstalador foi cancelado. Deseja mesmo assim varrer resquícios deste programa?")
                                      : outcome.Message + "\n\n" + L.T("A varredura vai listar arquivos que o programa ainda usa. Deseja varrer mesmo assim?"),
                            L.T("Varrer"), danger: !cancelled)) return;
                    IsBusy = true;
                }
            }

            if (forceRemoval)
            {
                BusyTitle = L.T("Preparando remoção forçada");
                BusyText = L.T("Finalizando processos do programa…");
                await Task.Run(() => KillAppProcesses(app), ct);
            }

            if (!scanOnly && !notRemoved) SettingsService.AddUninstalled(1);
            await ScanCoreAsync(app, forceRemoval, stillInstalled: scanOnly || notRemoved, ct);
        }
        catch (OperationCanceledException)
        {
            StatusText = L.T("Operação cancelada.");
        }
        catch (Exception ex)
        {
            Log.Error("Falha no fluxo de desinstalação", ex);
            StatusText = L.T("Erro: ") + ex.Message;
            ConfirmDialog.Show(Owner, L.T("Erro"), ex.Message, "OK", info: true);
        }
        finally
        {
            IsBusy = false;
            _cts = null;
            if (!scanOnly) _ = LoadAsync();
        }
    }

    private async Task ScanAndShowAsync(InstalledApp app, bool forceRemoval, bool stillInstalled)
    {
        if (IsBusy) return;
        _cts = new CancellationTokenSource();
        IsBusy = _busyReadOnly = true;
        try { await ScanCoreAsync(app, forceRemoval, stillInstalled, _cts.Token); }
        catch (OperationCanceledException) { StatusText = L.T("Varredura cancelada."); }
        catch (Exception ex) { Log.Error("Falha na varredura", ex); StatusText = L.T("Erro: ") + ex.Message; }
        finally { IsBusy = false; _cts = null; }
    }

    private async Task ScanCoreAsync(InstalledApp app, bool forceRemoval, bool stillInstalled, CancellationToken ct)
    {
        BusyTitle = L.T("Varredura profunda: ") + app.Name;
        BusyText = L.T("Iniciando…");
        var progress = new Progress<string>(s => BusyText = s);
        var started = DateTime.Now;
        var items = await LeftoverScanner.ScanAsync(app, progress, ct);

        // entrada quebrada é resto de programa: não há nada funcionando para proteger
        stillInstalled = stillInstalled && !app.IsBroken;
        _resultsApp = app;
        _batchApps = null;
        _resultsStillInstalled = stillInstalled;
        _resultsForceRemoval = forceRemoval;
        ResultsIsForce = forceRemoval || ForceMode;
        Leftovers.Clear();
        foreach (var i in items)
        {
            if (stillInstalled) i.IsSelected = false;
            i.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(LeftoverItem.IsSelected)) UpdateResultsSummary(); };
            Leftovers.Add(i);
        }
        RemovalReport = "";
        ResultsTitle = L.T("Resquícios de ") + app.Name;
        var bytes = items.Sum(i => i.SizeBytes);
        ResultsSubtitle = items.Count == 0
            ? L.T("Nenhum resquício encontrado. O sistema está limpo deste programa.")
            : items.Count + L.T(" itens encontrados em ") + (DateTime.Now - started).TotalSeconds.ToString("0.#") + " s" + (bytes > 0 ? " • " + Format.Bytes(bytes) + L.T(" em disco") : "") +
              (stillInstalled
                  ? ". " + L.T("O programa continua instalado: a lista inclui arquivos em uso e vem toda desmarcada.")
                  : L.T(". Revise a lista: itens de confiança baixa vêm desmarcados."));
        UpdateResultsSummary();
        IsResultsOpen = true;
        StatusText = L.T("Varredura concluída: ") + items.Count + L.T(" resquícios de ") + app.Name + ".";
        Log.Info("Varredura de '" + app.Name + "': " + items.Count + " itens.");
    }

    private async Task RemoveSelectedAsync()
    {
        var app = _resultsApp;
        if ((app is null && _batchApps is null) || IsBusy) return;
        var selected = Leftovers.Where(i => i.IsSelected && !IsDone(i)).ToList();
        var resultsName = app?.Name ?? L.P(_batchApps!.Count, "{0} programa", "{0} programas");
        if (selected.Count == 0) return;

        var force = ForceMode || _resultsForceRemoval;
        bool ForceFor(string owner) => force || _batchForced.Contains(owner);
        var stillInstalled = app is null ? _batchScanOnly : _resultsStillInstalled;
        var bytes = selected.Sum(i => i.SizeBytes);
        var lowCount = selected.Count(i => i.Confidence == Confidence.Low);
        var msg = L.P(selected.Count, "Remover {0} item de ", "Remover {0} itens de ") + resultsName + (bytes > 0 ? " (" + Format.Bytes(bytes) + ")" : "") + "?" +
                  L.T("\n\nArquivos e pastas vão para a Lixeira; o que não couber nela é apagado de vez. Chaves de registro ganham backup antes da exclusão.") +
                  (lowCount > 0 ? "\n\n" + L.P(lowCount, "Atenção: {0} item de confiança baixa está marcado. Confira se é mesmo do programa.", "Atenção: {0} itens de confiança baixa estão marcados. Confira se são mesmo do programa.") : "") +
                  (stillInstalled ? "\n\n" + (app is null ? L.T("Atenção: estes programas não foram desinstalados. Remover estes itens pode fazer com que parem de funcionar.") : L.T("Atenção: este programa não foi desinstalado. Remover estes itens pode fazer com que pare de funcionar.")) : "") +
                  (force || (app is null && selected.Any(i => ForceFor(i.Owner))) ? L.T("\n\nModo forçado: processos em uso serão finalizados, a posse dos arquivos será tomada e o que não puder ser apagado agora será agendado para a próxima reinicialização.") : "");
        if (!ConfirmDialog.Ask(stillInstalled ? "programs.remove-scanned" : "programs.remove-leftovers", L.T("Confirmar remoção"), msg, L.P(selected.Count, "Remover {0} item", "Remover {0} itens"), danger: true)) return;

        _cts = new CancellationTokenSource();
        IsBusy = true;
        BusyTitle = L.T("Removendo resquícios de ") + resultsName;
        BusyText = L.T("Preparando…");
        try
        {
            var progress = new Progress<string>(s => BusyText = s);
            RemovalSummary summary;
            if (app is not null) summary = await RemovalService.RemoveAsync(selected, force, app.Name, progress, _cts.Token);
            else
            {
                // lote: cada programa ganha sua própria sessão de backup e a proteção contra itens de outros programas
                summary = new RemovalSummary();
                foreach (var group in selected.GroupBy(i => i.Owner))
                {
                    var part = await RemovalService.RemoveAsync(group.ToList(), ForceFor(group.Key), group.Key, progress, _cts.Token);
                    summary.Removed += part.Removed;
                    summary.Scheduled += part.Scheduled;
                    summary.Failed += part.Failed;
                    summary.BytesFreed += part.BytesFreed;
                    summary.Recycled += part.Recycled;
                    if (Directory.Exists(part.BackupFolder)) summary.BackupFolder = Path.GetDirectoryName(part.BackupFolder) ?? part.BackupFolder;
                }
            }
            if (summary.BytesFreed > 0) SettingsService.AddRecycled(summary.BytesFreed);
            foreach (var i in selected.Where(IsDone)) i.IsSelected = false;
            UpdateResultsSummary();

            RemovalReport = summary.Removed + L.T(" removidos") +
                            (summary.Scheduled > 0 ? " • " + summary.Scheduled + L.T(" agendados para a reinicialização") : "") +
                            (summary.Failed > 0 ? " • " + summary.Failed + L.T(" falharam") : "") +
                            (summary.BytesFreed > 0 ? " • " + Format.Bytes(summary.BytesFreed) + L.T(" liberados") : "") +
                            (Directory.Exists(summary.BackupFolder) ? L.T(" • backup do registro em ") + summary.BackupFolder : "");
            StatusText = RemovalReport;
            if (summary.RebootRecommended)
                ConfirmDialog.Show(Owner, L.T("Reinicialização recomendada"),
                    summary.Scheduled + L.T(" itens estavam em uso e serão apagados na próxima reinicialização do Windows."), "OK", info: true);
        }
        catch (OperationCanceledException) { StatusText = L.T("Remoção cancelada."); UpdateResultsSummary(); }
        catch (Exception ex) { Log.Error("Falha na remoção", ex); StatusText = L.T("Erro: ") + ex.Message; }
        finally { IsBusy = false; _cts = null; }
    }

    /// <summary>Finaliza os processos do programa antes da remoção forçada.</summary>
    private static void KillAppProcesses(InstalledApp app)
    {
        // uma pasta rasa demais ("C:\", "C:\Program Files") finalizaria processos de outros programas
        static bool Specific(string dir) => dir.TrimEnd('\\').Count(c => c == '\\') >= 2 && !dir.Contains("\\Windows", StringComparison.OrdinalIgnoreCase);

        if (Directory.Exists(app.InstallLocation) && Specific(app.InstallLocation)) ProcessUtil.KillProcessesUnder(app.InstallLocation);
        var (exe, _) = CommandLine.Split(Environment.ExpandEnvironmentVariables(app.UninstallString));
        var dir = Path.IsPathRooted(exe) ? Path.GetDirectoryName(exe) : null;
        if (dir is not null && Directory.Exists(dir) && Specific(dir)) ProcessUtil.KillProcessesUnder(dir);
    }

    /// <summary>"• A\n• B\n… e mais 3"</summary>
    private static string BulletList(IReadOnlyCollection<string> names, int max = 12)
        => string.Join("\n", names.Take(max).Select(n => "• " + n)) + (names.Count > max ? "\n" + L.F("… e mais {0}", names.Count - max) : "");

    /// <summary>Desinstala os programas marcados, um depois do outro, e varre os resquícios de todos juntos.</summary>
    private async Task BatchUninstallAsync()
    {
        var apps = Apps.Where(a => a.IsChecked).ToList();
        if (apps.Count == 0 || IsBusy) return;
        if (apps.Count == 1)
        {
            SelectedApp = apps[0];
            await UninstallFlowAsync(scanOnly: false, forceRemoval: false);
            return;
        }

        var msg = L.F("Desinstalar {0} programas, um depois do outro?", apps.Count) + "\n\n" +
                  BulletList(apps.Select(a => a.Name).ToList()) + "\n\n" +
                  (QuietMode ? L.T("Modo silencioso ativado: cada desinstalador tentará rodar sem perguntas.")
                             : L.T("O desinstalador de cada fabricante será aberto; siga as instruções de cada um.")) + "\n\n" +
                  L.T("No fim, os resquícios de todos são varridos juntos para você revisar antes de remover.");
        if (!ConfirmDialog.Ask("programs.batch-uninstall", L.T("Desinstalar em lote"), msg, L.F("Desinstalar {0}", apps.Count), danger: true)) return;

        _cts = new CancellationTokenSource();
        IsBusy = true;
        var done = new List<InstalledApp>();
        var broken = new List<(InstalledApp App, string Message)>();
        var forced = new List<InstalledApp>();
        var problems = new List<string>();
        try
        {
            var n = 0;
            foreach (var app in apps)
            {
                if (_cts.IsCancellationRequested) break;
                n++;
                BusyTitle = L.F("Desinstalando {0} de {1}: {2}", n, apps.Count, app.Name);
                BusyText = app.Kind == AppKind.StoreApp ? L.T("Removendo o pacote da Microsoft Store…") : L.T("Aguardando o desinstalador do fabricante terminar…");
                var outcome = await UninstallService.RunAsync(app, QuietMode, _cts.Token);
                app.IsChecked = false;
                Log.Info("Lote: " + app.Name + " → " + outcome.Result + ": " + outcome.Message);
                switch (outcome.Result)
                {
                    case UninstallResult.Removed:
                        done.Add(app);
                        SettingsService.AddUninstalled(1);
                        break;
                    case UninstallResult.NotStarted: broken.Add((app, outcome.Message)); break;
                    case UninstallResult.Cancelled: problems.Add(app.Name + ": " + L.T("desinstalação cancelada")); break;
                    case UninstallResult.Interrupted: problems.Add(app.Name + ": " + L.T("interrompido; o desinstalador pode continuar aberto")); break;
                    default: problems.Add(app.Name + ": " + outcome.Message); break;
                }
            }

            var cancelled = _cts.IsCancellationRequested;
            if (broken.Count > 0 && !cancelled && ConfirmDialog.Show(Owner, L.T("Desinstalador indisponível"),
                    L.P(broken.Count, "{0} programa está sem um desinstalador que funcione:", "{0} programas estão sem um desinstalador que funcione:") + "\n\n" +
                    BulletList(broken.Select(b => b.App.Name).ToList()) +
                    L.T("\n\nDeseja remover à força? Processos serão finalizados e os arquivos e registros do programa serão apagados diretamente."),
                    L.T("Remover à força"), danger: true))
            {
                BusyTitle = L.T("Preparando remoção forçada");
                BusyText = L.T("Finalizando processos do programa…");
                forced.AddRange(broken.Select(b => b.App));
                await Task.Run(() => forced.ForEach(KillAppProcesses));
                SettingsService.AddUninstalled(forced.Count);
            }
            else problems.AddRange(broken.Select(b => b.App.Name + ": " + b.Message.ReplaceLineEndings(" ")));

            var targets = done.Concat(forced).ToList();
            if (cancelled)
            {
                StatusText = L.T("Desinstalação em lote cancelada.");
                // o que já foi desinstalado não pode ficar sem a varredura: a lista de programas não o mostra mais
                if (targets.Count == 0 || !ConfirmDialog.Show(Owner, L.T("Desinstalação em lote cancelada."),
                        L.P(targets.Count, "{0} programa já tinha sido desinstalado:", "{0} programas já tinham sido desinstalados:") + "\n\n" +
                        BulletList(targets.Select(a => a.Name).ToList()) + "\n\n" + L.T("Deseja varrer os resquícios deles?"),
                        L.T("Varrer"), cancelText: L.T("Agora não"))) return;
                _cts = new CancellationTokenSource();
            }

            if (targets.Count == 0)
            {
                StatusText = L.T("Nenhum programa foi desinstalado.");
                ConfirmDialog.Show(Owner, L.T("Nenhum programa foi desinstalado."), BulletList(problems), "OK", info: true);
                return;
            }

            // o nome identifica o dono do resquício: se um homônimo foi desinstalado normalmente, vale a remoção normal
            var forcedNames = forced.Select(a => a.Name).Except(done.Select(a => a.Name)).ToHashSet();
            var found = await ScanBatchCoreAsync(targets, forcedNames, scanOnly: false, problems, _cts.Token);
            StatusText = L.F("Lote concluído: {0} de {1} programas desinstalados, {2} resquícios encontrados.", targets.Count, apps.Count, found);
        }
        catch (OperationCanceledException) { StatusText = L.T("Varredura cancelada."); }
        catch (Exception ex)
        {
            Log.Error("Falha na desinstalação em lote", ex);
            StatusText = L.T("Erro: ") + ex.Message;
        }
        finally
        {
            IsBusy = false;
            _cts = null;
            _ = LoadAsync();
        }
    }

    /// <summary>Procura os resquícios dos programas marcados sem executar nenhum desinstalador.</summary>
    private async Task BatchScanAsync()
    {
        var apps = Apps.Where(a => a.IsChecked).ToList();
        if (apps.Count == 0 || IsBusy) return;
        if (apps.Count == 1)
        {
            SelectedApp = apps[0];
            await UninstallFlowAsync(scanOnly: true, forceRemoval: false);
            return;
        }
        await ScanBatchAndShowAsync(apps, [], scanOnly: true);
    }

    private async Task ScanBatchAndShowAsync(IReadOnlyList<InstalledApp> apps, HashSet<string> forced, bool scanOnly)
    {
        if (IsBusy) return;
        _cts = new CancellationTokenSource();
        IsBusy = _busyReadOnly = true;
        try
        {
            var found = await ScanBatchCoreAsync(apps, forced, scanOnly, [], _cts.Token);
            StatusText = L.F("Varredura de {0} programas concluída: {1} itens encontrados.", apps.Count, found);
        }
        catch (OperationCanceledException) { StatusText = L.T("Varredura cancelada."); }
        catch (Exception ex) { Log.Error("Falha na varredura em lote", ex); StatusText = L.T("Erro: ") + ex.Message; }
        finally { IsBusy = false; _cts = null; }
    }

    /// <summary>Varre vários programas e mostra tudo numa lista só, cada item com o seu dono. Devolve quantos itens achou.</summary>
    private async Task<int> ScanBatchCoreAsync(IReadOnlyList<InstalledApp> apps, HashSet<string> forced, bool scanOnly, List<string> problems, CancellationToken ct)
    {
        var started = DateTime.Now;
        var all = new List<LeftoverItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var progress = new Progress<string>(t => BusyText = t);
        var scanned = 0;
        try
        {
            foreach (var app in apps)
            {
                BusyTitle = L.F("Varredura {0} de {1}: {2}", scanned + 1, apps.Count, app.Name);
                foreach (var i in await LeftoverScanner.ScanAsync(app, progress, ct))
                {
                    // um mesmo resquício encontrado para dois programas fica com o primeiro
                    if (!seen.Add(i.Key)) continue;
                    i.Owner = app.Name;
                    // o programa continua instalado: só entra na remoção o que o usuário marcar
                    if (scanOnly) i.IsSelected = false;
                    all.Add(i);
                }
                scanned++;
            }
        }
        // cancelada no meio: mostra o que já foi encontrado
        catch (OperationCanceledException) when (scanned > 0) { }

        _resultsApp = null;
        _batchApps = apps;
        _batchForced = forced;
        _batchScanOnly = scanOnly;
        _resultsForceRemoval = false;
        ResultsIsForce = ForceMode || forced.Count > 0;
        Leftovers.Clear();
        foreach (var i in all)
        {
            i.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(LeftoverItem.IsSelected)) UpdateResultsSummary(); };
            Leftovers.Add(i);
        }
        RemovalReport = "";
        ResultsTitle = scanOnly ? L.F("Itens de {0} programas", apps.Count) : L.P(apps.Count, "Resquícios de {0} programa", "Resquícios de {0} programas");
        var bytes = all.Sum(i => i.SizeBytes);
        ResultsSubtitle = (all.Count == 0
                ? L.T("Nenhum resquício encontrado.")
                : L.F("{0} itens encontrados em {1:0.#} s", all.Count, (DateTime.Now - started).TotalSeconds) + (bytes > 0 ? " • " + Format.Bytes(bytes) + " " + L.T("em disco") : "") +
                  ". " + (scanOnly
                      ? L.T("Nada foi desinstalado: a lista inclui arquivos em uso pelos programas e vem toda desmarcada.")
                      : L.T("Cada item mostra a qual programa pertence. Itens de confiança baixa vêm desmarcados."))) +
            (scanned < apps.Count ? "\n" + L.F("Varredura interrompida: {0} de {1} programas verificados.", scanned, apps.Count) : "") +
            (problems.Count > 0 ? "\n" + L.T("Não desinstalados: ") + string.Join("; ", problems) : "");
        UpdateResultsSummary();
        IsResultsOpen = true;
        return all.Count;
    }

    private async Task CreateRestorePointAsync()
    {
        if (IsBusy) return;
        if (!ConfirmDialog.Ask("programs.restore-point", L.T("Ponto de restauração"),
                L.T("Criar um ponto de restauração do sistema agora? Isso permite desfazer alterações no registro e em arquivos do sistema caso algo dê errado.\n\nPode levar de alguns segundos a um minuto."),
                L.T("Criar ponto"))) return;
        IsBusy = true;
        BusyTitle = L.T("Criando ponto de restauração");
        BusyText = L.T("Aguarde, o Windows está gravando o estado atual…");
        try
        {
            var (ok, message) = await UninstallService.CreateRestorePointAsync(L.T("LiberaEspaço ") + DateTime.Now.ToString(L.T("dd/MM HH:mm")));
            StatusText = message;
            ConfirmDialog.Show(Owner, ok ? L.T("Ponto de restauração criado") : L.T("Não foi possível criar o ponto"), message, "OK", info: true);
        }
        catch (Exception ex) { Log.Error("Falha ao criar ponto de restauração", ex); StatusText = L.T("Erro: ") + ex.Message; }
        finally { IsBusy = false; }
    }
}

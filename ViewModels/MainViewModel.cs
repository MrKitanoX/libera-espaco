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
    private bool _resultsForceRemoval;

    public MainViewModel()
    {
        AppsView = CollectionViewSource.GetDefaultView(Apps);
        AppsView.Filter = FilterApp;
        ApplySort();

        RefreshCommand = new RelayCommand(() => _ = LoadAsync(), () => !IsBusy && !IsLoading);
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
            ProcessUtil.GoogleSearch("o que é " + SelectedApp.Name + " é seguro remover");
        }, () => SelectedApp is not null);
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
            ProcessUtil.GoogleSearch("\"" + term + "\" " + (_resultsApp?.Name ?? ""));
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
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy && _cts is not null);
        CloseResultsCommand = new RelayCommand(() => IsResultsOpen = false, () => !IsBusy);
        SelectAllCommand = new RelayCommand(() => SetSelection(_ => true));
        SelectNoneCommand = new RelayCommand(() => SetSelection(_ => false));
        SelectSafeCommand = new RelayCommand(() => SetSelection(i => i.Confidence != Confidence.Low));
        RemoveSelectedCommand = new RelayCommand(() => _ = RemoveSelectedAsync(), () => IsResultsOpen && !IsBusy && Leftovers.Any(i => i.IsSelected && !IsDone(i)));
        RescanCommand = new RelayCommand(() => { if (_resultsApp is not null) _ = ScanAndShowAsync(_resultsApp, _resultsForceRemoval); }, () => _resultsApp is not null && !IsBusy);
        OpenLogCommand = new RelayCommand(() => ProcessUtil.OpenFolder(Log.LogDirectory));

        OpenCleanupCommand = new RelayCommand(() => _ = OpenCleanupAsync(), () => !IsBusy);
        CleanupRescanCommand = new RelayCommand(() => _ = AnalyzeCleanupAsync(), () => IsCleanupOpen && !IsCleanupScanning && !IsBusy);
        CleanSelectedCommand = new RelayCommand(() => _ = CleanSelectedAsync(), () => IsCleanupOpen && !IsCleanupScanning && !IsBusy && CleanupCategories.Any(c => c.IsSelected && c.IsAvailable));
        CloseCleanupCommand = new RelayCommand(() => { _cleanCts?.Cancel(); IsCleanupOpen = false; }, () => !IsBusy);
        CleanupSelectDefaultCommand = new RelayCommand(() => { foreach (var c in CleanupCategories) c.IsSelected = c.DefaultSelected && c.IsAvailable; });
        CleanupSelectAllCommand = new RelayCommand(() => { foreach (var c in CleanupCategories) c.IsSelected = c.IsAvailable; });
        CleanupSelectNoneCommand = new RelayCommand(() => { foreach (var c in CleanupCategories) c.IsSelected = false; });
        OpenBackupsCommand = new RelayCommand(() => { Directory.CreateDirectory(Log.BackupDirectory); ProcessUtil.OpenFolder(Log.BackupDirectory); });
        ClearSearchCommand = new RelayCommand(() => SearchText = "");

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
        new(SortMode.Name, "Nome"),
        new(SortMode.Publisher, "Fabricante"),
        new(SortMode.Size, "Tamanho"),
        new(SortMode.Date, "Data de instalação"),
    ];

    private KeyValuePair<SortMode, string> _selectedSort = new(SortMode.Name, "Nome");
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
        set { if (Set(ref _selectedApp, value)) { OnPropertyChanged(nameof(HasSelection)); OnPropertyChanged(nameof(SelectedCommandText)); RelayCommand.Refresh(); } }
    }
    public bool HasSelection => SelectedApp is not null;
    public string SelectedCommandText
    {
        get
        {
            if (SelectedApp is null) return "";
            if (SelectedApp.Kind == AppKind.StoreApp) return "Remove-AppxPackage " + SelectedApp.PackageFullName;
            return SelectedApp.UninstallString.Length > 0 ? SelectedApp.UninstallString : "(nenhum comando de desinstalação registrado)";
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
    public string ElevationText => IsElevated ? "Executando como administrador" : "Sem privilégios de administrador: remoções podem falhar";

    private void UpdateCounts()
    {
        var shown = AppsView.Cast<object>().Count();
        var total = Apps.Count;
        var bytes = Apps.Sum(a => a.EstimatedSizeBytes);
        CountText = shown == total
            ? total + " aplicativos • " + Format.Bytes(bytes)
            : shown + " de " + total + " aplicativos";
    }

    // ------------------------------------------------------------------------------------------------ options

    private bool _quietMode;
    public bool QuietMode { get => _quietMode; set => Set(ref _quietMode, value); }

    private bool _forceMode;
    public bool ForceMode { get => _forceMode; set => Set(ref _forceMode, value); }

    // ------------------------------------------------------------------------------------------------ busy / status

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) RelayCommand.Refresh(); } }

    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set { if (Set(ref _isLoading, value)) RelayCommand.Refresh(); } }

    private string _busyTitle = "";
    public string BusyTitle { get => _busyTitle; private set => Set(ref _busyTitle, value); }

    private string _busyText = "";
    public string BusyText { get => _busyText; private set => Set(ref _busyText, value); }

    private string _statusText = "Pronto.";
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }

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

    private static bool IsDone(LeftoverItem i) => i.Status == "Removido" || i.Status.StartsWith("Agendado", StringComparison.Ordinal);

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
            ? "Nenhum item selecionado"
            : selected.Count + " de " + pending.Count + " itens selecionados" + (bytes > 0 ? " • " + Format.Bytes(bytes) : "");
        RelayCommand.Refresh();
    }

    // ------------------------------------------------------------------------------------------------ commands

    public RelayCommand RefreshCommand { get; }
    public RelayCommand UninstallCommand { get; }
    public RelayCommand ScanOnlyCommand { get; }
    public RelayCommand ForceRemoveCommand { get; }
    public RelayCommand GoogleCommand { get; }
    public RelayCommand GoogleWhatIsCommand { get; }
    public RelayCommand GoogleLeftoverCommand { get; }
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
    public RelayCommand OpenCleanupCommand { get; }
    public RelayCommand CleanupRescanCommand { get; }
    public RelayCommand CleanSelectedCommand { get; }
    public RelayCommand CloseCleanupCommand { get; }
    public RelayCommand CleanupSelectDefaultCommand { get; }
    public RelayCommand CleanupSelectAllCommand { get; }
    public RelayCommand CleanupSelectNoneCommand { get; }

    // ------------------------------------------------------------------------------------------------ limpeza de espaço

    private CancellationTokenSource? _cleanCts;
    public ObservableCollection<CleanupCategory> CleanupCategories { get; } = [];

    private bool _isCleanupOpen;
    public bool IsCleanupOpen { get => _isCleanupOpen; private set { if (Set(ref _isCleanupOpen, value)) RelayCommand.Refresh(); } }

    private bool _isCleanupScanning;
    public bool IsCleanupScanning { get => _isCleanupScanning; private set { if (Set(ref _isCleanupScanning, value)) RelayCommand.Refresh(); } }

    private string _cleanupSummary = "";
    public string CleanupSummary { get => _cleanupSummary; private set => Set(ref _cleanupSummary, value); }

    private string _cleanupReport = "";
    public string CleanupReport { get => _cleanupReport; private set => Set(ref _cleanupReport, value); }

    private string _cleanupSubtitle = "";
    public string CleanupSubtitle { get => _cleanupSubtitle; private set => Set(ref _cleanupSubtitle, value); }

    private async Task OpenCleanupAsync()
    {
        if (CleanupCategories.Count == 0)
        {
            foreach (var c in CleanupService.BuildCategories())
            {
                c.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName is nameof(CleanupCategory.IsSelected) or nameof(CleanupCategory.SizeBytes) or nameof(CleanupCategory.IsScanning))
                        UpdateCleanupSummary();
                };
                CleanupCategories.Add(c);
            }
        }
        CleanupReport = "";
        IsCleanupOpen = true;
        await AnalyzeCleanupAsync();
    }

    private async Task AnalyzeCleanupAsync()
    {
        _cleanCts?.Cancel();
        _cleanCts = new CancellationTokenSource();
        var ct = _cleanCts.Token;
        IsCleanupScanning = true;
        CleanupSubtitle = "Analisando o tamanho de cada categoria…";
        foreach (var c in CleanupCategories) { c.Status = ""; c.Failed = false; }
        try
        {
            await CleanupService.AnalyzeAsync(CleanupCategories, ct);
            var total = CleanupCategories.Sum(c => c.SizeBytes);
            CleanupSubtitle = "Até " + Format.Bytes(total) + " podem ser liberados. Marque as categorias e clique em Limpar. Arquivos em uso são pulados automaticamente.";
        }
        catch (OperationCanceledException) { CleanupSubtitle = "Análise cancelada."; }
        catch (Exception ex) { Log.Error("Análise de limpeza falhou", ex); CleanupSubtitle = "Erro na análise: " + ex.Message; }
        finally
        {
            if (!ct.IsCancellationRequested || _cleanCts?.Token == ct) IsCleanupScanning = false;
            UpdateCleanupSummary();
        }
    }

    private void UpdateCleanupSummary()
    {
        var sel = CleanupCategories.Where(c => c.IsSelected && c.IsAvailable).ToList();
        var bytes = sel.Sum(c => c.SizeBytes);
        CleanupSummary = sel.Count == 0
            ? "Nenhuma categoria selecionada"
            : sel.Count + (sel.Count == 1 ? " categoria selecionada" : " categorias selecionadas") + " • " + Format.Bytes(bytes);
        RelayCommand.Refresh();
    }

    private async Task CleanSelectedAsync()
    {
        var selected = CleanupCategories.Where(c => c.IsSelected && c.IsAvailable).ToList();
        if (selected.Count == 0 || IsBusy) return;
        var bytes = selected.Sum(c => c.SizeBytes);
        var warnings = new List<string>();
        if (selected.Any(c => c.Kind == CleanupKind.RecycleBin)) warnings.Add("A Lixeira será esvaziada e os itens não poderão ser recuperados.");
        if (selected.Any(c => c.Id == "shaders")) warnings.Add("O cache de shaders será apagado: jogos podem engasgar nas primeiras partidas enquanto recompilam.");
        if (selected.Any(c => c.Kind == CleanupKind.WindowsUpdate)) warnings.Add("O serviço Windows Update será parado e reiniciado durante a limpeza.");
        if (selected.Any(c => c.Id == "browsers")) warnings.Add("Feche os navegadores antes para que todo o cache possa ser apagado (arquivos abertos são pulados).");
        var msg = "Limpar " + selected.Count + (selected.Count == 1 ? " categoria" : " categorias") + " (" + Format.Bytes(bytes) + ")?\n\n" +
                  string.Join("\n", selected.Select(c => "• " + c.Name + " — " + Format.Bytes(c.SizeBytes))) +
                  (warnings.Count > 0 ? "\n\n" + string.Join("\n", warnings) : "") +
                  "\n\nOs arquivos são apagados definitivamente (não vão para a Lixeira).";
        if (!ConfirmDialog.Show(Owner, "Liberar espaço", msg, "Limpar agora", danger: true)) return;

        _cts = new CancellationTokenSource();
        IsBusy = true;
        BusyTitle = "Liberando espaço";
        BusyText = "Preparando…";
        try
        {
            var progress = new Progress<string>(s => BusyText = s);
            var r = await CleanupService.CleanAsync(selected, progress, _cts.Token);
            CleanupReport = Format.Bytes(r.BytesFreed) + " liberados • " + r.FilesDeleted + " arquivos apagados" +
                            (r.FilesSkipped > 0 ? " • " + r.FilesSkipped + " em uso foram pulados (feche os programas e repita)" : "");
            StatusText = "Limpeza concluída: " + CleanupReport;
            Log.Info("Limpeza concluída: " + CleanupReport);
        }
        catch (OperationCanceledException) { StatusText = "Limpeza cancelada."; }
        catch (Exception ex) { Log.Error("Limpeza falhou", ex); StatusText = "Erro: " + ex.Message; }
        finally
        {
            IsBusy = false;
            _cts = null;
            UpdateCleanupSummary();
        }
    }
    public RelayCommand OpenBackupsCommand { get; }
    public RelayCommand ClearSearchCommand { get; }

    // ------------------------------------------------------------------------------------------------ loading

    public async Task LoadAsync()
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;
        IsLoading = true;
        StatusText = "Lendo programas instalados…";
        var previous = SelectedApp;
        try
        {
            var programs = await InstalledAppsService.GetProgramsAsync();
            if (ct.IsCancellationRequested) return;
            Apps.Clear();
            foreach (var a in programs) Apps.Add(a);
            UpdateCounts();
            if (previous is not null)
                SelectedApp = Apps.FirstOrDefault(a => a.Name == previous.Name && a.Version == previous.Version && a.Kind == previous.Kind);
            StatusText = programs.Count + " programas encontrados. Consultando a Microsoft Store…";
            _ = LoadIconsAsync(programs, ct);

            var store = await InstalledAppsService.GetStoreAppsAsync(ct);
            if (ct.IsCancellationRequested) return;
            foreach (var a in store) Apps.Add(a);
            UpdateCounts();
            StatusText = programs.Count + " programas e " + store.Count + " apps da Microsoft Store.";
            _ = LoadIconsAsync(store, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error("Falha ao carregar lista", ex);
            StatusText = "Erro ao carregar a lista: " + ex.Message;
        }
        finally { IsLoading = false; }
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
            var title = forceRemoval ? "Remover à força" : "Desinstalar";
            var msg = forceRemoval
                ? "O desinstalador oficial será ignorado. O LiberaEspaço vai finalizar processos, varrer o sistema e remover diretamente os arquivos, pastas e chaves de registro de:\n\n" + app.Name +
                  "\n\nUse isto quando o desinstalador original estiver quebrado ou ausente."
                : "Executar o desinstalador de:\n\n" + app.Name + (app.Publisher.Length > 0 ? "\n" + app.Publisher : "") +
                  "\n\n" + (QuietMode ? "Modo silencioso ativado: o desinstalador tentará rodar sem perguntas." : "O desinstalador do fabricante será aberto; siga as instruções dele.") +
                  "\n\nAo terminar, será feita a varredura profunda de resquícios.";
            if (!ConfirmDialog.Show(Owner, title, msg, forceRemoval ? "Remover à força" : "Desinstalar", danger: forceRemoval)) return;
        }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsBusy = true;
        try
        {
            if (!scanOnly && !forceRemoval)
            {
                BusyTitle = "Desinstalando " + app.Name;
                BusyText = app.Kind == AppKind.StoreApp
                    ? "Removendo o pacote da Microsoft Store…"
                    : "Aguardando o desinstalador do fabricante terminar…";
                var outcome = await UninstallService.RunAsync(app, QuietMode, ct);
                StatusText = outcome.Message;
                if (!outcome.Started)
                {
                    IsBusy = false;
                    var go = ConfirmDialog.Show(Owner, "Desinstalador indisponível",
                        outcome.Message + "\n\nDeseja remover à força? Processos serão finalizados e os arquivos e registros do programa serão apagados diretamente.",
                        "Remover à força", danger: true);
                    if (!go) return;
                    forceRemoval = true;
                    IsBusy = true;
                }
                else if (outcome.ExitCode == 1602)
                {
                    IsBusy = false;
                    if (!ConfirmDialog.Show(Owner, "Desinstalação cancelada", "O desinstalador foi cancelado. Deseja mesmo assim varrer resquícios deste programa?", "Varrer")) return;
                    IsBusy = true;
                }
            }

            if (forceRemoval)
            {
                BusyTitle = "Preparando remoção forçada";
                BusyText = "Finalizando processos do programa…";
                await Task.Run(() =>
                {
                    if (app.InstallLocation.Length > 0 && Directory.Exists(app.InstallLocation)) ProcessUtil.KillProcessesUnder(app.InstallLocation);
                    var (exe, _) = CommandLine.Split(Environment.ExpandEnvironmentVariables(app.UninstallString));
                    var dir = Path.IsPathRooted(exe) ? Path.GetDirectoryName(exe) : null;
                    if (dir is not null && Directory.Exists(dir) && !dir.Contains("\\Windows", StringComparison.OrdinalIgnoreCase)) ProcessUtil.KillProcessesUnder(dir);
                }, ct);
            }

            await ScanCoreAsync(app, forceRemoval, ct);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Operação cancelada.";
        }
        catch (Exception ex)
        {
            Log.Error("Falha no fluxo de desinstalação", ex);
            StatusText = "Erro: " + ex.Message;
            ConfirmDialog.Show(Owner, "Erro", ex.Message, "OK", info: true);
        }
        finally
        {
            IsBusy = false;
            _cts = null;
            if (!scanOnly) _ = LoadAsync();
        }
    }

    private async Task ScanAndShowAsync(InstalledApp app, bool forceRemoval)
    {
        if (IsBusy) return;
        _cts = new CancellationTokenSource();
        IsBusy = true;
        try { await ScanCoreAsync(app, forceRemoval, _cts.Token); }
        catch (OperationCanceledException) { StatusText = "Varredura cancelada."; }
        catch (Exception ex) { Log.Error("Falha na varredura", ex); StatusText = "Erro: " + ex.Message; }
        finally { IsBusy = false; _cts = null; }
    }

    private async Task ScanCoreAsync(InstalledApp app, bool forceRemoval, CancellationToken ct)
    {
        BusyTitle = "Varredura profunda: " + app.Name;
        BusyText = "Iniciando…";
        var progress = new Progress<string>(s => BusyText = s);
        var started = DateTime.Now;
        var items = await LeftoverScanner.ScanAsync(app, progress, ct);

        _resultsApp = app;
        _resultsForceRemoval = forceRemoval;
        ResultsIsForce = forceRemoval || ForceMode;
        Leftovers.Clear();
        foreach (var i in items)
        {
            i.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(LeftoverItem.IsSelected)) UpdateResultsSummary(); };
            Leftovers.Add(i);
        }
        RemovalReport = "";
        ResultsTitle = "Resquícios de " + app.Name;
        var bytes = items.Sum(i => i.SizeBytes);
        ResultsSubtitle = items.Count == 0
            ? "Nenhum resquício encontrado. O sistema está limpo deste programa."
            : items.Count + " itens encontrados em " + (DateTime.Now - started).TotalSeconds.ToString("0.#") + " s" + (bytes > 0 ? " • " + Format.Bytes(bytes) + " em disco" : "") +
              ". Revise a lista: itens de confiança baixa vêm desmarcados.";
        UpdateResultsSummary();
        IsResultsOpen = true;
        StatusText = "Varredura concluída: " + items.Count + " resquícios de " + app.Name + ".";
        Log.Info("Varredura de '" + app.Name + "': " + items.Count + " itens.");
    }

    private async Task RemoveSelectedAsync()
    {
        var app = _resultsApp;
        if (app is null || IsBusy) return;
        var selected = Leftovers.Where(i => i.IsSelected && !IsDone(i)).ToList();
        if (selected.Count == 0) return;

        var force = ForceMode || _resultsForceRemoval;
        var bytes = selected.Sum(i => i.SizeBytes);
        var lowCount = selected.Count(i => i.Confidence == Confidence.Low);
        var msg = "Remover permanentemente " + selected.Count + " itens de " + app.Name + (bytes > 0 ? " (" + Format.Bytes(bytes) + ")" : "") + "?" +
                  "\n\nArquivos e pastas são excluídos definitivamente (não vão para a Lixeira). Chaves de registro são exportadas para backup antes da exclusão." +
                  (lowCount > 0 ? "\n\nAtenção: " + lowCount + " itens de confiança BAIXA estão marcados. Confira se realmente pertencem ao programa." : "") +
                  (force ? "\n\nModo forçado: processos em uso serão finalizados, a posse dos arquivos será tomada e o que não puder ser apagado agora será agendado para a próxima reinicialização." : "");
        if (!ConfirmDialog.Show(Owner, "Confirmar remoção", msg, "Remover " + selected.Count + " itens", danger: true)) return;

        _cts = new CancellationTokenSource();
        IsBusy = true;
        BusyTitle = "Removendo resquícios de " + app.Name;
        BusyText = "Preparando…";
        try
        {
            var progress = new Progress<string>(s => BusyText = s);
            var summary = await RemovalService.RemoveAsync(selected, force, app.Name, progress, _cts.Token);
            foreach (var i in selected.Where(IsDone)) i.IsSelected = false;
            UpdateResultsSummary();

            RemovalReport = summary.Removed + " removidos" +
                            (summary.Scheduled > 0 ? " • " + summary.Scheduled + " agendados para a reinicialização" : "") +
                            (summary.Failed > 0 ? " • " + summary.Failed + " falharam" : "") +
                            (summary.BytesFreed > 0 ? " • " + Format.Bytes(summary.BytesFreed) + " liberados" : "") +
                            (Directory.Exists(summary.BackupFolder) ? " • backup do registro em " + summary.BackupFolder : "");
            StatusText = RemovalReport;
            if (summary.RebootRecommended)
                ConfirmDialog.Show(Owner, "Reinicialização recomendada",
                    summary.Scheduled + " itens estavam em uso e serão apagados na próxima reinicialização do Windows.", "OK", info: true);
        }
        catch (OperationCanceledException) { StatusText = "Remoção cancelada."; UpdateResultsSummary(); }
        catch (Exception ex) { Log.Error("Falha na remoção", ex); StatusText = "Erro: " + ex.Message; }
        finally { IsBusy = false; _cts = null; }
    }

    private async Task CreateRestorePointAsync()
    {
        if (IsBusy) return;
        if (!ConfirmDialog.Show(Owner, "Ponto de restauração",
                "Criar um ponto de restauração do sistema agora? Isso permite desfazer alterações no registro e em arquivos do sistema caso algo dê errado.\n\nPode levar de alguns segundos a um minuto.",
                "Criar ponto")) return;
        _cts = new CancellationTokenSource();
        IsBusy = true;
        BusyTitle = "Criando ponto de restauração";
        BusyText = "Aguarde, o Windows está gravando o estado atual…";
        try
        {
            var (ok, message) = await UninstallService.CreateRestorePointAsync("LiberaEspaço " + DateTime.Now.ToString("dd/MM HH:mm"));
            StatusText = message;
            ConfirmDialog.Show(Owner, ok ? "Ponto de restauração criado" : "Não foi possível criar o ponto", message, "OK", info: true);
        }
        finally { IsBusy = false; _cts = null; }
    }
}

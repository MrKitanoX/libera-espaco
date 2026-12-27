using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Services;
using LiberaEspaco.Views;

namespace LiberaEspaco.ViewModels;

// ==================================================================================================== atualizações

public sealed class UpdatesViewModel : PageViewModel
{
    public UpdatesViewModel()
    {
        Sort = new ListSort(CollectionViewSource.GetDefaultView(Items), null, o => ((UpdateItem)o).Name,
            SortOption.By<UpdateItem>(L.T("Nome"), i => i.Name),
            SortOption.By<UpdateItem>(L.T("Pendentes primeiro"), i => i.Done));
        CheckCommand = new RelayCommand(() => _ = CheckAsync(false), () => !IsBusy);
        AcceptAndCheckCommand = new RelayCommand(() =>
        {
            if (ConfirmDialog.Ask("updates.accept-terms", L.T("Aceitar os termos do winget"),
                    L.T("O winget exige que você aceite os contratos das fontes de pacotes (como a Microsoft Store) antes de procurar atualizações.\n\n") +
                    L.T("Ao continuar, o LiberaEspaço roda o winget aceitando esses contratos em seu nome."), L.T("Aceitar e procurar")))
                _ = CheckAsync(true);
        }, () => !IsBusy);
        UpdateSelectedCommand = new RelayCommand(() => _ = UpdateAsync(Items.Where(i => i.IsSelected && !i.Done).ToList()), () => !IsBusy && Items.Any(i => i.IsSelected && !i.Done));
        UpdateOneCommand = new RelayCommand(p => { if (p is UpdateItem i) _ = UpdateAsync([i]); }, p => p is UpdateItem i && !i.Done && !IsBusy);
        GoogleCommand = new RelayCommand(p => { if (p is UpdateItem i) ProcessUtil.GoogleSearch(i.Name + " " + i.Available + " " + L.T("novidades")); });
        InstallWingetCommand = new RelayCommand(() => ProcessUtil.OpenUrl("ms-windows-store://pdp/?productid=9NBLGGH4NNS1"));
    }

    protected override Task OnFirstShowAsync() => CheckAsync(false);

    public ObservableCollection<UpdateItem> Items { get; } = [];
    public ListSort Sort { get; }
    public RelayCommand CheckCommand { get; }
    /// <summary>F5 procura de novo.</summary>
    public RelayCommand RefreshCommand => CheckCommand;
    public RelayCommand AcceptAndCheckCommand { get; }
    public RelayCommand UpdateSelectedCommand { get; }
    public RelayCommand UpdateOneCommand { get; }
    public RelayCommand GoogleCommand { get; }
    public RelayCommand InstallWingetCommand { get; }

    /// <summary>Caixa do cabeçalho: true = todos marcados, false = nenhum, null = alguns. O WPF manda false ao clicar numa caixa parcial.</summary>
    public bool? AllSelected
    {
        get
        {
            var pending = Items.Where(i => !i.Done).ToList();
            var n = pending.Count(i => i.IsSelected);
            return n == 0 ? false : n == pending.Count ? true : null;
        }
        set
        {
            var select = AllSelected != true;
            foreach (var i in Items.Where(i => !i.Done).ToList()) i.IsSelected = select;
            UpdateSelection();
        }
    }

    public bool HasItems => Items.Count > 0;

    private bool _isUpToDate;
    /// <summary>A última consulta terminou bem e não achou nada para atualizar.</summary>
    public bool IsUpToDate { get => _isUpToDate; private set => Set(ref _isUpToDate, value); }

    private string _error = "";
    public string Error { get => _error; private set => Set(ref _error, value); }

    public string UpdateSelectedText
    {
        get
        {
            var n = Items.Count(i => i.IsSelected && !i.Done);
            return n == 0 ? L.T("Atualizar selecionados") : L.F("Atualizar {0}", n);
        }
    }

    private void UpdateSelection()
    {
        OnPropertyChanged(nameof(AllSelected));
        OnPropertyChanged(nameof(UpdateSelectedText));
        RelayCommand.Refresh();
    }

    private bool _includeUnknown;
    public bool IncludeUnknown
    {
        get => _includeUnknown;
        // a opção muda o que o winget lista: procura de novo na hora
        set { if (Set(ref _includeUnknown, value) && !IsBusy) _ = CheckAsync(false); }
    }

    private bool _wingetMissing;
    public bool WingetMissing { get => _wingetMissing; private set => Set(ref _wingetMissing, value); }

    private bool _needsAgreement;
    public bool NeedsAgreement { get => _needsAgreement; private set => Set(ref _needsAgreement, value); }

    private string _summary = "";
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    private async Task CheckAsync(bool acceptAgreements)
    {
        await RunBusyAsync(L.T("Procurando atualizações pelo winget…"), async ct =>
        {
            var r = await UpdatesService.ListAsync(IncludeUnknown, acceptAgreements, ct);
            WingetMissing = r.WingetMissing;
            NeedsAgreement = r.NeedsAgreement;
            Items.Clear();
            foreach (var i in r.Items)
            {
                i.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(UpdateItem.IsSelected) or nameof(UpdateItem.Done)) UpdateSelection(); };
                Items.Add(i);
            }
            Error = r.Error;
            IsUpToDate = !r.WingetMissing && !r.NeedsAgreement && r.Error.Length == 0 && Items.Count == 0;
            OnPropertyChanged(nameof(HasItems));
            UpdateSelection();
            Summary = r.WingetMissing ? L.T("O winget (Instalador de Aplicativo) não está instalado.")
                : r.NeedsAgreement ? L.T("O winget precisa que você aceite os termos das fontes de pacotes.")
                : r.Error.Length > 0 ? L.T("Erro do winget: ") + r.Error
                : Items.Count == 0 ? L.T("Tudo em dia: nenhum programa com atualização pelo winget.")
                : Items.Count + (Items.Count == 1 ? L.T(" programa com atualização disponível.") : L.T(" programas com atualização disponível."));
            Status(Summary);
        }, readOnly: true);
    }

    private async Task UpdateAsync(List<UpdateItem> items)
    {
        if (items.Count == 0) return;
        var msg = L.T("Atualizar ") + items.Count + (items.Count == 1 ? L.T(" programa") : L.T(" programas")) + L.T(" pelo winget?\n\n") +
                  string.Join("\n", items.Take(10).Select(i => "• " + i.Name + "  " + i.VersionText)) + (items.Count > 10 ? "\n…" : "") +
                  L.T("\n\nCada instalador roda em modo silencioso. Ao continuar, você aceita os termos de licença desses pacotes. Feche os programas antes de atualizar.");
        if (!ConfirmDialog.Ask("updates.upgrade", L.T("Atualizar programas"), msg, L.T("Atualizar"))) return;

        await RunBusyAsync(L.T("Atualizando…"), async ct =>
        {
            int ok = 0, n = 0;
            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                n++;
                Progress = (n - 1) * 100.0 / items.Count;
                BusyText = L.T("Atualizando ") + item.Name + " (" + n + L.T(" de ") + items.Count + ")…";
                item.IsRunning = true;
                item.Status = L.T("Atualizando…");
                bool success;
                string message;
                try { (success, message) = await UpdatesService.UpgradeAsync(item, line => Ui(() => { if (item.IsRunning) item.Status = line; }), ct); }
                catch (OperationCanceledException)
                {
                    item.Failed = true;
                    item.Status = L.T("Interrompido: confira se o programa ainda abre");
                    throw;
                }
                finally { item.IsRunning = false; }
                item.Status = message;
                item.Failed = !success;
                item.Done = success;
                if (success) { ok++; item.IsSelected = false; }
                Log.Info("winget " + item.Id + ": " + message);
            }
            Status(ok + L.T(" de ") + items.Count + L.T(" programas atualizados."));
        });
    }
}

// ==================================================================================================== menu de contexto e extensões

public sealed class ExtrasViewModel : PageViewModel
{
    public ExtrasViewModel()
    {
        MenuView = CollectionViewSource.GetDefaultView(MenuItems);
        MenuView.Filter = o => o is ContextMenuItem i && (ShowMicrosoft || !i.IsMicrosoft) && Matches(i.SearchBlob);
        ExtensionsView = CollectionViewSource.GetDefaultView(Extensions);
        ExtensionsView.Filter = o => o is BrowserExtension e && Matches(e.SearchBlob);
        ExtensionsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(BrowserExtension.Where)));
        MenuSort = new ListSort(MenuView, null, o => ((ContextMenuItem)o).Name,
            SortOption.By<ContextMenuItem>(L.T("Nome"), i => i.Name),
            SortOption.By<ContextMenuItem>(L.T("Fabricante"), i => i.Publisher.Length > 0 ? i.Publisher : null),
            SortOption.By<ContextMenuItem>(L.T("Ativos primeiro"), i => i.IsEnabled, descending: true));
        ExtensionsSort = new ListSort(ExtensionsView, o => ((BrowserExtension)o).Where, o => ((BrowserExtension)o).Name,
            SortOption.By<BrowserExtension>(L.T("Mais permissões"), e => e.RiskyPermissions.Count, descending: true),
            SortOption.By<BrowserExtension>(L.T("Nome"), e => e.Name),
            SortOption.By<BrowserExtension>(L.T("Ativos primeiro"), e => e.IsEnabled, descending: true));

        RefreshCommand = new RelayCommand(() => _ = LoadAsync(), () => !IsBusy);
        ToggleMenuCommand = new RelayCommand(p => ToggleMenu(p as ContextMenuItem), p => p is ContextMenuItem i && i.CanToggle);
        RestartExplorerCommand = new RelayCommand(() =>
        {
            if (ConfirmDialog.Ask("extras.restart-explorer", L.T("Reiniciar o Explorer"), L.T("A barra de tarefas e as janelas de pastas vão fechar e reabrir em alguns segundos. Os programas abertos não são afetados."), L.T("Reiniciar")))
                _ = RestartExplorerAsync();
        });
        OpenManagerCommand = new RelayCommand(p => { if (p is BrowserExtension e) BrowserExtensionsService.OpenManager(e); });
        GoogleMenuCommand = new RelayCommand(p => { if (p is ContextMenuItem i) ProcessUtil.GoogleSearch("\"" + i.Name + "\" " + L.T("menu de contexto") + " " + i.PublisherText); });
        GoogleExtensionCommand = new RelayCommand(p => { if (p is BrowserExtension e) ProcessUtil.GoogleSearch("\"" + e.Name + "\" " + L.F("extensão {0} é segura", e.Browser)); });
        OpenMenuKeyCommand = new RelayCommand(p =>
        {
            if (p is not ContextMenuItem i) return;
            if (i.Type == "verb" && i.Keys.Count > 0) ProcessUtil.OpenRegistryKey(i.Keys[0]);
            else if (File.Exists(i.FilePath)) ProcessUtil.OpenFolder(i.FilePath);
            else if (i.Clsid.Length > 0) ProcessUtil.OpenRegistryKey(@"HKEY_CLASSES_ROOT\CLSID\" + i.Clsid);
        });
        ClearSearchCommand = new RelayCommand(() => SearchText = "");
    }

    protected override Task OnFirstShowAsync() => LoadAsync();

    public ObservableCollection<ContextMenuItem> MenuItems { get; } = [];
    public ObservableCollection<BrowserExtension> Extensions { get; } = [];
    public ICollectionView MenuView { get; }
    public ICollectionView ExtensionsView { get; }
    public ListSort MenuSort { get; }
    public ListSort ExtensionsSort { get; }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand ToggleMenuCommand { get; }
    public RelayCommand RestartExplorerCommand { get; }
    public RelayCommand OpenManagerCommand { get; }
    public RelayCommand GoogleMenuCommand { get; }
    public RelayCommand GoogleExtensionCommand { get; }
    public RelayCommand OpenMenuKeyCommand { get; }
    public RelayCommand ClearSearchCommand { get; }

    private bool _showMenu = true;
    public bool ShowMenu { get => _showMenu; set { if (Set(ref _showMenu, value)) OnPropertyChanged(nameof(ShowExtensions)); } }
    public bool ShowExtensions { get => !ShowMenu; set => ShowMenu = !value; }

    private bool _showMicrosoft;
    public bool ShowMicrosoft { get => _showMicrosoft; set { if (Set(ref _showMicrosoft, value)) RefreshViews(); } }

    private string _searchText = "";
    public string SearchText { get => _searchText; set { if (Set(ref _searchText, value)) RefreshViews(); } }

    private bool _isMenuEmpty, _isExtEmpty;
    public bool IsMenuEmpty { get => _isMenuEmpty; private set => Set(ref _isMenuEmpty, value); }
    public bool IsExtEmpty { get => _isExtEmpty; private set => Set(ref _isExtEmpty, value); }

    private void RefreshViews()
    {
        MenuView.Refresh();
        ExtensionsView.Refresh();
        IsMenuEmpty = MenuView.IsEmpty;
        IsExtEmpty = ExtensionsView.IsEmpty;
        UpdateMenuSummary();
    }

    private void UpdateMenuSummary()
    {
        var third = MenuItems.Where(i => !i.IsMicrosoft).ToList();
        var hidden = third.Count(i => !i.IsEnabled);
        MenuSummary = L.P(third.Count, "{0} item de outros programas", "{0} itens de outros programas") +
                      (hidden > 0 ? " • " + L.P(hidden, "{0} oculto", "{0} ocultos") : "") +
                      (ShowMicrosoft ? " • " + L.F("{0} do Windows", MenuItems.Count - third.Count) : "");
    }

    private async Task RestartExplorerAsync()
    {
        try
        {
            await Task.Run(ContextMenuService.RestartExplorer);
            ExplorerRestartSuggested = false;
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao reiniciar o Explorer", ex);
            Status(L.T("Erro: ") + ex.Message);
        }
    }

    private bool Matches(string blob) => SearchText.Length == 0 || SearchText.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).All(blob.Contains);

    private string _menuSummary = "";
    public string MenuSummary { get => _menuSummary; private set => Set(ref _menuSummary, value); }

    private string _extSummary = "";
    public string ExtSummary { get => _extSummary; private set => Set(ref _extSummary, value); }

    private bool _explorerRestartSuggested;
    public bool ExplorerRestartSuggested { get => _explorerRestartSuggested; private set => Set(ref _explorerRestartSuggested, value); }

    private async Task LoadAsync()
    {
        await RunBusyAsync(L.T("Lendo o menu de contexto e as extensões…"), async ct =>
        {
            var menuTask = ContextMenuService.LoadAsync();
            var extTask = BrowserExtensionsService.LoadAsync();
            await Task.WhenAll(menuTask, extTask);
            MenuItems.Clear();
            foreach (var i in menuTask.Result) MenuItems.Add(i);
            Extensions.Clear();
            foreach (var e in extTask.Result) Extensions.Add(e);
            RefreshViews();
            var risky = Extensions.Count(e => e.HasRisk && !e.FromStore);
            var browsers = Extensions.Select(e => e.Browser).Distinct().Count();
            ExtSummary = Extensions.Count + (Extensions.Count == 1 ? L.T(" extensão em ") : L.T(" extensões em ")) + browsers + (browsers == 1 ? L.T(" navegador") : L.T(" navegadores")) +
                         (risky > 0 ? " • " + risky + L.T(" fora da loja com permissões amplas") : "");
            Status(L.T("Menu de contexto: ") + MenuSummary + L.T(". Extensões: ") + ExtSummary + ".");
        }, readOnly: true);
    }

    private void ToggleMenu(ContextMenuItem? item)
    {
        if (item is null) return;
        var target = !item.IsEnabled;
        var ok = target
            ? ConfirmDialog.Ask("extras.menu-show", L.T("Mostrar no menu de contexto"),
                L.T("Voltar a mostrar \"") + item.Name + L.T("\" no menu do botão direito?"), L.T("Mostrar"))
            : ConfirmDialog.Ask("extras.menu-hide", L.T("Ocultar do menu de contexto"),
                L.T("Ocultar \"") + item.Name + L.T("\" do menu do botão direito?\n\nO programa continua instalado; só a opção some do menu. Dá para reativar aqui a qualquer momento."), L.T("Ocultar"));
        if (!ok) { item.Resync(); return; }
        var error = ContextMenuService.SetEnabled(item, target);
        if (error is null)
        {
            item.IsEnabled = target;
            item.Failed = false;
            item.Status = target ? L.T("Volta a aparecer") : L.T("Oculto do menu");
            ExplorerRestartSuggested = true;
            UpdateMenuSummary();
            Log.Info("Menu de contexto: " + item.Name + (target ? " reativado" : " ocultado"));
            Status(item.Name + (target ? L.T(" volta a aparecer no menu.") : L.T(" foi ocultado do menu.")) + L.T(" Reinicie o Explorer para ver a mudança."));
        }
        else
        {
            item.Failed = true;
            item.Status = L.T("Falhou: ") + error;
            item.Resync();
        }
    }
}

// ==================================================================================================== backups

public sealed class BackupsViewModel : PageViewModel
{
    public BackupsViewModel()
    {
        Sort = new ListSort(CollectionViewSource.GetDefaultView(Sessions), null, o => ((BackupSessionVm)o).App,
            SortOption.By<BackupSessionVm>(L.T("Data"), s => s.Created, descending: true),
            SortOption.By<BackupSessionVm>(L.T("Nome"), s => s.App),
            SortOption.By<BackupSessionVm>(L.T("Quantidade"), s => s.Items.Count, descending: true));
        RefreshCommand = new RelayCommand(Load, () => !IsBusy);
        RestoreSelectedCommand = new RelayCommand(() => _ = RestoreAsync(), () => !IsBusy && SelectedSession is not null && SelectedSession.Items.Any(i => i.IsSelected && i.CanRestore));
        SelectAllCommand = new RelayCommand(() => { foreach (var i in SelectedSession?.Items ?? []) i.IsSelected = i.CanRestore && i.Hint.Length == 0; RelayCommand.Refresh(); });
        SelectNoneCommand = new RelayCommand(() => { foreach (var i in SelectedSession?.Items ?? []) i.IsSelected = false; RelayCommand.Refresh(); });
        OpenFolderCommand = new RelayCommand(() => { if (SelectedSession is { } s) ProcessUtil.OpenFolder(s.Folder); else { Directory.CreateDirectory(Log.BackupDirectory); ProcessUtil.OpenFolder(Log.BackupDirectory); } });
        DeleteSessionCommand = new RelayCommand(DeleteSession, () => SelectedSession is not null && !IsBusy);
        OpenRecycleBinCommand = new RelayCommand(() => ProcessUtil.OpenUrl("shell:RecycleBinFolder"));
    }

    protected override Task OnFirstShowAsync() { Load(); return Task.CompletedTask; }

    public ObservableCollection<BackupSessionVm> Sessions { get; } = [];
    public ListSort Sort { get; }

    private BackupSessionVm? _selectedSession;
    public BackupSessionVm? SelectedSession
    {
        get => _selectedSession;
        set
        {
            var old = _selectedSession;
            if (!Set(ref _selectedSession, value)) return;
            if (old is not null) foreach (var i in old.Items) i.PropertyChanged -= OnItemChanged;
            if (value is not null) foreach (var i in value.Items) i.PropertyChanged += OnItemChanged;
            RelayCommand.Refresh();
        }
    }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand RestoreSelectedCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand SelectNoneCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
    public RelayCommand DeleteSessionCommand { get; }
    public RelayCommand OpenRecycleBinCommand { get; }

    public string Folder => Log.BackupDirectory;
    public bool HasSessions => Sessions.Count > 0;

    private bool _isEmpty;
    /// <summary>Leitura concluída sem nenhum backup.</summary>
    public bool IsEmpty { get => _isEmpty; private set => Set(ref _isEmpty, value); }

    private static void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BackupItemVm.IsSelected)) RelayCommand.Refresh();
    }

    private bool _isReading;

    public void Load() => _ = SafeAsync(LoadAsync);

    private async Task LoadAsync()
    {
        // durante uma restauração a lista na tela não pode ser trocada
        if (IsBusy || _isReading) return;
        _isReading = true;
        try
        {
            var sessions = await Task.Run(BackupService.LoadSessions);
            if (IsBusy) return;
            var keep = SelectedSession?.Folder;
            Sessions.Clear();
            foreach (var s in sessions) Sessions.Add(s);
            SelectedSession = Sessions.FirstOrDefault(s => s.Folder == keep) ?? Sessions.FirstOrDefault();
            UpdateEmpty();
        }
        finally { _isReading = false; }
    }

    private void UpdateEmpty()
    {
        IsEmpty = Sessions.Count == 0;
        OnPropertyChanged(nameof(HasSessions));
    }

    private async Task RestoreAsync()
    {
        var s = SelectedSession;
        if (s is null) return;
        var items = s.Items.Where(i => i.IsSelected && i.CanRestore).ToList();
        if (items.Count == 0) return;
        var hinted = items.Count(i => i.Hint.Length > 0);
        var msg = L.T("Restaurar ") + items.Count + (items.Count == 1 ? L.T(" item") : L.T(" itens")) + L.T(" removidos de \"") + s.App + L.T("\" em ") + s.DateText + "?\n\n" +
                  string.Join("\n", items.Take(8).Select(i => "• " + i.Title)) + (items.Count > 8 ? "\n…" : "") +
                  (hinted > 0 ? L.T("\n\nAtenção: ") + hinted + L.T(" itens têm aviso (por exemplo, a pasta do programa não existe mais).") : "") +
                  L.T("\n\nChaves de registro voltam a existir como estavam antes da remoção.");
        if (!ConfirmDialog.Ask("backups.restore", L.T("Restaurar backup"), msg, L.T("Restaurar"))) return;
        await RunBusyAsync(L.T("Restaurando…"), ct => Task.Run(() =>
        {
            int ok = 0;
            foreach (var i in items)
            {
                ct.ThrowIfCancellationRequested();
                var (success, message) = BackupService.Restore(i);
                Ui(() =>
                {
                    i.Status = message;
                    i.Failed = !success;
                    if (success) i.IsSelected = false;
                });
                if (success) ok++;
                Log.Info("Restauração: " + i.Title + ": " + message);
            }
            Status(ok + L.T(" de ") + items.Count + L.T(" itens restaurados."));
        }, ct));
    }

    private void DeleteSession()
    {
        var s = SelectedSession;
        if (s is null) return;
        if (!ConfirmDialog.Ask("backups.delete", L.T("Excluir backup"), L.T("Excluir o backup de \"") + s.App + L.T("\" de ") + s.DateText + L.T("?\n\nDepois disso não será mais possível restaurar esses itens."), L.T("Excluir"), danger: true)) return;
        try
        {
            BackupService.DeleteSession(s);
            Sessions.Remove(s);
            SelectedSession = Sessions.FirstOrDefault();
            UpdateEmpty();
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao excluir backup", ex);
            ConfirmDialog.Show(Owner, L.T("Erro"), ex.Message, "OK", info: true);
            Load();
        }
    }
}

// ==================================================================================================== janela

public sealed class ShellViewModel : ObservableObject
{
    public ShellViewModel()
    {
        AppStatus.Changed += text => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => StatusText = text);
        Home = new HomeViewModel(this);
        Settings = new SettingsViewModel(this);
        Pages = new Dictionary<string, object>
        {
            ["inicio"] = Home,
            ["programas"] = Programs,
            ["sobras"] = Orphans,
            ["limpeza"] = Cleanup,
            ["inicializacao"] = Startup,
            ["disco"] = Disk,
            ["grandes"] = LargeFiles,
            ["duplicados"] = Duplicates,
            ["fotos"] = Photos,
            ["mover"] = Move,
            ["atualizacoes"] = Updates,
            ["contexto"] = Extras,
            ["backups"] = Backups,
            ["configuracoes"] = Settings,
            ["sobre"] = About,
            ["internet"] = Internet,
            ["saude"] = DiskHealth,
            ["sistema"] = SystemInfo,
            ["reparo"] = Repair,
            ["drivers"] = Drivers,
        };
        NavigateCommand = new RelayCommand(p => { if (p is string k) CurrentKey = k; });
        OpenLogCommand = new RelayCommand(() => ProcessUtil.OpenFolder(Log.LogDirectory));
        InstallUpdateCommand = new RelayCommand(() => _ = InstallUpdateAsync(), () => Update is not null && !IsDownloadingUpdate);
        OpenReleaseCommand = new RelayCommand(() => { if (Update is not null) ProcessUtil.OpenUrl(Update.PageUrl); });
        SkipUpdateCommand = new RelayCommand(SkipUpdate, () => Update is not null);
        DismissUpdateCommand = new RelayCommand(() => Update = null);
        ToggleNavCommand = new RelayCommand(() => IsNavCollapsed = !IsNavCollapsed);
        Search = new QuickSearchViewModel(Nav.All, key => CurrentKey = key);
        _isNavCollapsed = SettingsService.Current.NavCollapsed;
    }

    public HomeViewModel Home { get; }
    public MainViewModel Programs { get; } = new();
    public OrphansViewModel Orphans { get; } = new();
    public CleanupViewModel Cleanup { get; } = new();
    public StartupViewModel Startup { get; } = new();
    public DiskViewModel Disk { get; } = new();
    public LargeFilesViewModel LargeFiles { get; } = new();
    public DuplicatesViewModel Duplicates { get; } = new();
    public PhotosViewModel Photos { get; } = new();
    public MoveViewModel Move { get; } = new();
    public UpdatesViewModel Updates { get; } = new();
    public ExtrasViewModel Extras { get; } = new();
    public BackupsViewModel Backups { get; } = new();
    public SettingsViewModel Settings { get; }
    public AboutViewModel About { get; } = new();
    public InternetViewModel Internet { get; } = new();
    public DiskHealthViewModel DiskHealth { get; } = new();
    public SystemInfoViewModel SystemInfo { get; } = new();
    public RepairViewModel Repair { get; } = new();
    public DriversViewModel Drivers { get; } = new();
    public Navigation Nav { get; } = new();

    public Dictionary<string, object> Pages { get; }

    public RelayCommand NavigateCommand { get; }
    public RelayCommand OpenLogCommand { get; }
    public RelayCommand ToggleNavCommand { get; }
    public QuickSearchViewModel Search { get; }

    private bool _isNavCollapsed;
    /// <summary>Menu lateral só com ícones (lembrado nas configurações).</summary>
    public bool IsNavCollapsed
    {
        get => _isNavCollapsed;
        set
        {
            if (!Set(ref _isNavCollapsed, value) || !App.IsInteractive) return;
            SettingsService.Current.NavCollapsed = value;
            SettingsService.Save();
        }
    }

    /// <summary>F5: aciona o RefreshCommand ou ReloadCommand da página aberta, se ela tiver um disponível.</summary>
    public bool RefreshCurrentPage() => CurrentKey.Length > 0 && TryRefresh(CurrentPage);

    internal static bool TryRefresh(object page)
    {
        foreach (var name in (string[])["RefreshCommand", "ReloadCommand"])
        {
            if (page.GetType().GetProperty(name)?.GetValue(page) is not System.Windows.Input.ICommand command) continue;
            if (!command.CanExecute(null)) return false;
            command.Execute(null);
            return true;
        }
        return false;
    }

    /// <summary>"Página: o que está fazendo" de cada trabalho que não deveria ser interrompido.</summary>
    public IReadOnlyList<string> UnfinishedWork => Nav.All
        .Where(i => Pages.TryGetValue(i.Key, out var p) && p is PageViewModel { WarnBeforeClosing: true })
        .Select(i => i.Title + (((PageViewModel)Pages[i.Key]).BusyText is { Length: > 0 } text ? ": " + text.Split('\n')[0] : ""))
        .Concat(Programs.WarnBeforeClosing ? [L.T("Programas") + ": " + Programs.BusyTitle] : []).ToList();

    private string _currentKey = "";
    public string CurrentKey
    {
        get => _currentKey;
        set
        {
            if (!Pages.ContainsKey(value)) return;
            if (!Set(ref _currentKey, value)) return;
            Nav.SetCurrent(value);
            OnPropertyChanged(nameof(CurrentPage));
            if (CurrentPage is PageViewModel pvm) pvm.EnsureLoaded();
            if (value == "backups") Backups.Load();
            if (value == "configuracoes") Settings.Refresh();
            if (value == "inicio") Home.RefreshQuick();
        }
    }
    public object CurrentPage => Pages[CurrentKey];

    private string _statusText = L.T("Pronto.");
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }

    public string ElevationText => MainViewModel.IsElevated
        ? L.T("Executando como administrador")
        : L.T("Sem privilégios de administrador: algumas funções ficam indisponíveis");
    public bool IsElevated => MainViewModel.IsElevated;

    // ------------------------------------------------------------------------------------------------ nova versão do LiberaEspaço

    private ReleaseInfo? _update;
    public ReleaseInfo? Update
    {
        get => _update;
        private set
        {
            if (!Set(ref _update, value)) return;
            OnPropertyChanged(nameof(HasUpdate));
            OnPropertyChanged(nameof(UpdateTitle));
            OnPropertyChanged(nameof(UpdateText));
            OnPropertyChanged(nameof(InstallUpdateText));
            RelayCommand.Refresh();
        }
    }
    public bool HasUpdate => Update is not null;
    public string UpdateTitle => Update is null ? "" : L.F("LiberaEspaço {0} disponível", Update.Version);
    public string UpdateText => Update is null ? "" : L.F("Você está na versão {0}.", UpdateCheckService.CurrentVersion) + " " +
        (UpdateCheckService.IsInstalledCopy && Update.SetupUrl is not null
            ? L.T("O instalador novo é baixado do GitHub, conferido pelo SHA-256 e aberto para você concluir.")
            : L.T("Baixe a versão nova na página da release."));
    public string InstallUpdateText => UpdateCheckService.IsInstalledCopy && Update?.SetupUrl is not null ? L.T("Baixar e instalar") : L.T("Abrir página da release");

    private bool _isCheckingUpdate;
    public bool IsCheckingUpdate { get => _isCheckingUpdate; private set { if (Set(ref _isCheckingUpdate, value)) RelayCommand.Refresh(); } }

    private bool _isDownloadingUpdate;
    public bool IsDownloadingUpdate { get => _isDownloadingUpdate; private set { if (Set(ref _isDownloadingUpdate, value)) RelayCommand.Refresh(); } }

    private string _updateProgress = "";
    public string UpdateProgress { get => _updateProgress; private set => Set(ref _updateProgress, value); }

    public RelayCommand InstallUpdateCommand { get; }
    public RelayCommand OpenReleaseCommand { get; }
    public RelayCommand SkipUpdateCommand { get; }
    public RelayCommand DismissUpdateCommand { get; }

    /// <summary>Ao abrir (respeita a configuração) ou pelo botão "Procurar agora" em Configurações.</summary>
    public async Task CheckForUpdateAsync(bool manual)
    {
        if (IsCheckingUpdate) return;
        IsCheckingUpdate = true;
        try
        {
            if (!manual)
            {
                Update = await UpdateCheckService.CheckOnStartupAsync(CancellationToken.None);
                return;
            }
            AppStatus.Set(L.T("Procurando nova versão do LiberaEspaço…"));
            var (release, error) = await UpdateCheckService.GetLatestAsync(CancellationToken.None);
            SettingsService.Current.LastUpdateCheck = DateTime.Now;
            SettingsService.Save();
            if (release is null)
                AppStatus.Set(L.T("Não foi possível verificar: ") + (error ?? L.T("nenhuma release encontrada.")));
            else if (UpdateCheckService.IsNewer(release.Version, UpdateCheckService.CurrentVersion))
            {
                if (SettingsService.Current.SkippedVersion == release.Version.ToString()) SettingsService.Current.SkippedVersion = "";
                Update = release;
                AppStatus.Set(UpdateTitle + ".");
            }
            else AppStatus.Set(L.F("Você já tem a versão mais recente ({0}).", UpdateCheckService.CurrentVersion));
        }
        catch (Exception ex) { Log.Error("Falha ao verificar nova versão", ex); }
        finally
        {
            IsCheckingUpdate = false;
            Settings.Refresh();
        }
    }

    private async Task InstallUpdateAsync()
    {
        var r = Update;
        if (r is null) return;
        if (!UpdateCheckService.IsInstalledCopy || r.SetupUrl is null)
        {
            ProcessUtil.OpenUrl(r.PageUrl);
            return;
        }
        if (!ConfirmDialog.Ask("update.install", L.T("Atualizar o LiberaEspaço"),
                L.F("Baixar o instalador da versão {0} ({1}) do GitHub e abri-lo?", r.Version, Models.Format.Bytes(r.SetupSize)) + "\n\n" +
                L.T("O LiberaEspaço fecha para o instalador substituir os arquivos. Suas configurações, exceções e backups são mantidos."),
                L.T("Baixar e instalar"))) return;
        IsDownloadingUpdate = true;
        try
        {
            var progress = new Progress<double>(p => UpdateProgress = L.F("Baixando… {0:0}%", p));
            var file = await UpdateCheckService.DownloadSetupAsync(r, progress, CancellationToken.None);
            if (!App.ConfirmClose()) { UpdateProgress = ""; return; }
            UpdateProgress = L.T("Abrindo o instalador…");
            Log.Info("Instalador da versão " + r.Version + " baixado e conferido: " + file);
            UpdateCheckService.RunSetup(file);
            System.Windows.Application.Current?.Shutdown();
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao baixar a atualização", ex);
            UpdateProgress = "";
            ConfirmDialog.Show(System.Windows.Application.Current?.MainWindow, L.T("Não foi possível atualizar"), ex.Message, "OK", info: true);
        }
        finally { IsDownloadingUpdate = false; }
    }

    private void SkipUpdate()
    {
        var r = Update;
        if (r is null) return;
        if (!ConfirmDialog.Ask("update.skip", L.T("Pular esta versão"),
                L.F("Não avisar mais sobre a versão {0}? Você continua sendo avisado das versões seguintes.", r.Version), L.T("Pular versão"))) return;
        SettingsService.Current.SkippedVersion = r.Version.ToString();
        SettingsService.Save();
        Update = null;
    }
}

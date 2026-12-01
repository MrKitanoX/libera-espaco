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
        CheckCommand = new RelayCommand(() => _ = CheckAsync(false), () => !IsBusy);
        AcceptAndCheckCommand = new RelayCommand(() => _ = CheckAsync(true), () => !IsBusy);
        UpdateSelectedCommand = new RelayCommand(() => _ = UpdateAsync(Items.Where(i => i.IsSelected && !i.Done).ToList()), () => !IsBusy && Items.Any(i => i.IsSelected && !i.Done));
        UpdateOneCommand = new RelayCommand(p => { if (p is UpdateItem i) _ = UpdateAsync([i]); }, p => p is UpdateItem i && !i.Done && !IsBusy);
        SelectAllCommand = new RelayCommand(() => { foreach (var i in Items.Where(i => !i.Done)) i.IsSelected = true; });
        SelectNoneCommand = new RelayCommand(() => { foreach (var i in Items) i.IsSelected = false; });
        GoogleCommand = new RelayCommand(p => { if (p is UpdateItem i) ProcessUtil.GoogleSearch(i.Name + " " + i.Available + " novidades"); });
        InstallWingetCommand = new RelayCommand(() => ProcessUtil.OpenUrl("ms-windows-store://pdp/?productid=9NBLGGH4NNS1"));
    }

    protected override Task OnFirstShowAsync() => CheckAsync(false);

    public ObservableCollection<UpdateItem> Items { get; } = [];
    public RelayCommand CheckCommand { get; }
    public RelayCommand AcceptAndCheckCommand { get; }
    public RelayCommand UpdateSelectedCommand { get; }
    public RelayCommand UpdateOneCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand SelectNoneCommand { get; }
    public RelayCommand GoogleCommand { get; }
    public RelayCommand InstallWingetCommand { get; }

    private bool _includeUnknown;
    public bool IncludeUnknown { get => _includeUnknown; set => Set(ref _includeUnknown, value); }

    private bool _wingetMissing;
    public bool WingetMissing { get => _wingetMissing; private set => Set(ref _wingetMissing, value); }

    private bool _needsAgreement;
    public bool NeedsAgreement { get => _needsAgreement; private set => Set(ref _needsAgreement, value); }

    private string _summary = "";
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    private async Task CheckAsync(bool acceptAgreements)
    {
        await RunBusyAsync("Procurando atualizações pelo winget…", async ct =>
        {
            var r = await UpdatesService.ListAsync(IncludeUnknown, acceptAgreements, ct);
            WingetMissing = r.WingetMissing;
            NeedsAgreement = r.NeedsAgreement;
            Items.Clear();
            foreach (var i in r.Items) Items.Add(i);
            Summary = r.WingetMissing ? "O winget (Instalador de Aplicativo) não está instalado."
                : r.NeedsAgreement ? "O winget precisa que você aceite os termos das fontes de pacotes."
                : r.Error.Length > 0 ? "Erro do winget: " + r.Error
                : Items.Count == 0 ? "Tudo em dia: nenhum programa com atualização pelo winget."
                : Items.Count + (Items.Count == 1 ? " programa com atualização disponível." : " programas com atualização disponível.");
            Status(Summary);
        });
    }

    private async Task UpdateAsync(List<UpdateItem> items)
    {
        if (items.Count == 0) return;
        var msg = "Atualizar " + items.Count + (items.Count == 1 ? " programa" : " programas") + " pelo winget?\n\n" +
                  string.Join("\n", items.Take(10).Select(i => "• " + i.Name + "  " + i.VersionText)) + (items.Count > 10 ? "\n…" : "") +
                  "\n\nCada instalador roda em modo silencioso. Ao continuar, você aceita os termos de licença desses pacotes. Feche os programas antes de atualizar.";
        if (!ConfirmDialog.Show(Owner, "Atualizar programas", msg, "Atualizar")) return;

        await RunBusyAsync("Atualizando…", async ct =>
        {
            int ok = 0, n = 0;
            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                n++;
                Progress = (n - 1) * 100.0 / items.Count;
                BusyText = "Atualizando " + item.Name + " (" + n + " de " + items.Count + ")…";
                item.IsRunning = true;
                item.Status = "Atualizando…";
                var (success, message) = await UpdatesService.UpgradeAsync(item, line => Ui(() => item.Status = line), ct);
                item.IsRunning = false;
                item.Status = message;
                item.Failed = !success;
                item.Done = success;
                if (success) { ok++; item.IsSelected = false; }
                Log.Info("winget " + item.Id + ": " + message);
            }
            Status(ok + " de " + items.Count + " programas atualizados.");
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

        RefreshCommand = new RelayCommand(() => _ = LoadAsync(), () => !IsBusy);
        ToggleMenuCommand = new RelayCommand(p => ToggleMenu(p as ContextMenuItem), p => p is ContextMenuItem i && i.CanToggle);
        RestartExplorerCommand = new RelayCommand(() =>
        {
            if (ConfirmDialog.Show(Owner, "Reiniciar o Explorer", "A barra de tarefas e as janelas de pastas vão fechar e reabrir em alguns segundos. Os programas abertos não são afetados.", "Reiniciar"))
                _ = Task.Run(ContextMenuService.RestartExplorer);
        });
        OpenManagerCommand = new RelayCommand(p => { if (p is BrowserExtension e) BrowserExtensionsService.OpenManager(e); });
        GoogleMenuCommand = new RelayCommand(p => { if (p is ContextMenuItem i) ProcessUtil.GoogleSearch("\"" + i.Name + "\" menu de contexto " + i.PublisherText); });
        GoogleExtensionCommand = new RelayCommand(p => { if (p is BrowserExtension e) ProcessUtil.GoogleSearch("\"" + e.Name + "\" extensão " + e.Browser + " é segura"); });
        OpenMenuKeyCommand = new RelayCommand(p =>
        {
            if (p is not ContextMenuItem i) return;
            if (i.Type == "verb" && i.Keys.Count > 0) ProcessUtil.OpenRegistryKey(i.Keys[0]);
            else if (File.Exists(i.FilePath)) ProcessUtil.OpenFolder(i.FilePath);
        });
        ClearSearchCommand = new RelayCommand(() => SearchText = "");
    }

    protected override Task OnFirstShowAsync() => LoadAsync();

    public ObservableCollection<ContextMenuItem> MenuItems { get; } = [];
    public ObservableCollection<BrowserExtension> Extensions { get; } = [];
    public ICollectionView MenuView { get; }
    public ICollectionView ExtensionsView { get; }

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
    public bool ShowMicrosoft { get => _showMicrosoft; set { if (Set(ref _showMicrosoft, value)) MenuView.Refresh(); } }

    private string _searchText = "";
    public string SearchText { get => _searchText; set { if (Set(ref _searchText, value)) { MenuView.Refresh(); ExtensionsView.Refresh(); } } }

    private bool Matches(string blob) => SearchText.Length == 0 || SearchText.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).All(blob.Contains);

    private string _menuSummary = "";
    public string MenuSummary { get => _menuSummary; private set => Set(ref _menuSummary, value); }

    private string _extSummary = "";
    public string ExtSummary { get => _extSummary; private set => Set(ref _extSummary, value); }

    private bool _explorerRestartSuggested;
    public bool ExplorerRestartSuggested { get => _explorerRestartSuggested; private set => Set(ref _explorerRestartSuggested, value); }

    private async Task LoadAsync()
    {
        await RunBusyAsync("Lendo o menu de contexto e as extensões…", async ct =>
        {
            var menuTask = ContextMenuService.LoadAsync();
            var extTask = BrowserExtensionsService.LoadAsync();
            await Task.WhenAll(menuTask, extTask);
            MenuItems.Clear();
            foreach (var i in menuTask.Result) MenuItems.Add(i);
            Extensions.Clear();
            foreach (var e in extTask.Result) Extensions.Add(e);
            var third = MenuItems.Count(i => !i.IsMicrosoft);
            MenuSummary = third + " itens de outros programas" + (MenuItems.Count > third ? " • " + (MenuItems.Count - third) + " do Windows (ocultos na lista)" : "") +
                          " • " + MenuItems.Count(i => !i.IsEnabled) + " ocultados";
            var risky = Extensions.Count(e => e.HasRisk && !e.FromStore);
            var browsers = Extensions.Select(e => e.Browser).Distinct().Count();
            ExtSummary = Extensions.Count + (Extensions.Count == 1 ? " extensão em " : " extensões em ") + browsers + (browsers == 1 ? " navegador" : " navegadores") +
                         (risky > 0 ? " • " + risky + " fora da loja com permissões amplas" : "");
            Status("Menu de contexto: " + MenuSummary + ". Extensões: " + ExtSummary + ".");
        });
    }

    private void ToggleMenu(ContextMenuItem? item)
    {
        if (item is null) return;
        var target = !item.IsEnabled;
        var error = ContextMenuService.SetEnabled(item, target);
        if (error is null)
        {
            item.IsEnabled = target;
            item.Failed = false;
            item.Status = target ? "Volta a aparecer" : "Oculto do menu";
            ExplorerRestartSuggested = true;
            Log.Info("Menu de contexto: " + item.Name + (target ? " reativado" : " ocultado"));
            Status(item.Name + (target ? " volta a aparecer no menu." : " foi ocultado do menu.") + " Reinicie o Explorer para ver a mudança.");
        }
        else
        {
            item.Failed = true;
            item.Status = "Falhou: " + error;
            item.Resync();
        }
    }
}

// ==================================================================================================== backups

public sealed class BackupsViewModel : PageViewModel
{
    public BackupsViewModel()
    {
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

    private BackupSessionVm? _selectedSession;
    public BackupSessionVm? SelectedSession
    {
        get => _selectedSession;
        set
        {
            if (!Set(ref _selectedSession, value)) return;
            if (value is not null)
                foreach (var i in value.Items) i.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(BackupItemVm.IsSelected)) RelayCommand.Refresh(); };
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

    public void Load()
    {
        var keep = SelectedSession?.Folder;
        Sessions.Clear();
        foreach (var s in BackupService.LoadSessions()) Sessions.Add(s);
        SelectedSession = Sessions.FirstOrDefault(s => s.Folder == keep) ?? Sessions.FirstOrDefault();
    }

    private async Task RestoreAsync()
    {
        var s = SelectedSession;
        if (s is null) return;
        var items = s.Items.Where(i => i.IsSelected && i.CanRestore).ToList();
        if (items.Count == 0) return;
        var hinted = items.Count(i => i.Hint.Length > 0);
        var msg = "Restaurar " + items.Count + (items.Count == 1 ? " item" : " itens") + " removidos de \"" + s.App + "\" em " + s.DateText + "?\n\n" +
                  string.Join("\n", items.Take(8).Select(i => "• " + i.Title)) + (items.Count > 8 ? "\n…" : "") +
                  (hinted > 0 ? "\n\nAtenção: " + hinted + " itens têm aviso (por exemplo, a pasta do programa não existe mais)." : "") +
                  "\n\nChaves de registro voltam a existir como estavam antes da remoção.";
        if (!ConfirmDialog.Show(Owner, "Restaurar backup", msg, "Restaurar")) return;
        await RunBusyAsync("Restaurando…", ct => Task.Run(() =>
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
            Status(ok + " de " + items.Count + " itens restaurados.");
        }, ct));
    }

    private void DeleteSession()
    {
        var s = SelectedSession;
        if (s is null) return;
        if (!ConfirmDialog.Show(Owner, "Excluir backup", "Excluir o backup de \"" + s.App + "\" de " + s.DateText + "?\n\nDepois disso não será mais possível restaurar esses itens.", "Excluir", danger: true)) return;
        try
        {
            BackupService.DeleteSession(s);
            Sessions.Remove(s);
            SelectedSession = Sessions.FirstOrDefault();
        }
        catch (Exception ex) { ConfirmDialog.Show(Owner, "Erro", ex.Message, "OK", info: true); }
    }
}

// ==================================================================================================== janela

public sealed class NavItem
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string Glyph { get; init; } = "";
    public string Section { get; init; } = "";
}

public sealed class ShellViewModel : ObservableObject
{
    public ShellViewModel()
    {
        AppStatus.Changed += text => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => StatusText = text);
        Pages = new Dictionary<string, object>
        {
            ["programas"] = Programs,
            ["sobras"] = Orphans,
            ["limpeza"] = Cleanup,
            ["inicializacao"] = Startup,
            ["disco"] = Disk,
            ["grandes"] = LargeFiles,
            ["duplicados"] = Duplicates,
            ["atualizacoes"] = Updates,
            ["contexto"] = Extras,
            ["backups"] = Backups,
        };
        NavigateCommand = new RelayCommand(p => { if (p is string k) CurrentKey = k; });
        OpenLogCommand = new RelayCommand(() => ProcessUtil.OpenFolder(Log.LogDirectory));
    }

    public MainViewModel Programs { get; } = new();
    public OrphansViewModel Orphans { get; } = new();
    public CleanupViewModel Cleanup { get; } = new();
    public StartupViewModel Startup { get; } = new();
    public DiskViewModel Disk { get; } = new();
    public LargeFilesViewModel LargeFiles { get; } = new();
    public DuplicatesViewModel Duplicates { get; } = new();
    public UpdatesViewModel Updates { get; } = new();
    public ExtrasViewModel Extras { get; } = new();
    public BackupsViewModel Backups { get; } = new();

    public Dictionary<string, object> Pages { get; }

    public IReadOnlyList<NavItem> NavItems { get; } =
    [
        new() { Key = "programas", Title = "Programas", Glyph = "", Section = "DESINSTALAR" },
        new() { Key = "sobras", Title = "Sobras antigas", Glyph = "", Section = "DESINSTALAR" },
        new() { Key = "limpeza", Title = "Liberar espaço", Glyph = "", Section = "LIMPAR" },
        new() { Key = "disco", Title = "Analisador de disco", Glyph = "", Section = "LIMPAR" },
        new() { Key = "grandes", Title = "Arquivos grandes", Glyph = "", Section = "LIMPAR" },
        new() { Key = "duplicados", Title = "Duplicados", Glyph = "", Section = "LIMPAR" },
        new() { Key = "inicializacao", Title = "Inicialização", Glyph = "", Section = "OTIMIZAR" },
        new() { Key = "atualizacoes", Title = "Atualizações", Glyph = "", Section = "OTIMIZAR" },
        new() { Key = "contexto", Title = "Menu e extensões", Glyph = "", Section = "OTIMIZAR" },
        new() { Key = "backups", Title = "Backups", Glyph = "", Section = "SEGURANÇA" },
    ];

    public RelayCommand NavigateCommand { get; }
    public RelayCommand OpenLogCommand { get; }

    private string _currentKey = "programas";
    public string CurrentKey
    {
        get => _currentKey;
        set
        {
            if (!Pages.ContainsKey(value)) return;
            if (!Set(ref _currentKey, value)) return;
            OnPropertyChanged(nameof(CurrentPage));
            if (CurrentPage is PageViewModel pvm) pvm.EnsureLoaded();
            if (value == "backups") Backups.Load();
        }
    }
    public object CurrentPage => Pages[CurrentKey];

    private string _statusText = "Pronto.";
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }

    public string ElevationText => MainViewModel.IsElevated ? "Executando como administrador" : "Sem privilégios de administrador: algumas funções ficam indisponíveis";
    public bool IsElevated => MainViewModel.IsElevated;
}

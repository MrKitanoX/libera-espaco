using System.Collections.ObjectModel;
using System.Windows;
using System.ComponentModel;
using System.Windows.Data;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;
using LiberaEspaco.Native;
using LiberaEspaco.Services;
using LiberaEspaco.Views;

namespace LiberaEspaco.ViewModels;

/// <summary>Envia vários caminhos para a Lixeira, com confirmação e relatório.</summary>
public static class RecycleHelper
{
    public static bool Confirm(string key, string title, IReadOnlyCollection<(string Path, long Size)> items, string what)
    {
        var bytes = items.Sum(i => i.Size);
        var noBin = items.Where(i => !RecycleBin.HasRecycleBin(i.Path)).ToList();
        var preview = string.Join("\n", items.Take(6).Select(i => "• " + i.Path));
        if (items.Count > 6) preview += L.T("\n… e mais ") + (items.Count - 6);
        var msg = L.T("Mover ") + items.Count + " " + what + " (" + Format.Bytes(bytes) + L.T(") para a Lixeira?\n\n") + preview +
                  L.T("\n\nDá para recuperar pela Lixeira ou pela página Backups.") +
                  (noBin.Count > 0 ? L.T("\n\nAtenção: ") + noBin.Count + L.T(" itens estão em unidades sem Lixeira e serão apagados definitivamente.") : "") +
                  L.T("\n\nPara liberar o espaço de verdade, esvazie a Lixeira depois (página Liberar espaço).");
        return ConfirmDialog.Ask(key, title, msg, L.T("Mover para a Lixeira"), danger: true);
    }

    /// <summary>Retorna (removidos, bytes, falhas). Registra tudo numa sessão de backup.</summary>
    public static (int Ok, long Bytes, int Failed) Send(IEnumerable<(string Path, long Size, Action<bool, string> Report)> items, string sessionName, CancellationToken ct = default)
    {
        var session = new BackupSession(System.IO.Path.Combine(Log.BackupDirectory, DateTime.Now.ToString("yyyyMMdd-HHmmss") + " " + BackupSession.SafeFileName(sessionName, 60)), sessionName);
        int ok = 0, failed = 0;
        long bytes = 0;
        foreach (var (path, size, report) in items)
        {
            if (ct.IsCancellationRequested) break; // o que já foi movido continua registrado no backup
            if (DiskService.IsProtectedForDelete(path)) { failed++; report(false, L.T("pasta protegida do sistema")); continue; }
            var hasBin = RecycleBin.HasRecycleBin(path);
            bool done;
            string err;
            if (hasBin) done = RecycleBin.Send(path, out err);
            else
            {
                err = "";
                try
                {
                    if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path);
                    done = true;
                }
                catch (Exception ex) { done = false; err = ex.Message; }
            }
            if (done)
            {
                ok++;
                bytes += size;
                session.Add(hasBin ? BackupKinds.Recycled : BackupKinds.Deleted, path);
                Log.Info((hasBin ? "Lixeira: " : "Apagado: ") + path);
                report(true, hasBin ? L.T("Movido para a Lixeira") : L.T("Apagado"));
            }
            else
            {
                failed++;
                report(false, L.T("Falhou: ") + err);
                Log.Warn("Falha ao remover " + path + ": " + err);
            }
        }
        session.Save();
        if (bytes > 0) SettingsService.AddRecycled(bytes);
        return (ok, bytes, failed);
    }
}

// ==================================================================================================== analisador de disco

public sealed class DriveChoice
{
    public string Root { get; init; } = "";
    public string Label { get; init; } = "";
    public long Total { get; init; }
    public long Free { get; init; }
    public double UsedPercent => Total > 0 ? (Total - Free) * 100.0 / Total : 0;
    public string Text => Label;
    public override string ToString() => Label;
}

public sealed class DiskViewModel : PageViewModel
{
    public DiskViewModel()
    {
        // só a lista usa esta ordem; o mapa continua do maior para o menor
        Sort = new ListSort(CollectionViewSource.GetDefaultView(Children), null, o => ((DiskNode)o).Name,
            SortOption.By<DiskNode>(L.T("Tamanho"), n => n.Size, descending: true),
            SortOption.By<DiskNode>(L.T("Nome"), n => n.Name),
            SortOption.By<DiskNode>(L.T("Arquivos"), n => n.IsDirectory || n.IsAggregate ? n.FileCount : null, descending: true),
            SortOption.By<DiskNode>(L.T("Data"), n => n.Modified.Year > 1980 ? n.Modified : null, descending: true));
        ScanCommand = new RelayCommand(() => _ = ScanAsync(SelectedDrive?.Root ?? @"C:\"), () => !IsBusy && SelectedDrive is not null);
        RefreshCommand = new RelayCommand(() => _ = ScanAsync(Root!.FullPath), () => !IsBusy && HasData);
        ChooseFolderCommand = new RelayCommand(ChooseFolder, () => !IsBusy);
        OpenNodeCommand = new RelayCommand(p => { if (p is DiskNode n && n.CanOpen) Current = n; });
        UpCommand = new RelayCommand(() => { if (Current?.Parent is { } p) Current = p; }, () => Current?.Parent is not null);
        BreadcrumbCommand = new RelayCommand(p => { if (p is DiskNode n) Current = n; });
        ShowInExplorerCommand = new RelayCommand(p => { if (p is DiskNode n) ProcessUtil.OpenFolder(n.FullPath); });
        DeleteCommand = new RelayCommand(p => _ = SafeAsync(() => DeleteAsync(p as DiskNode)), p => p is DiskNode n && !n.IsAggregate && n.Parent is not null && !IsBusy && !DiskService.IsProtectedForDelete(n.FullPath));
    }

    public ObservableCollection<DriveChoice> Drives { get; } = [];

    private DriveChoice? _selectedDrive;
    public DriveChoice? SelectedDrive { get => _selectedDrive; set { if (Set(ref _selectedDrive, value)) RelayCommand.Refresh(); } }

    public RelayCommand ScanCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand ChooseFolderCommand { get; }
    public RelayCommand OpenNodeCommand { get; }
    public RelayCommand UpCommand { get; }
    public RelayCommand BreadcrumbCommand { get; }
    public RelayCommand ShowInExplorerCommand { get; }
    public RelayCommand DeleteCommand { get; }

    private DiskNode? _root;
    public DiskNode? Root { get => _root; private set { if (Set(ref _root, value)) OnPropertyChanged(nameof(HasData)); } }
    public bool HasData => Root is not null;

    private DiskNode? _current;
    public DiskNode? Current
    {
        get => _current;
        set
        {
            if (!Set(ref _current, value)) return;
            Children.Clear();
            if (value is not null) foreach (var c in value.Children) Children.Add(c);
            Breadcrumb.Clear();
            for (var n = value; n is not null; n = n.Parent) Breadcrumb.Insert(0, n);
            OnPropertyChanged(nameof(CurrentTitle));
            OnPropertyChanged(nameof(CurrentDetail));
            RelayCommand.Refresh();
        }
    }

    public ObservableCollection<DiskNode> Children { get; } = [];
    public ListSort Sort { get; }
    public ObservableCollection<DiskNode> Breadcrumb { get; } = [];
    public string CurrentTitle => Current?.FullPath ?? "";
    public string CurrentDetail => Current is null ? "" : Current.SizeText + " • " + Current.FileCount.ToString("N0") + L.T(" arquivos • ") + Current.FolderCount.ToString("N0") + L.T(" pastas");

    private DiskNode? _selected;
    public DiskNode? Selected { get => _selected; set => Set(ref _selected, value); }

    private string _scanInfo = L.T("Escolha uma unidade ou pasta e clique em Analisar.");
    public string ScanInfo { get => _scanInfo; private set => Set(ref _scanInfo, value); }

    protected override Task OnFirstShowAsync() { RefreshDrives(); return Task.CompletedTask; }

    /// <summary>Relê as unidades (pendrive conectado depois, espaço livre que mudou), mantendo a escolhida.</summary>
    public void RefreshDrives()
    {
        var selected = SelectedDrive?.Root;
        Drives.Clear();
        // o tipo vem antes de IsReady: perguntar a uma unidade de rede desconectada trava por vários segundos
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady))
        {
            try
            {
                var label = d.Name.TrimEnd('\\') + "  " + (d.VolumeLabel.Length > 0 ? d.VolumeLabel : L.T("Disco local")) + "  •  " +
                            Format.Bytes(d.AvailableFreeSpace) + L.T(" livres de ") + Format.Bytes(d.TotalSize);
                Drives.Add(new DriveChoice { Root = d.Name, Label = label, Total = d.TotalSize, Free = d.AvailableFreeSpace });
            }
            catch { }
        }
        SelectedDrive = Drives.FirstOrDefault(d => d.Root == selected) ?? Drives.FirstOrDefault(d => d.Root.StartsWith(Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C", StringComparison.OrdinalIgnoreCase)) ?? Drives.FirstOrDefault();
    }

    private void ChooseFolder()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Escolha a pasta para analisar") };
        if (dlg.ShowDialog(Owner) == true) _ = ScanAsync(dlg.FolderName);
    }

    public async Task ScanAsync(string path)
    {
        await RunBusyAsync(L.T("Analisando ") + path + "…", async ct =>
        {
            var progress = new DiskScanProgress();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var scan = DiskService.ScanAsync(path, progress, ct);
            while (!scan.IsCompleted)
            {
                await Task.WhenAny(scan, Task.Delay(250, CancellationToken.None));
                var cur = progress.Current;
                BusyText = L.T("Analisando… ") + Interlocked.Read(ref progress.Files).ToString("N0") + L.T(" arquivos • ") + Format.Bytes(Interlocked.Read(ref progress.Bytes)) +
                           "\n" + (cur.Length > 90 ? "…" + cur[^88..] : cur);
            }
            var root = await scan;
            Root = root;
            Current = root;
            Selected = null;
            ScanInfo = L.F("{0} em {1} arquivos, analisados em {2} s.", root.SizeText, root.FileCount.ToString("N0"), sw.Elapsed.TotalSeconds.ToString("0.0")) +
                       (MainViewModel.IsElevated ? "" : L.T(" Sem administrador, parte do sistema fica de fora."));
            Status(L.T("Análise de disco concluída: ") + root.SizeText + ".");
        }, readOnly: true);
    }

    private async Task DeleteAsync(DiskNode? node)
    {
        if (node is null || node.Parent is null || IsBusy) return;
        var path = node.FullPath;
        if (DiskService.IsProtectedForDelete(path))
        {
            ConfirmDialog.Show(Owner, L.T("Pasta protegida"), path + L.T("\n\nEsta pasta faz parte do Windows ou do seu perfil e não pode ser apagada por aqui."), "OK", info: true);
            return;
        }
        if (!RecycleHelper.Confirm("disk.recycle", L.T("Mover para a Lixeira"), [(path, node.Size)], node.IsDirectory ? L.T("pasta") : L.T("arquivo"))) return;
        int ok = 0;
        long bytes = 0;
        await RunBusyAsync(L.T("Movendo para a Lixeira…"), _ => Task.Run(() =>
        {
            var r = RecycleHelper.Send([(path, node.Size, (s, m) => { })], L.T("Analisador de disco"));
            (ok, bytes) = (r.Ok, r.Bytes);
        }));
        if (ok > 0)
        {
            DiskService.Detach(node);
            Children.Remove(node);
            OnPropertyChanged(nameof(CurrentDetail));
            Status(node.Name + L.T(" movido para a Lixeira (") + Format.Bytes(bytes) + ").");
        }
        else ConfirmDialog.Show(Owner, L.T("Não foi possível remover"), path + L.T("\n\nVerifique se algum programa está usando o item."), "OK", info: true);
    }
}

// ==================================================================================================== arquivos grandes e antigos

public sealed class LargeFilesViewModel : PageViewModel
{
    private static string Downloads => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    public LargeFilesViewModel()
    {
        FolderPresets =
        [
            new("Downloads", Downloads),
            new(L.T("Área de trabalho"), Environment.GetFolderPath(Environment.SpecialFolder.Desktop)),
            new(L.T("Documentos"), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            new(L.T("Vídeos"), Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
            new(L.T("Perfil inteiro"), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
        ];
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            FolderPresets.Add(new(L.T("Unidade ") + d.Name.TrimEnd('\\'), d.Name));
        _folder = FolderPresets[0];
        _minSize = SizeOptions[1];
        _minAge = AgeOptions[0];
        _kind = KindOptions[0];

        ResultsView = CollectionViewSource.GetDefaultView(Results);
        Sort = new ListSort(ResultsView, null, o => ((FileHit)o).Name,
            SortOption.By<FileHit>(L.T("Tamanho"), h => h.Size, descending: true),
            SortOption.By<FileHit>(L.T("Nome"), h => h.Name),
            SortOption.By<FileHit>(L.T("Data"), h => h.Modified, descending: true),
            SortOption.By<FileHit>(L.T("Tipo"), h => h.KindText),
            SortOption.By<FileHit>(L.T("Pasta"), h => h.Folder));
        ScanCommand = new RelayCommand(() => _ = ScanAsync(), () => !IsBusy);
        ChooseFolderCommand = new RelayCommand(() =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Escolha a pasta") };
            if (dlg.ShowDialog(Owner) != true) return;
            var known = FolderPresets.FirstOrDefault(p => p.Value.Equals(dlg.FolderName, StringComparison.OrdinalIgnoreCase));
            if (known.Value is null) FolderPresets.Add(known = new(dlg.FolderName, dlg.FolderName));
            Folder = known;
        }, () => !IsBusy);
        SelectAllCommand = new RelayCommand(() => { foreach (var r in Results.Where(r => r.Status.Length == 0)) r.IsSelected = true; });
        SelectNoneCommand = new RelayCommand(() => { foreach (var r in Results) r.IsSelected = false; });
        DeleteCommand = new RelayCommand(() => _ = DeleteSelectedAsync(), () => !IsBusy && Results.Any(r => r.IsSelected && r.Status.Length == 0));
        OpenCommand = new RelayCommand(p => { if (p is FileHit h) ProcessUtil.OpenFolder(h.Path); });
        NeverSuggestCommand = new RelayCommand(p =>
        {
            if (p is not FileHit h || !ExclusionPrompt.Confirm(h.Path, "large")) return;
            Results.Remove(h);
            UpdateSelection();
        }, p => p is FileHit && !IsBusy);
    }

    public ObservableCollection<KeyValuePair<string, string>> FolderPresets { get; }
    public IReadOnlyList<KeyValuePair<long, string>> SizeOptions { get; } =
    [
        new(10L << 20, L.T("10 MB ou mais")), new(50L << 20, L.T("50 MB ou mais")), new(100L << 20, L.T("100 MB ou mais")),
        new(500L << 20, L.T("500 MB ou mais")), new(1L << 30, L.T("1 GB ou mais")),
    ];
    public IReadOnlyList<KeyValuePair<int, string>> AgeOptions { get; } =
    [
        new(0, L.T("Qualquer data")), new(30, L.T("Sem alteração há 30 dias")), new(90, L.T("Sem alteração há 3 meses")),
        new(180, L.T("Sem alteração há 6 meses")), new(365, L.T("Sem alteração há 1 ano")),
    ];
    public IReadOnlyList<KeyValuePair<string, string>> KindOptions { get; } =
    [
        new("all", L.T("Todos os tipos")), new("installer", L.T("Instaladores")), new("archive", L.T("Compactados")), new("diskimage", L.T("Imagens de disco (ISO…)")),
        new("video", L.T("Vídeos")), new("audio", L.T("Áudio")), new("image", L.T("Imagens")), new("document", L.T("Documentos")), new("other", L.T("Outros")),
    ];

    private KeyValuePair<string, string> _folder;
    public KeyValuePair<string, string> Folder { get => _folder; set => Set(ref _folder, value); }
    private KeyValuePair<long, string> _minSize;
    public KeyValuePair<long, string> MinSize { get => _minSize; set => Set(ref _minSize, value); }
    private KeyValuePair<int, string> _minAge;
    public KeyValuePair<int, string> MinAge { get => _minAge; set => Set(ref _minAge, value); }
    private KeyValuePair<string, string> _kind;
    public KeyValuePair<string, string> Kind { get => _kind; set => Set(ref _kind, value); }

    public ObservableCollection<FileHit> Results { get; } = [];
    public ICollectionView ResultsView { get; }
    public ListSort Sort { get; }

    public RelayCommand ScanCommand { get; }
    public RelayCommand RefreshCommand => ScanCommand;
    public RelayCommand ChooseFolderCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand SelectNoneCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand OpenCommand { get; }
    public RelayCommand NeverSuggestCommand { get; }

    private string _summary = L.T("Escolha os filtros e clique em Procurar.");
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    private string _selectionText = "";
    public string SelectionText { get => _selectionText; private set => Set(ref _selectionText, value); }

    private bool _scanned;
    public bool Scanned { get => _scanned; private set => Set(ref _scanned, value); }

    private void UpdateSelection()
    {
        var sel = Results.Where(r => r.IsSelected && r.Status.Length == 0).ToList();
        SelectionText = sel.Count == 0 ? L.T("Nenhum arquivo selecionado") : sel.Count + L.T(" selecionados • ") + Format.Bytes(sel.Sum(s => s.Size));
        RelayCommand.Refresh();
    }

    protected override Task OnFirstShowAsync() => ScanAsync();

    private async Task ScanAsync()
    {
        await RunBusyAsync(L.T("Procurando arquivos grandes…"), async ct =>
        {
            var hits = await LargeFilesService.ScanAsync([Folder.Value], MinSize.Key, MinAge.Key, Kind.Key, TextProgress(), ct);
            Results.Clear();
            var selection = new UiCoalescer(UpdateSelection);
            foreach (var h in hits)
            {
                h.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FileHit.IsSelected)) selection.Request(); };
                Results.Add(h);
            }
            Scanned = true;
            Summary = hits.Count == 0 ? L.T("Nenhum arquivo encontrado com esses filtros em ") + Folder.Value + "."
                : hits.Count + (hits.Count == 1 ? L.T(" arquivo • ") : L.T(" arquivos • ")) + Format.Bytes(hits.Sum(h => h.Size)) + L.T(" em ") + Folder.Value;
            UpdateSelection();
            Status(L.T("Arquivos grandes: ") + Summary);
        }, readOnly: true);
    }

    private async Task DeleteSelectedAsync()
    {
        var sel = Results.Where(r => r.IsSelected && r.Status.Length == 0).ToList();
        if (sel.Count == 0) return;
        if (!RecycleHelper.Confirm("large.recycle", L.T("Mover para a Lixeira"), sel.Select(s => (s.Path, s.Size)).ToList(), sel.Count == 1 ? L.T("arquivo") : L.T("arquivos"))) return;
        await RunBusyAsync(L.T("Movendo para a Lixeira…"), ct => Task.Run(() =>
        {
            var (ok, bytes, failed) = RecycleHelper.Send(sel.Select(s => (s.Path, s.Size, (Action<bool, string>)((done, msg) => Ui(() =>
            {
                s.Status = msg;
                s.Failed = !done;
                s.IsSelected = false;
            })))), L.T("Arquivos grandes"), ct);
            Status(ok + L.T(" arquivos movidos para a Lixeira (") + Format.Bytes(bytes) + ")" + (failed > 0 ? ", " + failed + L.T(" falharam.") : "."));
        }, ct));
        UpdateSelection();
    }
}

// ==================================================================================================== duplicados

public sealed class DuplicatesViewModel : PageViewModel
{
    public DuplicatesViewModel()
    {
        var saved = SettingsService.Current.DuplicateFolders;
        var defaults = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        foreach (var f in (saved.Count > 0 ? saved.ToArray() : defaults).Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)) Folders.Add(f);
        _minSize = SizeOptions[2];
        _rule = Rules[0];

        FilesView = CollectionViewSource.GetDefaultView(Files);
        FilesView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DuplicateFile.Group)));
        Sort = new ListSort(FilesView, o => ((DuplicateFile)o).Group, o => ((DuplicateFile)o).Path,
            SortOption.By<DuplicateFile>(L.T("Espaço a liberar"), f => f.Group.Recoverable, descending: true, groups: true),
            SortOption.By<DuplicateFile>(L.T("Tamanho"), f => f.Group.Size, descending: true, groups: true),
            SortOption.By<DuplicateFile>(L.T("Cópias"), f => f.Group.Files.Count, descending: true, groups: true),
            SortOption.By<DuplicateFile>(L.T("Nome"), f => f.Group.Title, groups: true));

        AddFolderCommand = new RelayCommand(() =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Adicionar pasta para procurar duplicados") };
            if (dlg.ShowDialog(Owner) == true && !Folders.Contains(dlg.FolderName, StringComparer.OrdinalIgnoreCase)) { Folders.Add(dlg.FolderName); SaveFolders(); }
        }, () => !IsBusy);
        RemoveFolderCommand = new RelayCommand(p => { if (p is string f) { Folders.Remove(f); SaveFolders(); } }, _ => !IsBusy);
        ScanCommand = new RelayCommand(() => _ = ScanAsync(), () => !IsBusy && Folders.Count > 0);
        ApplyRuleCommand = new RelayCommand(() => DuplicateService.AutoSelect(_groups, Rule.Key), () => _groups.Count > 0);
        SelectNoneCommand = new RelayCommand(() => { foreach (var f in Files) f.IsSelected = false; });
        DeleteCommand = new RelayCommand(() => _ = DeleteSelectedAsync(), () => !IsBusy && Files.Any(f => f.IsSelected && !f.Removed));
        OpenCommand = new RelayCommand(p => { if (p is DuplicateFile f) ProcessUtil.OpenFolder(f.Path); });
        NeverSuggestCommand = new RelayCommand(p =>
        {
            if (p is not DuplicateFile f || !ExclusionPrompt.Confirm(f.Path, "duplicates")) return;
            f.Group.Files.Remove(f);
            Files.Remove(f);
            DropFinishedGroups();
        }, p => p is DuplicateFile && !IsBusy);
    }

    private List<DuplicateGroup> _groups = [];

    /// <summary>Tira da lista as cópias já removidas e os grupos que ficaram com uma cópia só (deixaram de ser duplicados).</summary>
    private void DropFinishedGroups()
    {
        foreach (var g in _groups.ToList())
        {
            foreach (var gone in g.Files.Where(f => f.Removed).ToList()) { g.Files.Remove(gone); Files.Remove(gone); }
            if (g.Files.Count >= 2) { g.Refresh(); continue; }
            foreach (var other in g.Files) Files.Remove(other);
            _groups.Remove(g);
        }
        Sort.Apply();
        UpdateSummary();
        UpdateSelection();
    }

    private bool _scanned;
    public bool Scanned { get => _scanned; private set => Set(ref _scanned, value); }

    private void UpdateSummary() => Summary = _groups.Count == 0 ? L.T("Nenhum arquivo duplicado encontrado.")
        : _groups.Count + (_groups.Count == 1 ? L.T(" grupo de arquivos idênticos • ") : L.T(" grupos de arquivos idênticos • ")) + Format.Bytes(_groups.Sum(g => g.Recoverable)) + L.T(" podem ser liberados");

    public ObservableCollection<string> Folders { get; } = [];
    public ObservableCollection<DuplicateFile> Files { get; } = [];
    public ICollectionView FilesView { get; }
    public ListSort Sort { get; }

    public IReadOnlyList<KeyValuePair<long, string>> SizeOptions { get; } =
    [
        new(1, L.T("Qualquer tamanho")), new(100L << 10, L.T("100 KB ou mais")), new(1L << 20, L.T("1 MB ou mais")), new(10L << 20, L.T("10 MB ou mais")), new(100L << 20, L.T("100 MB ou mais")),
    ];
    public IReadOnlyList<KeyValuePair<string, string>> Rules { get; } =
    [
        new("oldest", L.T("Manter o mais antigo")), new("newest", L.T("Manter o mais recente")), new("shortest", L.T("Manter o de caminho mais curto")),
    ];

    private KeyValuePair<long, string> _minSize;
    public KeyValuePair<long, string> MinSize { get => _minSize; set => Set(ref _minSize, value); }
    private KeyValuePair<string, string> _rule;
    public KeyValuePair<string, string> Rule { get => _rule; set { if (Set(ref _rule, value)) DuplicateService.AutoSelect(_groups, value.Key); } }

    private bool _skipHidden = true;
    public bool SkipHidden { get => _skipHidden; set => Set(ref _skipHidden, value); }

    private bool _skipDevFolders = true;
    /// <summary>Ignora .git, node_modules, bin, obj… (saídas de compilação são cópias de propósito).</summary>
    public bool SkipDevFolders { get => _skipDevFolders; set => Set(ref _skipDevFolders, value); }

    public RelayCommand AddFolderCommand { get; }
    public RelayCommand RemoveFolderCommand { get; }
    public RelayCommand ScanCommand { get; }
    public RelayCommand RefreshCommand => ScanCommand;
    public RelayCommand ApplyRuleCommand { get; }
    public RelayCommand SelectNoneCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand OpenCommand { get; }
    public RelayCommand NeverSuggestCommand { get; }

    private string _summary = L.T("Escolha as pastas e clique em Procurar.");
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    private string _selectionText = "";
    public string SelectionText { get => _selectionText; private set => Set(ref _selectionText, value); }

    private void SaveFolders()
    {
        SettingsService.Current.DuplicateFolders = Folders.ToList();
        SettingsService.Save();
    }

    private void UpdateSelection()
    {
        var usable = _groups.Where(g => !g.AllSelected).SelectMany(g => g.Files).Where(f => f.IsSelected && !f.Removed).ToList();
        var blocked = _groups.Count(g => g.AllSelected);
        SelectionText = (usable.Count == 0 ? L.T("Nenhuma cópia selecionada") : usable.Count + L.T(" cópias selecionadas • ") + Format.Bytes(usable.Sum(f => f.Group.Size)))
                        + (blocked > 0 ? " • " + L.P(blocked, "{0} grupo todo marcado será ignorado", "{0} grupos todos marcados serão ignorados") : "");
        RelayCommand.Refresh();
    }

    private async Task ScanAsync()
    {
        await RunBusyAsync(L.T("Listando arquivos…"), async ct =>
        {
            var progress = new Progress<(string Text, double Percent)>(p => { BusyText = p.Text; Progress = p.Percent; });
            var groups = await DuplicateService.ScanAsync(Folders.ToList(), MinSize.Key, SkipHidden, progress, ct, SkipDevFolders);
            _groups = groups;
            Files.Clear();
            var selection = new UiCoalescer(UpdateSelection);
            foreach (var g in groups)
            {
                g.SelectionChanged += selection.Request;
                foreach (var f in g.Files) Files.Add(f);
            }
            DuplicateService.AutoSelect(groups, Rule.Key);
            Scanned = true;
            Sort.Apply();
            UpdateSummary();
            UpdateSelection();
            Status(L.T("Duplicados: ") + Summary);
        }, readOnly: true);
    }

    private async Task DeleteSelectedAsync()
    {
        var wanted = _groups.Where(g => !g.AllSelected).SelectMany(g => g.Files).Count(f => f.IsSelected && !f.Removed);
        if (wanted == 0) return;
        // a busca pode ter sido feita há horas: confere de novo se a cópia que fica ainda existe
        var sel = DuplicateService.SafeToDelete(_groups);
        if (sel.Count < wanted)
            ConfirmDialog.Show(Owner, L.T("Alguns arquivos mudaram"), L.P(wanted - sel.Count, "{0} cópia mudou ou sumiu depois da busca e não será apagada. Procure de novo para atualizar a lista.",
                "{0} cópias mudaram ou sumiram depois da busca e não serão apagadas. Procure de novo para atualizar a lista."), "OK", info: true);
        if (sel.Count == 0) return;
        if (!RecycleHelper.Confirm("dupes.recycle", L.T("Remover cópias"), sel.Select(s => (s.Path, s.Group.Size)).ToList(), sel.Count == 1 ? L.T("cópia") : L.T("cópias"))) return;
        await RunBusyAsync(L.T("Movendo cópias para a Lixeira…"), ct => Task.Run(() =>
        {
            var (ok, bytes, failed) = RecycleHelper.Send(sel.Select(s => (s.Path, s.Group.Size, (Action<bool, string>)((done, msg) => Ui(() =>
            {
                s.Status = msg;
                s.Failed = !done;
                s.Removed = done;
                s.IsSelected = false;
            })))), L.T("Duplicados"), ct);
            Status(ok + L.T(" cópias movidas para a Lixeira (") + Format.Bytes(bytes) + ")" + (failed > 0 ? ", " + failed + L.T(" falharam.") : "."));
        }, ct));
        DropFinishedGroups();
    }
}

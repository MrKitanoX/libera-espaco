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
    public static (int Ok, long Bytes, int Failed) Send(IEnumerable<(string Path, long Size, Action<bool, string> Report)> items, string sessionName)
    {
        var session = new BackupSession(System.IO.Path.Combine(Log.BackupDirectory, DateTime.Now.ToString("yyyyMMdd-HHmmss") + " " + BackupSession.SafeFileName(sessionName, 60)), sessionName);
        int ok = 0, failed = 0;
        long bytes = 0;
        foreach (var (path, size, report) in items)
        {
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
        RefreshDrives();
        ScanCommand = new RelayCommand(() => _ = ScanAsync(SelectedDrive?.Root ?? @"C:\"), () => !IsBusy && SelectedDrive is not null);
        ChooseFolderCommand = new RelayCommand(ChooseFolder, () => !IsBusy);
        OpenNodeCommand = new RelayCommand(p => { if (p is DiskNode n && n.CanOpen) Current = n; });
        UpCommand = new RelayCommand(() => { if (Current?.Parent is { } p) Current = p; }, () => Current?.Parent is not null);
        BreadcrumbCommand = new RelayCommand(p => { if (p is DiskNode n) Current = n; });
        ShowInExplorerCommand = new RelayCommand(p => { if (p is DiskNode n) ProcessUtil.OpenFolder(n.FullPath); });
        DeleteCommand = new RelayCommand(p => Delete(p as DiskNode), p => p is DiskNode n && !n.IsAggregate && n.Parent is not null && !IsBusy && !DiskService.IsProtectedForDelete(n.FullPath));
    }

    public ObservableCollection<DriveChoice> Drives { get; } = [];

    private DriveChoice? _selectedDrive;
    public DriveChoice? SelectedDrive { get => _selectedDrive; set { if (Set(ref _selectedDrive, value)) RelayCommand.Refresh(); } }

    public RelayCommand ScanCommand { get; }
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
    public ObservableCollection<DiskNode> Breadcrumb { get; } = [];
    public string CurrentTitle => Current?.FullPath ?? "";
    public string CurrentDetail => Current is null ? "" : Current.SizeText + " • " + Current.FileCount.ToString("N0") + L.T(" arquivos • ") + Current.FolderCount.ToString("N0") + L.T(" pastas");

    private DiskNode? _selected;
    public DiskNode? Selected { get => _selected; set => Set(ref _selected, value); }

    private string _scanInfo = L.T("Escolha uma unidade ou pasta e clique em Analisar.");
    public string ScanInfo { get => _scanInfo; private set => Set(ref _scanInfo, value); }

    private void RefreshDrives()
    {
        Drives.Clear();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable))
        {
            try
            {
                var label = d.Name.TrimEnd('\\') + "  " + (d.VolumeLabel.Length > 0 ? d.VolumeLabel : L.T("Disco local")) + "  •  " +
                            Format.Bytes(d.AvailableFreeSpace) + L.T(" livres de ") + Format.Bytes(d.TotalSize);
                Drives.Add(new DriveChoice { Root = d.Name, Label = label, Total = d.TotalSize, Free = d.AvailableFreeSpace });
            }
            catch { }
        }
        SelectedDrive = Drives.FirstOrDefault(d => d.Root.StartsWith(Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C", StringComparison.OrdinalIgnoreCase)) ?? Drives.FirstOrDefault();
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
            ScanInfo = path + ": " + root.SizeText + L.T(" em ") + root.FileCount.ToString("N0") + L.T(" arquivos, analisado em ") + sw.Elapsed.TotalSeconds.ToString("0.0") + " s." +
                       (MainViewModel.IsElevated ? "" : L.T(" Sem administrador, algumas pastas do sistema não puderam ser lidas."));
            Status(L.T("Análise de disco concluída: ") + root.SizeText + ".");
        });
    }

    private void Delete(DiskNode? node)
    {
        if (node is null || node.Parent is null) return;
        var path = node.FullPath;
        if (DiskService.IsProtectedForDelete(path))
        {
            ConfirmDialog.Show(Owner, L.T("Pasta protegida"), path + L.T("\n\nEsta pasta faz parte do Windows ou do seu perfil e não pode ser apagada por aqui."), "OK", info: true);
            return;
        }
        if (!RecycleHelper.Confirm("disk.recycle", L.T("Mover para a Lixeira"), [(path, node.Size)], node.IsDirectory ? "pasta" : "arquivo")) return;
        var (ok, bytes, _) = RecycleHelper.Send([(path, node.Size, (s, m) => { })], L.T("Analisador de disco"));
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
            new("Documentos", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            new(L.T("Vídeos"), Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
            new("Perfil inteiro", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
        ];
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
            FolderPresets.Add(new(L.T("Unidade ") + d.Name.TrimEnd('\\'), d.Name));
        _folder = FolderPresets[0];
        _minSize = SizeOptions[1];
        _minAge = AgeOptions[0];
        _kind = KindOptions[0];

        ResultsView = CollectionViewSource.GetDefaultView(Results);
        ScanCommand = new RelayCommand(() => _ = ScanAsync(), () => !IsBusy);
        ChooseFolderCommand = new RelayCommand(() =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Escolha a pasta") };
            if (dlg.ShowDialog(Owner) != true) return;
            var preset = new KeyValuePair<string, string>(dlg.FolderName, dlg.FolderName);
            FolderPresets.Add(preset);
            Folder = preset;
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
        new("all", L.T("Todos os tipos")), new("installer", "Instaladores"), new("archive", "Compactados"), new("diskimage", L.T("Imagens de disco (ISO…)")),
        new("video", L.T("Vídeos")), new("audio", L.T("Áudio")), new("image", "Imagens"), new("document", "Documentos"), new("other", "Outros"),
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

    public RelayCommand ScanCommand { get; }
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
            foreach (var h in hits)
            {
                h.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FileHit.IsSelected)) UpdateSelection(); };
                Results.Add(h);
            }
            Summary = hits.Count == 0 ? L.T("Nenhum arquivo encontrado com esses filtros em ") + Folder.Value + "."
                : hits.Count + (hits.Count == 1 ? L.T(" arquivo • ") : L.T(" arquivos • ")) + Format.Bytes(hits.Sum(h => h.Size)) + L.T(" em ") + Folder.Value;
            UpdateSelection();
            Status(L.T("Arquivos grandes: ") + Summary);
        });
    }

    private async Task DeleteSelectedAsync()
    {
        var sel = Results.Where(r => r.IsSelected && r.Status.Length == 0).ToList();
        if (sel.Count == 0) return;
        if (!RecycleHelper.Confirm("large.recycle", L.T("Mover para a Lixeira"), sel.Select(s => (s.Path, s.Size)).ToList(), sel.Count == 1 ? "arquivo" : "arquivos")) return;
        await RunBusyAsync(L.T("Movendo para a Lixeira…"), ct => Task.Run(() =>
        {
            var (ok, bytes, failed) = RecycleHelper.Send(sel.Select(s => (s.Path, s.Size, (Action<bool, string>)((done, msg) => Ui(() =>
            {
                s.Status = msg;
                s.Failed = !done;
                s.IsSelected = false;
            })))), L.T("Arquivos grandes"));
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

        AddFolderCommand = new RelayCommand(() =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Adicionar pasta para procurar duplicados") };
            if (dlg.ShowDialog(Owner) == true && !Folders.Contains(dlg.FolderName, StringComparer.OrdinalIgnoreCase)) { Folders.Add(dlg.FolderName); SaveFolders(); }
        }, () => !IsBusy);
        RemoveFolderCommand = new RelayCommand(p => { if (p is string f) { Folders.Remove(f); SaveFolders(); } }, _ => !IsBusy);
        ScanCommand = new RelayCommand(() => _ = ScanAsync(), () => !IsBusy && Folders.Count > 0);
        ApplyRuleCommand = new RelayCommand(() => DuplicateService.AutoSelect(_groups, Rule.Key), () => _groups.Count > 0);
        SelectNoneCommand = new RelayCommand(() => { foreach (var f in Files) f.IsSelected = false; });
        DeleteCommand = new RelayCommand(() => _ = DeleteSelectedAsync(), () => !IsBusy && Files.Any(f => f.IsSelected && f.Status.Length == 0));
        OpenCommand = new RelayCommand(p => { if (p is DuplicateFile f) ProcessUtil.OpenFolder(f.Path); });
        NeverSuggestCommand = new RelayCommand(p =>
        {
            if (p is not DuplicateFile f || !ExclusionPrompt.Confirm(f.Path, "duplicates")) return;
            f.Group.Files.Remove(f);
            Files.Remove(f);
            // um grupo com uma cópia só deixa de ser duplicado
            if (f.Group.Files.Count < 2)
            {
                foreach (var other in f.Group.Files) Files.Remove(other);
                _groups.Remove(f.Group);
            }
            UpdateSelection();
        }, p => p is DuplicateFile && !IsBusy);
    }

    private List<DuplicateGroup> _groups = [];

    public ObservableCollection<string> Folders { get; } = [];
    public ObservableCollection<DuplicateFile> Files { get; } = [];
    public ICollectionView FilesView { get; }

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
    public KeyValuePair<string, string> Rule { get => _rule; set => Set(ref _rule, value); }

    private bool _skipHidden = true;
    public bool SkipHidden { get => _skipHidden; set => Set(ref _skipHidden, value); }

    private bool _skipDevFolders = true;
    /// <summary>Ignora .git, node_modules, bin, obj… (saídas de compilação são cópias de propósito).</summary>
    public bool SkipDevFolders { get => _skipDevFolders; set => Set(ref _skipDevFolders, value); }

    public RelayCommand AddFolderCommand { get; }
    public RelayCommand RemoveFolderCommand { get; }
    public RelayCommand ScanCommand { get; }
    public RelayCommand ApplyRuleCommand { get; }
    public RelayCommand SelectNoneCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand OpenCommand { get; }
    public RelayCommand NeverSuggestCommand { get; }

    private string _summary = L.T("Escolha as pastas e clique em Procurar duplicados.");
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
        var usable = _groups.Where(g => !g.AllSelected).SelectMany(g => g.Files).Where(f => f.IsSelected && f.Status.Length == 0).ToList();
        var blocked = _groups.Count(g => g.AllSelected);
        SelectionText = (usable.Count == 0 ? L.T("Nenhuma cópia selecionada") : usable.Count + L.T(" cópias selecionadas • ") + Format.Bytes(usable.Sum(f => f.Group.Size)))
                        + (blocked > 0 ? " • " + blocked + L.T(" grupos com todas as cópias marcadas serão ignorados") : "");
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
            foreach (var g in groups)
            {
                g.SelectionChanged += UpdateSelection;
                foreach (var f in g.Files) Files.Add(f);
            }
            DuplicateService.AutoSelect(groups, Rule.Key);
            var recoverable = groups.Sum(g => g.Recoverable);
            Summary = groups.Count == 0 ? L.T("Nenhum arquivo duplicado encontrado.")
                : groups.Count + (groups.Count == 1 ? L.T(" grupo de arquivos idênticos • ") : L.T(" grupos de arquivos idênticos • ")) + Format.Bytes(recoverable) + L.T(" podem ser liberados");
            UpdateSelection();
            Status(L.T("Duplicados: ") + Summary);
        });
    }

    private async Task DeleteSelectedAsync()
    {
        var sel = _groups.Where(g => !g.AllSelected).SelectMany(g => g.Files).Where(f => f.IsSelected && f.Status.Length == 0).ToList();
        if (sel.Count == 0) return;
        if (!RecycleHelper.Confirm("dupes.recycle", L.T("Remover cópias"), sel.Select(s => (s.Path, s.Group.Size)).ToList(), sel.Count == 1 ? L.T("cópia") : L.T("cópias"))) return;
        await RunBusyAsync(L.T("Movendo cópias para a Lixeira…"), ct => Task.Run(() =>
        {
            var (ok, bytes, failed) = RecycleHelper.Send(sel.Select(s => (s.Path, s.Group.Size, (Action<bool, string>)((done, msg) => Ui(() =>
            {
                s.Status = msg;
                s.Failed = !done;
                s.IsSelected = false;
            })))), "Duplicados");
            Status(ok + L.T(" cópias movidas para a Lixeira (") + Format.Bytes(bytes) + ")" + (failed > 0 ? ", " + failed + L.T(" falharam.") : "."));
        }, ct));
        UpdateSelection();
    }
}

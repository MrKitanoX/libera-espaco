using System.Collections.ObjectModel;
using System.Windows.Data;
using System.Windows.Media;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;
using LiberaEspaco.Native;
using LiberaEspaco.Services;
using LiberaEspaco.Views;

namespace LiberaEspaco.ViewModels;

/// <summary>Pasta de um programa ou jogo que pode mudar de disco.</summary>
public sealed record MoveCandidate(string Name, string Path, long Bytes, ImageSource? Icon)
{
    public string SizeText => Format.Bytes(Bytes);
}

public sealed record MovedRow(MovedFolder Folder)
{
    public string Name => System.IO.Path.GetFileName(Folder.Source);
    public string Detail => Folder.Source + "  →  " + Folder.Target;
    public string SizeText => Format.Bytes(Folder.Bytes);

    private readonly bool _linked = Junction.PointsTo(Folder.Source, Folder.Target), _hasFiles = Directory.Exists(Folder.Target),
        _sourceFree = !Directory.Exists(Folder.Source) && !Junction.IsLink(Folder.Source);
    private readonly bool _driveReady = Directory.Exists(System.IO.Path.GetPathRoot(Folder.Target));
    public bool HasFiles => _hasFiles;
    public bool IsFine => _linked && _hasFiles;
    /// <summary>O endereço antigo está livre ou ainda aponta para cá.</summary>
    public bool CanGoBack => _hasFiles && (_linked || _sourceFree);
    /// <summary>Com o disco desligado não dá para saber: nada é oferecido.</summary>
    public bool CanDiscard => _driveReady && !IsFine;
    public string DiscardText => _hasFiles ? L.T("Apagar o que sobrou") : L.T("Tirar da lista");
    public string Problem => IsFine ? "" : !_driveReady ? L.F("O disco {0} não está ligado.", Folder.Target[..2])
        : !_hasFiles ? L.T("Os arquivos não estão mais no outro disco.")
        : _sourceFree ? L.T("O endereço antigo sumiu. O programa foi desinstalado?")
        : L.T("Há outra pasta no endereço antigo. O programa foi instalado de novo?");
}

/// <summary>Página Mover de disco.</summary>
public sealed class MoveViewModel : PageViewModel
{
    private const long MinBytes = 500L << 20;
    private List<MoveCandidate> _all = [];

    public MoveViewModel()
    {
        Sort = new ListSort(CollectionViewSource.GetDefaultView(Candidates), null, c => ((MoveCandidate)c).Name,
            SortOption.By<MoveCandidate>(L.T("Tamanho"), c => c.Bytes, descending: true),
            SortOption.By<MoveCandidate>(L.T("Nome"), c => c.Name));
        RefreshCommand = new RelayCommand(() => _ = LoadAsync(), () => !IsBusy && !IsScanning);
        MoveCommand = new RelayCommand(p => { if (p is MoveCandidate c) _ = MoveAsync(c.Path); }, _ => !IsBusy && Destination is not null);
        ChooseCommand = new RelayCommand(Choose, () => !IsBusy && Destination is not null);
        BackCommand = new RelayCommand(p => { if (p is MovedRow r) _ = BackAsync(r); }, _ => !IsBusy);
        DiscardCommand = new RelayCommand(p => { if (p is MovedRow r) _ = SafeAsync(() => DiscardAsync(r)); }, _ => !IsBusy);
        OpenCommand = new RelayCommand(p => { if (p is string path) ProcessUtil.OpenFolder(path); });
    }

    public ObservableCollection<MoveCandidate> Candidates { get; } = [];
    public ObservableCollection<MovedRow> Moved { get; } = [];
    public bool HasMoved => Moved.Count > 0;
    public ObservableCollection<DriveChoice> Drives { get; } = [];
    public ListSort Sort { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand MoveCommand { get; }
    public RelayCommand ChooseCommand { get; }
    public RelayCommand BackCommand { get; }
    public RelayCommand DiscardCommand { get; }
    public RelayCommand OpenCommand { get; }

    private DriveChoice? _destination;
    public DriveChoice? Destination { get => _destination; set { if (Set(ref _destination, value)) { ShowCandidates(); RelayCommand.Refresh(); } } }

    private bool _oneDisk;
    /// <summary>Sem um segundo disco não há para onde mover.</summary>
    public bool OneDisk { get => _oneDisk; private set => Set(ref _oneDisk, value); }

    private bool _isScanning;
    public bool IsScanning { get => _isScanning; private set { if (Set(ref _isScanning, value)) { OnPropertyChanged(nameof(IsEmpty)); RelayCommand.Refresh(); } } }
    public bool IsEmpty => !IsScanning && !OneDisk && Candidates.Count == 0;

    protected override async Task OnFirstShowAsync()
    {
        var fixedUp = await Task.Run(() => MoveFolderService.Recover());
        if (fixedUp > 0) Status(L.P(fixedUp, "{0} mudança interrompida foi acertada.", "{0} mudanças interrompidas foram acertadas."));
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        var drives = await Task.Run(MoveFolderService.Destinations);
        var system = Path.GetPathRoot(Environment.SystemDirectory);
        var chosen = Destination?.Root;
        Drives.Clear();
        foreach (var d in drives) Drives.Add(new DriveChoice { Root = d.Name, Label = L.F("{0}  •  {1} livres", d.Name.TrimEnd('\\'), Format.Bytes(d.AvailableFreeSpace)), Total = d.TotalSize, Free = d.AvailableFreeSpace });
        OneDisk = Drives.Count < 2;
        ShowMoved();
        // o que mais se faz é aliviar o disco do Windows
        Destination = OneDisk ? null : Drives.FirstOrDefault(d => d.Root == chosen) ?? Drives.Where(d => d.Root != system).MaxBy(d => d.Free);
        if (OneDisk) return;
        IsScanning = true;
        try { _all = await Task.Run(FindCandidates); }
        finally { IsScanning = false; }
        ShowCandidates();
    }

    private static List<MoveCandidate> FindCandidates()
    {
        var list = new List<MoveCandidate>();
        foreach (var app in InstalledAppsService.GetPrograms().Where(a => Path.IsPathFullyQualified(a.InstallLocation)).DistinctBy(a => a.InstallLocation.TrimEnd('\\', '/'), StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var path = Path.GetFullPath(app.InstallLocation).TrimEnd('\\');
                if (!Directory.Exists(path) || DiskService.IsProtectedForDelete(path)) continue;
                var bytes = SizeOf(path);
                if (bytes >= MinBytes && MoveFolderService.WhyNot(path) is null) list.Add(new(app.Name, path, bytes, IconExtractor.GetIcon(app)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { Log.Warn("Mover de disco: " + app.Name + ": " + ex.Message); }
        }
        return list;
    }

    private static long SizeOf(string path) => new DirectoryInfo(path)
        .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(f => f.Length);

    private void ShowCandidates()
    {
        Candidates.Clear();
        foreach (var c in _all.Where(c => Destination is null || !c.Path.StartsWith(Destination.Root, StringComparison.OrdinalIgnoreCase))) Candidates.Add(c);
        Sort.Apply();
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void ShowMoved()
    {
        Moved.Clear();
        foreach (var m in MoveFolderService.Load().Where(m => m.Stage == MoveStage.Done).OrderByDescending(m => m.When)) Moved.Add(new(m));
        OnPropertyChanged(nameof(HasMoved));
    }

    private void Choose()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Escolha a pasta para mover") };
        if (dlg.ShowDialog(Owner) == true) _ = MoveAsync(dlg.FolderName);
    }

    private static void Refuse(string text) => ConfirmDialog.Show(Owner, L.T("Não dá para mover"), text, "OK", info: true);

    private static bool AskToClose(string folder)
    {
        var open = MoveFolderService.RunningFrom(folder);
        if (open.Count == 0) return true;
        Refuse(L.T("Feche antes de continuar:") + "\n" + string.Join("\n", open.Select(o => "• " + o)));
        return false;
    }

    private async Task MoveAsync(string folder)
    {
        if (IsBusy || Destination is not { } drive) return;
        folder = folder.TrimEnd('\\');
        var refusal = await Task.Run(() => folder.StartsWith(drive.Root, StringComparison.OrdinalIgnoreCase) ? L.T("A pasta já está no disco escolhido.") : MoveFolderService.WhyNot(folder));
        if (refusal is not null) { Refuse(refusal); return; }
        if (!AskToClose(folder)) return;
        var target = MoveFolderService.TargetFor(folder, drive.Root);
        if (!ConfirmDialog.Ask("move.folder", L.T("Mover de disco"),
                folder + "\n→ " + target + "\n\n" +
                L.T("Os arquivos são copiados e conferidos um a um. Só depois o original é apagado e o endereço antigo passa a levar para o disco novo, então atalhos e programas continuam funcionando.") + "\n\n" +
                L.F("Não abra nada desta pasta até terminar. Depois, ela só funciona com o disco {0} ligado ao PC.", drive.Root.TrimEnd('\\')),
                L.T("Mover"))) return;
        MovedFolder? done = null;
        await WorkAsync(L.T("Lendo a pasta…"), (progress, ct) => done = MoveFolderService.Move(folder, target, progress, ct));
        if (done is not null)
        {
            _all.RemoveAll(c => DiskService.IsUnder(c.Path, folder));
            Status(L.F("{0} movidos para {1}.", Format.Bytes(done.Bytes), drive.Root.TrimEnd('\\')));
        }
        await RefreshDrivesAsync();
    }

    private async Task BackAsync(MovedRow row)
    {
        if (IsBusy || !AskToClose(row.Folder.Target)) return;
        if (!ConfirmDialog.Ask("move.back", L.T("Trazer de volta"),
                row.Folder.Target + "\n→ " + row.Folder.Source + "\n\n" + L.T("Os arquivos são copiados de volta e conferidos antes de saírem do outro disco. Não abra nada desta pasta até terminar."), L.T("Trazer de volta"))) return;
        var ok = false;
        await WorkAsync(L.T("Lendo a pasta…"), (progress, ct) => { MoveFolderService.MoveBack(row.Folder, progress, ct); ok = true; });
        if (ok) Status(L.F("{0} voltou para o endereço original.", row.Name));
        await RefreshDrivesAsync();
    }

    /// <summary>O programa saiu, mas a pasta ficou no outro disco (ou o contrário).</summary>
    private async Task DiscardAsync(MovedRow row)
    {
        if (IsBusy || !new MovedRow(row.Folder).CanDiscard) { ShowMoved(); return; }
        var target = row.Folder.Target;
        if (!row.HasFiles)
        {
            if (!ConfirmDialog.Ask("move.forget", L.T("Tirar da lista"), row.Detail + "\n\n" + L.T("Nenhum arquivo é apagado: sai só o registro e, se ainda existir, o atalho que ficou no endereço antigo. Se o disco apenas mudou de letra, não continue."), L.T("Tirar da lista"))) return;
        }
        else
        {
            if (!AskToClose(target)) return;
            List<(string, long)> list = [(target, await Task.Run(() => SizeOf(target)))];
            if (!RecycleHelper.Confirm("move.discard", L.T("Apagar o que sobrou"), list, L.T("pasta"))) return;
            var gone = false;
            await RunBusyAsync(L.T("Movendo para a Lixeira…"), ct => Task.Run(() =>
                RecycleHelper.Send(list.Select(i => (i.Item1, i.Item2, (Action<bool, string>)((done, text) => { gone = done; if (!done) Status(text); }))), L.T("Mover de disco"), ct), ct));
            if (!gone) return;
        }
        await Task.Run(() => MoveFolderService.Forget(target));
        Status(L.F("{0} saiu da lista.", row.Name));
        await RefreshDrivesAsync();
    }

    private async Task WorkAsync(string text, Action<IProgress<MoveProgress>, CancellationToken> work)
    {
        string? error = null;
        await RunBusyAsync(text, async ct =>
        {
            var progress = new Progress<MoveProgress>(p => { BusyText = p.Text; Progress = p.Percent; });
            try { await Task.Run(() => work(progress, ct), CancellationToken.None); }
            catch (Exception ex) when (ex is MoveException or IOException or UnauthorizedAccessException) { error = ex.Message; Log.Warn("Mover de disco: " + ex.Message); }
        });
        if (error is not null) Refuse(error);
    }

    /// <summary>Atualiza os espaços livres sem medir os programas de novo.</summary>
    private Task RefreshDrivesAsync()
    {
        var root = Destination?.Root;
        for (var i = 0; i < Drives.Count; i++)
        {
            var d = Drives[i];
            var info = new DriveInfo(d.Root);
            Drives[i] = new DriveChoice { Root = d.Root, Label = L.F("{0}  •  {1} livres", d.Root.TrimEnd('\\'), Format.Bytes(info.AvailableFreeSpace)), Total = d.Total, Free = info.AvailableFreeSpace };
        }
        Destination = Drives.FirstOrDefault(d => d.Root == root);
        ShowMoved();
        ShowCandidates();
        return Task.CompletedTask;
    }
}

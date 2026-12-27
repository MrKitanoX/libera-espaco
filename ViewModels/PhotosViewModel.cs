using System.Collections.ObjectModel;
using System.Windows.Data;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;
using LiberaEspaco.Services;
using LiberaEspaco.Views;

namespace LiberaEspaco.ViewModels;

/// <summary>Página Fotos parecidas. Nada vem marcado: quem decide qual foto sai é o usuário, olhando.</summary>
public sealed class PhotosViewModel : PageViewModel
{
    public PhotosViewModel()
    {
        var saved = SettingsService.Current.PhotoFolders;
        string[] defaults = [Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop)];
        foreach (var f in (saved.Count > 0 ? [.. saved] : defaults).Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)) Folders.Add(f);
        _level = Levels[0];
        Sort = new ListSort(CollectionViewSource.GetDefaultView(Groups), null, g => ((PhotoGroup)g).FirstName,
            SortOption.By<PhotoGroup>(L.T("Espaço a liberar"), g => g.Recoverable, descending: true),
            SortOption.By<PhotoGroup>(L.T("Quantidade"), g => g.Files.Count, descending: true),
            SortOption.By<PhotoGroup>(L.T("Data"), g => g.Newest, descending: true),
            SortOption.By<PhotoGroup>(L.T("Nome"), g => g.FirstName));

        AddFolderCommand = new RelayCommand(() =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Adicionar pasta de fotos") };
            if (dlg.ShowDialog(Owner) == true && !Folders.Contains(dlg.FolderName, StringComparer.OrdinalIgnoreCase)) { Folders.Add(dlg.FolderName); SaveFolders(); }
        }, () => !IsBusy);
        RemoveFolderCommand = new RelayCommand(p => { if (p is string f) { Folders.Remove(f); SaveFolders(); } }, _ => !IsBusy);
        ScanCommand = new RelayCommand(() => _ = ScanAsync(), () => !IsBusy && Folders.Count > 0);
        SelectWorseCommand = new RelayCommand(() => { foreach (var f in Groups.SelectMany(g => g.Files)) f.IsSelected = !f.IsBest; }, () => HasGroups);
        SelectNoneCommand = new RelayCommand(() => { foreach (var f in Groups.SelectMany(g => g.Files)) f.IsSelected = false; });
        DeleteCommand = new RelayCommand(() => _ = DeleteAsync(), () => !IsBusy && Selected.Count > 0);
        OpenCommand = new RelayCommand(p => { if (p is PhotoFile f) OpenPhoto(f); });
        ShowCommand = new RelayCommand(p => { if (p is PhotoFile f) ProcessUtil.OpenFolder(f.Path); });
    }

    public ObservableCollection<string> Folders { get; } = [];
    public ObservableCollection<PhotoGroup> Groups { get; } = [];
    public bool HasGroups => Groups.Count > 0;
    public ListSort Sort { get; }
    /// <summary>Chave: só as quase iguais.</summary>
    public IReadOnlyList<KeyValuePair<bool, string>> Levels { get; } = [new(true, L.T("Quase iguais")), new(false, L.T("Parecidas"))];
    private KeyValuePair<bool, string> _level;
    public KeyValuePair<bool, string> Level { get => _level; set => Set(ref _level, value); }

    public RelayCommand AddFolderCommand { get; }
    public RelayCommand RemoveFolderCommand { get; }
    public RelayCommand ScanCommand { get; }
    public RelayCommand RefreshCommand => ScanCommand;
    public RelayCommand SelectWorseCommand { get; }
    public RelayCommand SelectNoneCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand OpenCommand { get; }
    public RelayCommand ShowCommand { get; }

    private string _summary = L.T("Acha a mesma foto em tamanhos diferentes e fotos tiradas em sequência.");
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    private string _selectionText = "";
    public string SelectionText { get => _selectionText; private set => Set(ref _selectionText, value); }
    private string _emptyTitle = L.T("Encontre fotos parecidas"), _emptyText = L.T("Escolha as pastas acima e clique em Procurar. Nada é marcado sozinho: você compara e decide.");
    public string EmptyTitle { get => _emptyTitle; private set => Set(ref _emptyTitle, value); }
    public string EmptyText { get => _emptyText; private set => Set(ref _emptyText, value); }

    private List<PhotoFile> Selected => Groups.Where(g => !g.AllSelected).SelectMany(g => g.Files).Where(f => f.IsSelected).ToList();

    private void SaveFolders()
    {
        SettingsService.Current.PhotoFolders = [.. Folders];
        SettingsService.Save();
    }

    private static void OpenPhoto(PhotoFile f)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(f.Path) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { Status(L.T("Erro: ") + ex.Message); }
    }

    private void Update()
    {
        OnPropertyChanged(nameof(HasGroups));
        Summary = Groups.Count == 0 ? L.T("Nenhuma foto parecida encontrada.")
            : L.P(Groups.Count, "{0} grupo", "{0} grupos") + "  •  " + L.F("até {0} a liberar", Format.Bytes(Groups.Sum(g => g.Recoverable)));
        var selected = Selected;
        SelectionText = selected.Count == 0 ? L.T("Nenhuma foto marcada") : L.P(selected.Count, "{0} foto marcada", "{0} fotos marcadas") + "  •  " + Format.Bytes(selected.Sum(f => f.Size));
        RelayCommand.Refresh();
    }

    private Task ScanAsync() => RunBusyAsync(L.T("Listando arquivos…"), async ct =>
    {
        var progress = new Progress<(string Text, double Percent)>(p => { BusyText = p.Text; Progress = p.Percent; });
        var groups = await SimilarPhotoService.ScanAsync([.. Folders], Level.Key, progress, ct);
        Groups.Clear();
        var changed = new UiCoalescer(Update);
        foreach (var g in groups) { g.SelectionChanged += changed.Request; Groups.Add(g); }
        Sort.Apply();
        (EmptyTitle, EmptyText) = (L.T("Nenhuma foto parecida"), L.T("Para procurar mais, adicione pastas ou escolha Parecidas."));
        Update();
        Status(L.T("Fotos parecidas") + ": " + Summary);
    }, readOnly: true);

    private async Task DeleteAsync()
    {
        var wanted = Selected.Count;
        // a busca pode ter sido feita há horas: confere de novo se a foto que fica ainda existe
        var list = SimilarPhotoService.SafeToDelete(Groups.Where(g => !g.AllSelected));
        if (list.Count < wanted)
            ConfirmDialog.Show(Owner, L.T("Alguns arquivos mudaram"), L.P(wanted - list.Count, "{0} foto mudou ou sumiu depois da busca e não será apagada.", "{0} fotos mudaram ou sumiram depois da busca e não serão apagadas."), "OK", info: true);
        if (list.Count == 0 || !RecycleHelper.Confirm("photos.recycle", L.T("Remover fotos"), list.Select(f => (f.Path, f.Size)).ToList(), list.Count == 1 ? L.T("foto") : L.T("fotos"))) return;
        await RunBusyAsync(L.T("Movendo para a Lixeira…"), ct => Task.Run(() =>
        {
            var (ok, bytes, failed) = RecycleHelper.Send(list.Select(f => (f.Path, f.Size, (Action<bool, string>)((done, _) => f.Removed = done))), L.T("Fotos parecidas"), ct);
            Status(L.P(ok, "{0} foto movida para a Lixeira", "{0} fotos movidas para a Lixeira") + " (" + Format.Bytes(bytes) + ")" + (failed > 0 ? ", " + failed + L.T(" falharam.") : "."));
        }, ct));
        foreach (var g in Groups.ToList())
        {
            foreach (var gone in g.Files.Where(f => f.Removed).ToList()) g.Files.Remove(gone);
            if (g.Files.Count < 2) Groups.Remove(g); else g.Refresh();
        }
        Update();
    }
}

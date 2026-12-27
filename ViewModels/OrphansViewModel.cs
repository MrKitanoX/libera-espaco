using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;
using LiberaEspaco.Services;

namespace LiberaEspaco.ViewModels;

public sealed class OrphansViewModel : PageViewModel
{
    public OrphansViewModel()
    {
        _minAge = AgeOptions[1];
        ItemsView = CollectionViewSource.GetDefaultView(Items);
        ItemsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(OrphanItem.Area)));
        Sort = new ListSort(ItemsView, o => ((OrphanItem)o).Area, o => ((OrphanItem)o).Name,
            SortOption.Original(L.T("Ordem padrão")),
            SortOption.By<OrphanItem>(L.T("Tamanho"), i => i.Size > 0 ? i.Size : null, descending: true),
            SortOption.By<OrphanItem>(L.T("Nome"), i => i.Name),
            SortOption.By<OrphanItem>(L.T("Tempo sem uso"), i => i.LastActivity == DateTime.MinValue ? null : -i.LastActivity.Ticks, descending: true),
            SortOption.By<OrphanItem>(L.T("Confiança"), i => -(int)i.Confidence, descending: true));

        ScanCommand = new RelayCommand(() => _ = ScanAsync(), () => !IsBusy && (AppData || ProgramData || ProgramFiles || Shortcuts));
        SelectRecommendedCommand = new RelayCommand(() => { foreach (var i in Pending) i.IsSelected = i.Confidence != Confidence.Low; });
        SelectAllCommand = new RelayCommand(() => { foreach (var i in Pending) i.IsSelected = true; });
        SelectNoneCommand = new RelayCommand(() => { foreach (var i in Items) i.IsSelected = false; });
        DeleteCommand = new RelayCommand(() => _ = DeleteAsync(), () => !IsBusy && Pending.Any(i => i.IsSelected));
        OpenCommand = new RelayCommand(p => { if (p is OrphanItem i) ProcessUtil.OpenFolder(i.Path); });
        NeverSuggestCommand = new RelayCommand(p =>
        {
            if (p is not OrphanItem i || !ExclusionPrompt.Confirm(i.Path, "orphans")) return;
            Items.Remove(i);
            UpdateSelection();
        }, p => p is OrphanItem && !IsBusy);
        GoogleCommand = new RelayCommand(p =>
        {
            if (p is not OrphanItem i) return;
            var q = i.Kind == OrphanKind.BrokenShortcut
                ? "\"" + Path.GetFileNameWithoutExtension(i.Path) + "\" programa"
                : L.T("pasta \"") + i.Name + L.T("\" em ") + i.Area + L.T(" o que é pode apagar");
            ProcessUtil.GoogleSearch(q);
        });
    }

    public ObservableCollection<OrphanItem> Items { get; } = [];
    public ICollectionView ItemsView { get; }
    public ListSort Sort { get; }
    private IEnumerable<OrphanItem> Pending => Items.Where(i => i.Status.Length == 0);

    public IReadOnlyList<KeyValuePair<int, string>> AgeOptions { get; } =
    [
        new(90, L.T("Sem alteração há 3 meses")), new(180, L.T("Sem alteração há 6 meses")), new(365, L.T("Sem alteração há 1 ano")), new(730, L.T("Sem alteração há 2 anos")),
    ];

    private KeyValuePair<int, string> _minAge;
    public KeyValuePair<int, string> MinAge { get => _minAge; set => Set(ref _minAge, value); }

    private bool _appData = true;
    public bool AppData { get => _appData; set { if (Set(ref _appData, value)) RelayCommand.Refresh(); } }
    private bool _programData = true;
    public bool ProgramData { get => _programData; set { if (Set(ref _programData, value)) RelayCommand.Refresh(); } }
    private bool _programFiles = true;
    public bool ProgramFiles { get => _programFiles; set { if (Set(ref _programFiles, value)) RelayCommand.Refresh(); } }
    private bool _shortcuts = true;
    public bool Shortcuts { get => _shortcuts; set { if (Set(ref _shortcuts, value)) RelayCommand.Refresh(); } }

    public RelayCommand ScanCommand { get; }
    public RelayCommand RefreshCommand => ScanCommand;
    public RelayCommand SelectRecommendedCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand SelectNoneCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand OpenCommand { get; }
    public RelayCommand NeverSuggestCommand { get; }
    public RelayCommand GoogleCommand { get; }

    private string _summary = L.T("Pastas e atalhos deixados por programas que você já desinstalou.");
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    private string _selectionText = "";
    public string SelectionText { get => _selectionText; private set => Set(ref _selectionText, value); }

    private bool _scanned;
    public bool Scanned { get => _scanned; private set => Set(ref _scanned, value); }

    private void UpdateSelection()
    {
        var sel = Pending.Where(i => i.IsSelected).ToList();
        SelectionText = sel.Count == 0 ? L.T("Nenhum item selecionado") : sel.Count + (sel.Count == 1 ? L.T(" item selecionado • ") : L.T(" itens selecionados • ")) + Format.Bytes(sel.Sum(i => i.Size));
        RelayCommand.Refresh();
    }

    protected override Task OnFirstShowAsync() => ScanAsync();

    private async Task ScanAsync()
    {
        await RunBusyAsync(L.T("Montando a lista do que está em uso…"), async ct =>
        {
            var items = await OrphanService.ScanAsync(MinAge.Key, AppData, ProgramData, ProgramFiles, Shortcuts, TextProgress(), ct);
            Items.Clear();
            var selection = new UiCoalescer(UpdateSelection);
            foreach (var i in items)
            {
                i.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(OrphanItem.IsSelected)) selection.Request(); };
                Items.Add(i);
            }
            Scanned = true;
            var bytes = items.Sum(i => i.Size);
            Summary = items.Count == 0
                ? L.T("Tudo o que está nessas pastas pertence a algum programa ou foi usado há pouco tempo.")
                : items.Count + (items.Count == 1 ? L.T(" sobra encontrada") : L.T(" sobras encontradas")) + (bytes > 0 ? " • " + Format.Bytes(bytes) : "") + L.T(". Confira antes de remover.");
            UpdateSelection();
            Status(L.T("Sobras antigas: ") + items.Count + L.T(" itens (") + Format.Bytes(bytes) + ").");
        }, readOnly: true);
    }

    private async Task DeleteAsync()
    {
        var sel = Pending.Where(i => i.IsSelected).ToList();
        if (sel.Count == 0) return;
        if (!RecycleHelper.Confirm("orphans.recycle", L.T("Remover sobras antigas"), sel.Select(i => (i.Path, i.Size)).ToList(), sel.Count == 1 ? L.T("item") : L.T("itens"))) return;
        await RunBusyAsync(L.T("Movendo para a Lixeira…"), ct => Task.Run(() =>
        {
            var (ok, bytes, failed) = RecycleHelper.Send(sel.Select(i => (i.Path, i.Size, (Action<bool, string>)((done, msg) => Ui(() =>
            {
                i.Status = msg;
                i.Failed = !done;
                i.IsSelected = false;
            })))), L.T("Sobras antigas"), ct);
            Status(ok + L.T(" sobras movidas para a Lixeira (") + Format.Bytes(bytes) + ")" + (failed > 0 ? ", " + failed + L.T(" falharam.") : "."));
        }, ct));
        UpdateSelection();
    }
}

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Services;
using LiberaEspaco.Views;

namespace LiberaEspaco.ViewModels;

public enum StartupFilter { All, Enabled, Disabled }

public sealed class StartupViewModel : PageViewModel
{
    public StartupViewModel()
    {
        ItemsView = CollectionViewSource.GetDefaultView(Items);
        ItemsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(StartupItem.Group)));
        Sort = new ListSort(ItemsView, o => ((StartupItem)o).Group, o => ((StartupItem)o).Name,
            SortOption.By<StartupItem>(L.T("Nome"), i => i.Name),
            SortOption.By<StartupItem>(L.T("Fabricante"), i => i.Publisher.Length > 0 ? i.Publisher : null),
            SortOption.By<StartupItem>(L.T("Ativados primeiro"), i => i.IsEnabled, descending: true));
        ItemsView.Filter = o => o is StartupItem i && (Filter == StartupFilter.All || i.IsEnabled == (Filter == StartupFilter.Enabled)) && (SearchText.Length == 0 || SearchText.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).All(i.SearchBlob.Contains));

        RefreshCommand = new RelayCommand(() => _ = LoadAsync(), () => !IsBusy);
        ToggleCommand = new RelayCommand(p => Toggle(p as StartupItem), p => p is StartupItem i && i.CanToggle && !IsBusy);
        DeleteCommand = new RelayCommand(p => Delete(p as StartupItem), p => p is StartupItem i && i.CanDelete && !IsBusy);
        OpenCommand = new RelayCommand(p =>
        {
            if (p is not StartupItem i) return;
            switch (i.Source)
            {
                case StartupSource.Task: ProcessUtil.OpenUrl("taskschd.msc"); break;
                case StartupSource.Service: ProcessUtil.OpenRegistryKey(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + i.Location); break;
                case StartupSource.FolderUser or StartupSource.FolderCommon: ProcessUtil.OpenFolder(i.Location); break;
                default:
                    if (File.Exists(i.TargetPath)) ProcessUtil.OpenFolder(i.TargetPath); else ProcessUtil.OpenRegistryKey(i.Location);
                    break;
            }
        });
        GoogleCommand = new RelayCommand(p =>
        {
            if (p is StartupItem i) ProcessUtil.GoogleSearch("\"" + (i.TargetPath.Length > 0 ? Path.GetFileName(i.TargetPath) : i.Name) + "\" " + i.Name + " " + L.T("inicialização é seguro desativar"));
        });
        ClearSearchCommand = new RelayCommand(() => SearchText = "");
        ClearFiltersCommand = new RelayCommand(() => { Filter = StartupFilter.All; SearchText = ""; });
    }

    protected override Task OnFirstShowAsync() => LoadAsync();

    public ObservableCollection<StartupItem> Items { get; } = [];
    public ICollectionView ItemsView { get; }
    public ListSort Sort { get; }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand ToggleCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand OpenCommand { get; }
    public RelayCommand GoogleCommand { get; }
    public RelayCommand ClearSearchCommand { get; }
    public RelayCommand ClearFiltersCommand { get; }

    private string _searchText = "";
    public string SearchText { get => _searchText; set { if (Set(ref _searchText, value)) RefreshView(); } }

    private StartupFilter _filter;
    public StartupFilter Filter { get => _filter; set { if (Set(ref _filter, value)) RefreshView(); } }

    private bool _isListEmpty;
    public bool IsListEmpty { get => _isListEmpty; private set => Set(ref _isListEmpty, value); }

    private void RefreshView()
    {
        ItemsView.Refresh();
        IsListEmpty = ItemsView.IsEmpty;
    }

    private string _summary = "";
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    private void UpdateSummary()
    {
        var on = Items.Count(i => i.IsEnabled);
        var broken = Items.Count(i => !i.TargetExists);
        Summary = L.F("{0} de {1} ativados", on, Items.Count) + (broken > 0 ? " • " + L.F("{0} sem o arquivo", broken) : "");
    }

    public async Task LoadAsync()
    {
        await RunBusyAsync(L.T("Lendo os itens de inicialização…"), async ct =>
        {
            var list = await StartupService.LoadAsync();
            Items.Clear();
            foreach (var i in list) Items.Add(i);
            UpdateSummary();
            RefreshView();
            Status(Items.Count + L.T(" itens de inicialização encontrados."));
            _ = Task.Run(() =>
            {
                foreach (var i in list)
                {
                    var icon = IconExtractor.GetFileIcon(i.TargetPath);
                    if (icon is not null) Ui(() => i.Icon = icon);
                }
            });
        }, readOnly: true);
    }

    private void Toggle(StartupItem? item)
    {
        if (item is null) return;
        var target = !item.IsEnabled;
        var isService = item.Source == StartupSource.Service;
        var ok = target
            ? ConfirmDialog.Ask(isService ? "startup.service-on" : "startup.enable", L.T("Ativar na inicialização"),
                L.T("Ativar \"") + item.Name + "\"?\n\n" + (isService ? L.T("O serviço volta a iniciar automaticamente com o Windows.") : L.T("O programa volta a abrir sozinho junto com o Windows.")), L.T("Ativar"))
            : ConfirmDialog.Ask(isService ? "startup.service-off" : "startup.disable", L.T("Desativar da inicialização"),
                L.T("Desativar \"") + item.Name + "\"?\n\n" + (isService
                    ? L.T("O serviço passa a iniciar manualmente. Desativar serviços de drivers ou de segurança pode fazer recursos pararem de funcionar.")
                    : L.T("O programa não é desinstalado: só deixa de abrir sozinho com o Windows.")) + L.T(" Dá para reativar aqui a qualquer momento."),
                L.T("Desativar"));
        if (!ok) { item.Resync(); return; }
        var error = StartupService.SetEnabled(item, target);
        if (error is null)
        {
            item.IsEnabled = target;
            item.Failed = false;
            item.Status = item.Source == StartupSource.Service
                ? (target ? L.T("Volta a iniciar automaticamente") : L.T("Passa a iniciar manualmente")) + L.T(" a partir da próxima inicialização")
                : target ? L.T("Ativado") : L.T("Desativado (vale a partir do próximo logon)");
            Log.Info("Inicialização: " + item.Name + " " + (target ? "ativado" : "desativado"));
            Status(item.Name + (target ? L.T(" ativado.") : L.T(" desativado.")));
        }
        else
        {
            item.Failed = true;
            item.Status = L.T("Falhou: ") + error;
            item.Resync();
            Log.Warn("Inicialização: falha ao alterar " + item.Name + ": " + error);
        }
        UpdateSummary();
    }

    private void Delete(StartupItem? item)
    {
        if (item is null) return;
        var what = item.Source switch
        {
            StartupSource.Task => L.T("a tarefa agendada \"") + item.Location + "\"",
            StartupSource.FolderUser or StartupSource.FolderCommon => L.T("o atalho \"") + item.ValueName + L.T("\" (vai para a Lixeira)"),
            _ => L.T("a entrada \"") + item.Name + L.T("\" do registro")
        };
        var msg = L.T("Excluir ") + what + L.T("?\n\nO programa não é desinstalado: só deixa de abrir com o Windows. Um backup fica na página Backups.") +
                  (item.TargetExists ? L.T("\n\nSe quiser só impedir que abra, prefira Desativar.") : L.T("\n\nO arquivo que ela executa não existe mais, então excluir é seguro."));
        if (!ConfirmDialog.Ask("startup.delete", L.T("Excluir item de inicialização"), msg, L.T("Excluir"), danger: true)) return;
        var error = StartupService.Delete(item);
        if (error is null)
        {
            Items.Remove(item);
            UpdateSummary();
            IsListEmpty = ItemsView.IsEmpty;
            Log.Info("Inicialização: excluído " + item.Name);
            Status(item.Name + L.T(" excluído da inicialização."));
        }
        else
        {
            item.Failed = true;
            item.Status = L.T("Falhou: ") + error;
            Log.Warn("Inicialização: falha ao excluir " + item.Name + ": " + error);
        }
    }
}

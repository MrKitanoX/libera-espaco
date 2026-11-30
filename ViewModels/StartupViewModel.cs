using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Services;
using LiberaEspaco.Views;

namespace LiberaEspaco.ViewModels;

public sealed class StartupViewModel : PageViewModel
{
    public StartupViewModel()
    {
        ItemsView = CollectionViewSource.GetDefaultView(Items);
        ItemsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(StartupItem.Group)));
        ItemsView.SortDescriptions.Add(new SortDescription(nameof(StartupItem.Group), ListSortDirection.Ascending));
        ItemsView.SortDescriptions.Add(new SortDescription(nameof(StartupItem.Name), ListSortDirection.Ascending));
        ItemsView.Filter = o => o is StartupItem i && (SearchText.Length == 0 || SearchText.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).All(i.SearchBlob.Contains));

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
            if (p is StartupItem i) ProcessUtil.GoogleSearch("\"" + (i.TargetPath.Length > 0 ? Path.GetFileName(i.TargetPath) : i.Name) + "\" " + i.Name + " inicialização é seguro desativar");
        });
        ClearSearchCommand = new RelayCommand(() => SearchText = "");
    }

    protected override Task OnFirstShowAsync() => LoadAsync();

    public ObservableCollection<StartupItem> Items { get; } = [];
    public ICollectionView ItemsView { get; }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand ToggleCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand OpenCommand { get; }
    public RelayCommand GoogleCommand { get; }
    public RelayCommand ClearSearchCommand { get; }

    private string _searchText = "";
    public string SearchText { get => _searchText; set { if (Set(ref _searchText, value)) ItemsView.Refresh(); } }

    private string _summary = "";
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    private void UpdateSummary()
    {
        var on = Items.Count(i => i.IsEnabled);
        Summary = Items.Count + " itens • " + on + " ativados • " + (Items.Count - on) + " desativados"
                  + (Items.Any(i => !i.TargetExists) ? " • " + Items.Count(i => !i.TargetExists) + " apontam para arquivo inexistente" : "");
    }

    public async Task LoadAsync()
    {
        await RunBusyAsync("Lendo os itens de inicialização…", async ct =>
        {
            var list = await StartupService.LoadAsync();
            Items.Clear();
            foreach (var i in list) Items.Add(i);
            UpdateSummary();
            Status(Items.Count + " itens de inicialização encontrados.");
            _ = Task.Run(() =>
            {
                foreach (var i in list)
                {
                    var icon = IconExtractor.GetFileIcon(i.TargetPath);
                    if (icon is not null) Ui(() => i.Icon = icon);
                }
            });
        });
    }

    private void Toggle(StartupItem? item)
    {
        if (item is null) return;
        var target = !item.IsEnabled;
        var error = StartupService.SetEnabled(item, target);
        if (error is null)
        {
            item.IsEnabled = target;
            item.Failed = false;
            item.Status = item.Source == StartupSource.Service
                ? (target ? "Volta a iniciar automaticamente" : "Passa a iniciar manualmente") + " a partir da próxima inicialização"
                : target ? "Ativado" : "Desativado (vale a partir do próximo logon)";
            Log.Info("Inicialização: " + item.Name + " " + (target ? "ativado" : "desativado"));
            Status(item.Name + (target ? " ativado." : " desativado."));
        }
        else
        {
            item.Failed = true;
            item.Status = "Falhou: " + error;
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
            StartupSource.Task => "a tarefa agendada \"" + item.Location + "\"",
            StartupSource.FolderUser or StartupSource.FolderCommon => "o atalho \"" + item.ValueName + "\" (vai para a Lixeira)",
            _ => "a entrada \"" + item.Name + "\" do registro"
        };
        var msg = "Excluir " + what + "?\n\nO programa não é desinstalado: só deixa de abrir com o Windows. Um backup fica na página Backups." +
                  (item.TargetExists ? "\n\nSe quiser só impedir que abra, prefira Desativar." : "\n\nO arquivo que ela executa não existe mais, então excluir é seguro.");
        if (!ConfirmDialog.Show(Owner, "Excluir item de inicialização", msg, "Excluir", danger: true)) return;
        var error = StartupService.Delete(item);
        if (error is null)
        {
            Items.Remove(item);
            UpdateSummary();
            Log.Info("Inicialização: excluído " + item.Name);
            Status(item.Name + " excluído da inicialização.");
        }
        else
        {
            item.Failed = true;
            item.Status = "Falhou: " + error;
        }
    }
}

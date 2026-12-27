using System.Collections.ObjectModel;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;
using LiberaEspaco.Services;
using LiberaEspaco.Views;

namespace LiberaEspaco.ViewModels;

public sealed record BenchmarkSizeChoice(int MB, string Text);

/// <summary>Um dos quatro números do painel.</summary>
public sealed class BenchmarkCell(string title, string hint) : ObservableObject
{
    public string Title { get; } = title;
    public string Hint { get; } = hint;

    private string _speed = "", _iops = "";
    public string Speed { get => _speed; private set => Set(ref _speed, value); }
    public string Iops { get => _iops; private set => Set(ref _iops, value); }

    public void Show(DiskMeasure? m, bool running)
    {
        Speed = m is null && running ? "…" : DiskBenchmarkService.SpeedText(m);
        Iops = DiskBenchmarkService.IopsText(m);
    }
}

/// <summary>Painel de teste de velocidade do disco, exibido dentro da página Saúde dos discos.</summary>
public sealed class DiskBenchmarkViewModel : PageViewModel
{
    private List<DiskBenchmarkResult> _saved = [];

    public DiskBenchmarkViewModel()
    {
        Sizes = [new(512, "512 MB"), new(1024, "1 GB")];
        _selectedSize = Sizes[0];
        var sequential = L.T("Arquivos grandes: blocos de 1 MB, 8 pedidos ao mesmo tempo.");
        var random = L.T("Arquivos pequenos: blocos de 4 KB em posições aleatórias, um pedido por vez.");
        Cells =
        [
            new(L.T("Leitura sequencial"), sequential), new(L.T("Gravação sequencial"), sequential),
            new(L.T("Leitura aleatória 4K"), random), new(L.T("Gravação aleatória 4K"), random)
        ];
        TestCommand = new RelayCommand(() => _ = TestAsync(), () => !IsBusy && SelectedDrive is not null);
        RefreshCommand = new RelayCommand(() => _ = SafeAsync(LoadDrivesAsync), () => !IsBusy);
    }

    public ObservableCollection<DiskBenchmarkDrive> Drives { get; } = [];
    public IReadOnlyList<BenchmarkSizeChoice> Sizes { get; }
    public IReadOnlyList<BenchmarkCell> Cells { get; }
    public RelayCommand TestCommand { get; }
    public RelayCommand RefreshCommand { get; }

    private DiskBenchmarkDrive? _selectedDrive;
    public DiskBenchmarkDrive? SelectedDrive
    {
        get => _selectedDrive;
        set
        {
            if (!Set(ref _selectedDrive, value)) return;
            Error = "";
            ShowSaved();
            RelayCommand.Refresh();
        }
    }

    private BenchmarkSizeChoice _selectedSize;
    public BenchmarkSizeChoice SelectedSize { get => _selectedSize; set { if (value is not null && Set(ref _selectedSize, value)) Error = ""; } }

    private bool _hasResult;
    /// <summary>Há números para mostrar (salvos ou do teste em andamento).</summary>
    public bool HasResult { get => _hasResult; private set => Set(ref _hasResult, value); }

    private string _summary = "";
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    private string _dateText = "";
    public string DateText { get => _dateText; private set => Set(ref _dateText, value); }

    private string _error = "";
    public string Error { get => _error; private set => Set(ref _error, value); }

    protected override Task OnFirstShowAsync() => LoadDrivesAsync();

    private async Task LoadDrivesAsync()
    {
        var (drives, saved) = await Task.Run(() =>
        {
            var list = DiskBenchmarkService.ListDrives();
            foreach (var d in list.Where(d => !d.ReadOnly)) DiskBenchmarkService.CleanLeftovers(d.Root);
            return (list, DiskBenchmarkStore.Load());
        });
        if (IsBusy) return;
        _saved = saved;
        var keep = SelectedDrive?.Root ?? Path.GetPathRoot(Environment.SystemDirectory);
        Drives.Clear();
        foreach (var d in drives) Drives.Add(d);
        SelectedDrive = Drives.FirstOrDefault(d => d.Root == keep) ?? Drives.FirstOrDefault();
        if (Drives.Count == 0) Error = L.T("Nenhuma unidade disponível para testar.");
    }

    private void ShowSaved()
    {
        var r = SelectedDrive is null ? null : DiskBenchmarkStore.Find(_saved, SelectedDrive);
        HasResult = r is not null;
        if (r is not null) Show(r, running: false);
    }

    private void Show(DiskBenchmarkResult r, bool running)
    {
        DiskMeasure?[] values = [r.SequentialRead, r.SequentialWrite, r.RandomRead, r.RandomWrite];
        for (var i = 0; i < Cells.Count; i++) Cells[i].Show(values[i], running);
        Summary = running ? "" : DiskBenchmarkService.Interpret(r);
        DateText = running ? "" : L.F("Testado em {0}", r.Date.ToString("g"));
    }

    public static string StageText(DiskBenchmarkStage stage) => stage switch
    {
        DiskBenchmarkStage.Prepare => L.T("Preparando o arquivo temporário…"),
        DiskBenchmarkStage.SequentialRead => L.T("Medindo a leitura sequencial…"),
        DiskBenchmarkStage.SequentialWrite => L.T("Medindo a gravação sequencial…"),
        DiskBenchmarkStage.RandomRead => L.T("Medindo a leitura aleatória…"),
        _ => L.T("Medindo a gravação aleatória…")
    };

    private async Task TestAsync()
    {
        if (SelectedDrive is not { } drive) return;
        var size = SelectedSize.MB;
        Error = "";
        if (!ConfirmDialog.Ask("diskbench.run", L.T("Testar velocidade"),
                L.F("O teste em {0} leva até 30 segundos. Ele cria um arquivo temporário de {1}, grava até {2} no total e apaga o arquivo no fim.",
                    drive.Text, SelectedSize.Text, Format.Bytes((long)size * DiskBenchmarkService.MaxWrittenFactor << 20)),
                L.T("Testar"))) return;

        await RunBusyAsync(StageText(DiskBenchmarkStage.Prepare), async ct =>
        {
            try
            {
                Show(new DiskBenchmarkResult(), running: true);
                HasResult = true;
                Progress = 0;
                var finished = false;
                var progress = new Progress<DiskBenchmarkProgress>(p =>
                {
                    if (finished) return; // aviso atrasado, depois do resultado final
                    BusyText = StageText(p.Stage);
                    Progress = p.Percent;
                    Show(p.Partial, running: true);
                });
                DiskBenchmarkResult result;
                try { result = await DiskBenchmarkService.RunAsync(drive.Root, size, progress, ct); }
                finally { finished = true; }
                await Task.Run(() => DiskBenchmarkStore.Save(result));
                _saved = [result, .. _saved.Where(r => r.VolumeSerial != result.VolumeSerial || r.Root != result.Root)];
                Status(L.F("Teste de velocidade concluído em {0}.", drive.Text));
            }
            catch (DiskBenchmarkException ex)
            {
                Log.Error("Velocidade do disco: teste em " + drive.Root, ex.InnerException ?? ex);
                Error = ex.Message;
            }
            finally { ShowSaved(); }
        });
    }
}

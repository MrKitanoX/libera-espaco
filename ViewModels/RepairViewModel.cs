using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Threading;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Services;
using LiberaEspaco.Views;

namespace LiberaEspaco.ViewModels;

public sealed class RepairToolItem(RepairTool tool, List<string> drives) : ObservableObject
{
    public RepairTool Tool { get; } = tool;
    public string Name => Tool.Name;
    public string Description => Tool.Description;
    public string Glyph => Tool.Glyph;
    public string ActionText => Tool.ActionText;
    public string AccessibleName => Tool.Name + ": " + Tool.ActionText;
    public bool IsMain => Tool.Id == RepairToolId.SystemFiles;

    public string Details => string.Join("  ·  ", new[]
    {
        Tool.Time,
        Tool.RequiresAdmin ? L.T("exige administrador") : "",
        Tool.NeedsRestart ? L.T("exige reiniciar o PC") : ""
    }.Where(s => s.Length > 0));

    public List<string> Drives { get; } = drives;
    private string? _drive = drives.FirstOrDefault(d => Environment.SystemDirectory.StartsWith(d, StringComparison.OrdinalIgnoreCase)) ?? drives.FirstOrDefault();
    public string? Drive { get => _drive; set => Set(ref _drive, value); }

    public bool IsAvailable => (!Tool.RequiresAdmin || MainViewModel.IsElevated) && (!Tool.PerDrive || Drive is not null);
}

public sealed record RepairGroup(string Name, List<RepairToolItem> Items);

public sealed class RepairViewModel : PageViewModel
{
    private const int VisibleLines = 400;
    private readonly RepairService _service = new();
    private readonly Stopwatch _elapsed = new();
    private DispatcherTimer? _timer;
    private RepairSession? _session;
    private int _shownVersion = -1;
    private bool _stopRequested;

    public RepairViewModel()
    {
        RunCommand = new RelayCommand(p => _ = SafeAsync(() => RunToolAsync((RepairToolItem)p!)), p => p is RepairToolItem { IsAvailable: true } && !IsBusy);
        StopCommand = new RelayCommand(Stop, () => IsBusy && !_stopRequested && _session?.CancelMode is RepairCancelMode.Now or RepairCancelMode.AfterStep);
        OpenLogCommand = new RelayCommand(() => ProcessUtil.OpenUrl(LogFile));
        OpenReportCommand = new RelayCommand(OpenReport);
        ClosePanelCommand = new RelayCommand(() => HasRun = false, () => !IsBusy);
    }

    public ObservableCollection<RepairGroup> Groups { get; } = [];
    public bool NeedsAdmin => !MainViewModel.IsElevated;

    public RelayCommand RunCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand OpenLogCommand { get; }
    public RelayCommand OpenReportCommand { get; }
    public RelayCommand ClosePanelCommand { get; }

    // ---------------- painel da execução
    private bool _hasRun;
    public bool HasRun { get => _hasRun; private set => Set(ref _hasRun, value); }
    private string _title = "";
    public string Title { get => _title; private set => Set(ref _title, value); }
    private string _message = "";
    /// <summary>Etapa atual ou, no fim, o resultado.</summary>
    public string Message { get => _message; private set => Set(ref _message, value); }
    private string _state = "";
    /// <summary>Running, Ok, Warning, Failed ou Cancelled.</summary>
    public string State { get => _state; private set => Set(ref _state, value); }
    private string _elapsedText = "";
    public string ElapsedText { get => _elapsedText; private set => Set(ref _elapsedText, value); }
    private string _output = "";
    public string Output { get => _output; private set => Set(ref _output, value); }
    private bool _showOutput;
    public bool ShowOutput { get => _showOutput; set => Set(ref _showOutput, value); }
    private string _stopText = "";
    /// <summary>Texto do botão de parar; vazio quando não dá para parar.</summary>
    public string StopText { get => _stopText; private set => Set(ref _stopText, value); }
    private bool _needsRestart;
    public bool NeedsRestart { get => _needsRestart; private set => Set(ref _needsRestart, value); }
    private string _logFile = "";
    public string LogFile { get => _logFile; private set => Set(ref _logFile, value); }
    private string _reportFile = "";
    public string ReportFile { get => _reportFile; private set => Set(ref _reportFile, value); }

    protected override async Task OnFirstShowAsync()
    {
        var groups = await Task.Run(() =>
        {
            var battery = RepairService.HasBattery();
            return RepairService.Tools().Where(t => battery || t.Id != RepairToolId.BatteryReport)
                .Select(t => new RepairToolItem(t, t.PerDrive ? RepairService.DrivesFor(t.Id) : []))
                .GroupBy(i => i.Tool.Group).Select(g => new RepairGroup(g.Key, g.ToList())).ToList();
        });
        foreach (var g in groups) Groups.Add(g);
    }

    private async Task RunToolAsync(RepairToolItem item)
    {
        var drive = item.Drive ?? "";
        if (IsBusy || !await ConfirmAsync(item, drive) || IsBusy) return;

        await RunBusyAsync(item.Name, async ct =>
        {
            _session = new RepairSession();
            _stopRequested = false;
            _shownVersion = -1;
            Title = item.Tool.PerDrive ? item.Name + " " + drive : item.Name;
            Message = Output = LogFile = ReportFile = "";
            NeedsRestart = false;
            State = "Running";
            HasRun = true;
            _elapsed.Restart();
            _timer ??= NewTimer();
            _timer.Start();
            Refresh();
            var window = Owner;
            if (window is not null) window.Closing += OnWindowClosing;
            try
            {
                var session = _session;
                var result = await Task.Run(() => _service.RunAsync(item.Tool, drive, session, ct));
                Refresh();
                StopText = "";
                Message = result.Message;
                NeedsRestart = result.NeedsRestart;
                LogFile = result.LogFile;
                ReportFile = result.OpenFile;
                State = result.Outcome.ToString();
                Status(item.Name + ": " + result.Message);
                if (ReportFile.Length > 0) OpenReport();
            }
            finally
            {
                if (window is not null) window.Closing -= OnWindowClosing;
                _timer.Stop();
                _elapsed.Stop();
            }
        });
    }

    private static async Task<bool> ConfirmAsync(RepairToolItem item, string drive)
    {
        var tool = item.Tool;
        if (tool.Confirm.Length == 0) return true;
        var key = "repair." + tool.Id;
        var text = tool.PerDrive ? string.Format(tool.Confirm, drive) : tool.Confirm;
        if (tool.Id == RepairToolId.ResetNetwork && await Task.Run(RepairService.StaticIpAdapters) is { Count: > 0 } adapters)
        {
            // chave própria: um "não mostrar mais" anterior não pode esconder este aviso
            key += ".static";
            text = L.F("Este PC usa IP fixo em: {0}. Anote antes de continuar.", string.Join(", ", adapters)) + "\n\n" + text;
        }
        return ConfirmDialog.Ask(key, tool.Name, text, tool.ActionText);
    }

    private DispatcherTimer NewTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        t.Tick += (_, _) => Refresh();
        return t;
    }

    /// <summary>Copia o andamento para a tela. Por tempo, e não por linha, para uma saída rápida não travar a interface.</summary>
    private void Refresh()
    {
        if (_session is not { } s) return;
        ElapsedText = _elapsed.Elapsed.ToString(_elapsed.Elapsed.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");
        Progress = s.Output.Percent;
        Message = _stopRequested && s.CancelMode == RepairCancelMode.AfterStep ? L.T("Vai parar quando esta etapa terminar.") : s.Phase;
        var stop = _stopRequested ? "" : s.CancelMode switch
        {
            RepairCancelMode.Now => L.T("Cancelar"),
            RepairCancelMode.AfterStep => L.T("Parar depois desta etapa"),
            _ => ""
        };
        if (stop != StopText) { StopText = stop; RelayCommand.Refresh(); }
        if (s.Output.Version != _shownVersion)
        {
            _shownVersion = s.Output.Version;
            Output = s.Output.Text(VisibleLines);
        }
    }

    private void Stop()
    {
        _stopRequested = true;
        CancelCommand.Execute(null);
        Refresh();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (e.Cancel || !IsBusy || _session is not { } s) return;
        if (s.CancelMode == RepairCancelMode.Now)
        {
            // cancela e deixa a janela aberta até a ferramenta parar
            e.Cancel = true;
            if (!_stopRequested && ConfirmDialog.Show(Owner, L.T("Reparo em andamento"), L.F("{0} ainda está rodando. Cancele antes de fechar.", Title), L.T("Cancelar o reparo"), cancelText: L.T("Continuar")))
                if (IsBusy) Stop();
            return;
        }
        // sem parar o serviço de impressão ou o Explorador no meio, nem o DISM ou o SFC sem aviso
        e.Cancel = !ConfirmDialog.Show(Owner, L.T("Reparo em andamento"),
            L.F("{0} ainda está rodando. Fechar agora pode deixar o reparo pela metade.", Title), L.T("Fechar mesmo assim"), danger: true, cancelText: L.T("Continuar"));
    }

    /// <summary>Abre pelo Explorador já aberto, para o navegador não herdar os privilégios de administrador.</summary>
    private void OpenReport()
    {
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
            psi.ArgumentList.Add(ReportFile);
            using var p = Process.Start(psi);
        }
        catch (Exception ex) { Log.Error("Falha ao abrir o relatório de bateria", ex); }
    }
}

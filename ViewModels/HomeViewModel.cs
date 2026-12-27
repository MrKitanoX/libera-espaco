using System.Collections.ObjectModel;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;
using LiberaEspaco.Services;

namespace LiberaEspaco.ViewModels;

public sealed class DriveRow
{
    public string Name { get; init; } = "";
    public string Label { get; init; } = "";
    public long Total { get; init; }
    public long Free { get; init; }
    public double UsedPercent => Total > 0 ? (Total - Free) * 100.0 / Total : 0;
    /// <summary>Menos de 10% livre, ou menos de 10 GB sem ser uma partição pequena quase vazia.</summary>
    public bool IsLow => Total > 0 && (UsedPercent > 90 || Free < 10L * 1024 * 1024 * 1024 && UsedPercent > 75);
    public string Title => Label.Length > 0 ? Label + " (" + Name + ")" : Name;
    public string FreeText => L.F("{0} livres de {1}", Format.Bytes(Free), Format.Bytes(Total));
    public string PercentText => UsedPercent.ToString("0") + "%";

    /// <summary>Identificador do volume no histórico.</summary>
    public string VolumeId { get; init; } = "";
    /// <summary>Espaço livre dos últimos 90 dias.</summary>
    public IReadOnlyList<SpaceSample> History { get; init; } = [];
    public bool HasHistory => History.Count >= 2;
    public string ChangeText { get; init; } = "";
    public string ForecastText { get; init; } = "";
    public string HistoryName => L.F("Espaço livre em {0}", Title) + ". " + FreeText + ". " + ChangeText;
}

public sealed class HomeAlert
{
    public string Glyph { get; init; } = "\uE946";
    public string Title { get; init; } = "";
    public string Text { get; init; } = "";
    public string ActionText { get; init; } = "";
    public string Target { get; init; } = "";
    /// <summary>warn, info ou ok.</summary>
    public string Level { get; init; } = "info";
    public bool IsWarn => Level == "warn";
    public bool IsOk => Level == "ok";
}

/// <summary>Página Início: espaço das unidades, quanto dá para liberar, sugestões e o que o LiberaEspaço já fez.</summary>
public sealed class HomeViewModel : PageViewModel
{
    private readonly ShellViewModel _shell;

    public HomeViewModel(ShellViewModel shell)
    {
        _shell = shell;
        RefreshCommand = new RelayCommand(() => _ = RefreshAsync(), () => !IsBusy && !IsAnalyzing);
        GoCommand = new RelayCommand(p => { if (p is string k) _shell.CurrentKey = k; });
    }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand GoCommand { get; }

    public ObservableCollection<DriveRow> Drives { get; } = [];
    public ObservableCollection<HomeAlert> Alerts { get; } = [];
    public bool HasAlerts => Alerts.Count > 0;

    private bool _isAnalyzing;
    public bool IsAnalyzing { get => _isAnalyzing; private set { if (Set(ref _isAnalyzing, value)) RelayCommand.Refresh(); } }

    public string Greeting
    {
        get
        {
            var h = DateTime.Now.Hour;
            return h < 12 ? L.T("Bom dia") : h < 18 ? L.T("Boa tarde") : L.T("Boa noite");
        }
    }

    public string TotalFreedText
    {
        get
        {
            var s = SettingsService.Current.Stats;
            return Format.Bytes(s.CleanedBytes + s.RecycledBytes);
        }
    }

    public string TotalFreedDetail
    {
        get
        {
            var s = SettingsService.Current.Stats;
            return L.F("{0} apagados pelas limpezas • {1} enviados para a Lixeira", Format.Bytes(s.CleanedBytes), Format.Bytes(s.RecycledBytes));
        }
    }

    public string UninstalledText => SettingsService.Current.Stats.ProgramsUninstalled.ToString();

    public string LastCleanupText
    {
        get
        {
            var s = SettingsService.Current.Stats;
            if (s.LastCleanup is not { } d) return L.T("Nunca");
            var days = (DateTime.Now.Date - d.Date).Days;
            return days <= 0 ? L.T("Hoje") : days == 1 ? L.T("Ontem") : L.P(days, "Há {0} dia", "Há {0} dias");
        }
    }

    public string LastCleanupDetail
    {
        get
        {
            var s = SettingsService.Current.Stats;
            return s.LastCleanup is { } d ? L.F("{0} • {1} liberados", d.ToString("g"), Format.Bytes(s.LastCleanupBytes)) : L.T("Faça a primeira limpeza na página Liberar espaço.");
        }
    }

    private string _cleanableText = "…";
    public string CleanableText { get => _cleanableText; private set => Set(ref _cleanableText, value); }

    private string _cleanableDetail = "";
    public string CleanableDetail { get => _cleanableDetail; private set => Set(ref _cleanableDetail, value); }

    private string _alertsSummary = "";
    public string AlertsSummary { get => _alertsSummary; private set => Set(ref _alertsSummary, value); }

    protected override Task OnFirstShowAsync() => RefreshAsync();

    /// <summary>O que muda o resultado da análise e pode acontecer em outra página.</summary>
    private (DateTime?, long, long, int, bool)? _analyzedState;
    private static (DateTime?, long, long, int, bool) CurrentState()
    {
        var s = SettingsService.Current;
        return (s.Stats.LastCleanup, s.Stats.CleanedBytes, s.Stats.RecycledBytes, s.Stats.ProgramsUninstalled, s.Schedule.Enabled);
    }

    /// <summary>Atualiza os números baratos (unidades e estatísticas). Só refaz a análise se algo foi limpo ou agendado desde a última.</summary>
    public void RefreshQuick()
    {
        foreach (var p in new[] { nameof(TotalFreedText), nameof(TotalFreedDetail), nameof(UninstalledText), nameof(LastCleanupText), nameof(LastCleanupDetail), nameof(Greeting) })
            OnPropertyChanged(p);
        if (!IsAnalyzing && _analyzedState is { } state && state != CurrentState()) _ = RefreshAsync();
        else _ = LoadDrivesAsync();
    }

    private Task? _drivesTask;

    /// <summary>Lê as unidades fora da interface (um disco dormindo demora a responder). Uma leitura por vez.</summary>
    private Task LoadDrivesAsync() => _drivesTask is { IsCompleted: false } running ? running : _drivesTask = LoadDrivesCoreAsync();

    private async Task LoadDrivesCoreAsync()
    {
        try
        {
            var rows = await Task.Run(ReadDrives);
            Drives.Clear();
            foreach (var d in rows) Drives.Add(d);
        }
        catch (Exception ex) { Log.Error("Falha ao ler as unidades", ex); }
    }

    private static List<DriveRow> ReadDrives()
    {
        var rows = new List<DriveRow>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                rows.Add(new DriveRow { Name = d.Name.TrimEnd('\\'), Label = d.VolumeLabel, Total = d.TotalSize, Free = d.AvailableFreeSpace, VolumeId = SpaceHistoryService.VolumeId(d.Name) });
            }
            catch { /* unidade que sumiu ou sem permissão */ }
        }
        var today = DateOnly.FromDateTime(DateTime.Now);
        var history = SpaceHistoryService.Record(rows.Select(r => new VolumeReading(r.VolumeId, r.Name, r.Free, r.Total)).ToList(), today);
        return rows.Select(r =>
        {
            var samples = history.GetValueOrDefault(r.VolumeId) ?? [];
            return new DriveRow
            {
                Name = r.Name, Label = r.Label, Total = r.Total, Free = r.Free, VolumeId = r.VolumeId,
                History = samples.Where(s => s.Date > today.AddDays(-90)).ToList(),
                ChangeText = SpaceTrend.ChangeText(SpaceTrend.Compare(samples)),
                ForecastText = SpaceTrend.ForecastText(SpaceTrend.DaysUntilFull(samples))
            };
        }).ToList();
    }

    public async Task RefreshAsync()
    {
        if (IsAnalyzing) return;
        IsAnalyzing = true;
        CleanableText = "…";
        CleanableDetail = "";
        AlertsSummary = L.T("Analisando o computador…");
        var alerts = new List<HomeAlert>();
        Exception? failure = null;
        try
        {
            _analyzedState = CurrentState();
            RefreshQuick();
            await LoadDrivesAsync();

            foreach (var d in Drives.Where(d => d.IsLow))
                alerts.Add(new HomeAlert
                {
                    Level = "warn", Glyph = "\uEDA2", Target = "disco", ActionText = L.T("Analisar disco"),
                    Title = L.F("Pouco espaço em {0}", d.Name),
                    Text = L.F("Restam {0} ({1:0}% livre). Veja o que mais ocupa espaço.", Format.Bytes(d.Free), 100 - d.UsedPercent)
                });

            foreach (var d in await DiskHealthService.GetAlertsAsync())
                alerts.Add(new HomeAlert
                {
                    Level = "warn", Glyph = "\uE7BA", Target = "saude", ActionText = L.T("Ver disco"),
                    Title = L.F("{0} precisa de atenção", d.Name), Text = d.Reason
                });

            // o que dá para limpar com as categorias padrão (mesma análise da página Liberar espaço)
            var cats = await Task.Run(() => CleanupService.BuildCategories().Where(c => c.DefaultSelected && c.IsAvailable && !c.SizeUnknown).ToList());
            await CleanupService.AnalyzeAsync(cats, CancellationToken.None);
            CleanableText = Format.Bytes(cats.Sum(c => c.SizeBytes));
            var top = cats.Where(c => c.SizeBytes > 0).OrderByDescending(c => c.SizeBytes).Take(3).Select(c => c.Name).ToList();
            CleanableDetail = top.Count == 0 ? L.T("Nada para limpar agora.") : string.Join(", ", top) + ".";

            var startup = await StartupService.LoadAsync();
            var enabled = startup.Count(i => i.IsEnabled && i.Source != StartupSource.Service);
            if (enabled >= 8)
                alerts.Add(new HomeAlert
                {
                    Level = enabled >= 15 ? "warn" : "info", Glyph = "\uE7E8", Target = "inicializacao", ActionText = L.T("Revisar"),
                    Title = L.P(enabled, "{0} programa abre com o Windows", "{0} programas abrem com o Windows"),
                    Text = L.T("Desativar os que você não usa deixa o computador ligar mais rápido.")
                });

            var schedule = SettingsService.Current.Schedule;
            var last = SettingsService.Current.Stats.LastCleanup;
            if (!schedule.Enabled && (last is null || (DateTime.Now - last.Value).TotalDays > 30))
                alerts.Add(new HomeAlert
                {
                    Glyph = "\uE823", Target = "limpeza", ActionText = L.T("Agendar"),
                    Title = L.T("Limpeza automática desligada"),
                    Text = L.T("Agende uma limpeza semanal para o espaço não voltar a acabar.")
                });

            var backups = await Task.Run(() =>
            {
                try { return Directory.Exists(Log.BackupDirectory) ? new DirectoryInfo(Log.BackupDirectory).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0; }
                catch { return 0L; }
            });
            if (backups > 1024L * 1024 * 1024)
                alerts.Add(new HomeAlert
                {
                    Glyph = "\uE81C", Target = "backups", ActionText = L.T("Ver backups"),
                    Title = L.F("Backups ocupam {0}", Format.Bytes(backups)),
                    Text = L.T("Exclua os backups antigos que você não vai mais precisar restaurar.")
                });

            if (alerts.Count == 0)
                alerts.Add(new HomeAlert
                {
                    Level = "ok", Glyph = "\uE73E", Title = L.T("Tudo certo por aqui"),
                    Text = L.T("Nenhum problema encontrado. Volte de vez em quando ou agende a limpeza automática.")
                });
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao montar o painel Início", ex);
            failure = ex;
            if (CleanableText == "…") CleanableText = L.T("Não informado");
        }
        finally { IsAnalyzing = false; }

        // mesmo com falha no meio, mostra os alertas que já foram encontrados
        Alerts.Clear();
        foreach (var a in alerts.OrderByDescending(a => a.IsWarn)) Alerts.Add(a);
        OnPropertyChanged(nameof(HasAlerts));
        var warn = alerts.Count(a => a.IsWarn);
        AlertsSummary = failure is not null ? L.T("Não foi possível analisar tudo: ") + failure.Message
            : warn == 0 ? L.T("Nenhum alerta importante.") : L.P(warn, "{0} item pede atenção.", "{0} itens pedem atenção.");
    }
}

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
    public bool IsLow => Total > 0 && (Free < 10L * 1024 * 1024 * 1024 || Free * 100.0 / Total < 10);
    public string Title => Label.Length > 0 ? Label + " (" + Name + ")" : Name;
    public string FreeText => L.F("{0} livres de {1}", Format.Bytes(Free), Format.Bytes(Total));
    public string PercentText => UsedPercent.ToString("0") + "%";
}

public sealed class HomeAlert
{
    public string Glyph { get; init; } = "";
    public string Title { get; init; } = "";
    public string Text { get; init; } = "";
    public string ActionText { get; init; } = "";
    public string Target { get; init; } = "";
    /// <summary>warn, info ou ok.</summary>
    public string Level { get; init; } = "info";
    public bool IsWarn => Level == "warn";
    public bool IsOk => Level == "ok";
}

public sealed class HomeShortcut
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string Text { get; init; } = "";
    public string Glyph { get; init; } = "";
}

/// <summary>Página Início: espaço das unidades, o que o LiberaEspaço já liberou, alertas e atalhos.</summary>
public sealed class HomeViewModel : PageViewModel
{
    private readonly ShellViewModel _shell;

    public HomeViewModel(ShellViewModel shell)
    {
        _shell = shell;
        RefreshCommand = new RelayCommand(() => _ = RefreshAsync(), () => !IsBusy && !IsAnalyzing);
        GoCommand = new RelayCommand(p => { if (p is string k) _shell.CurrentKey = k; });
        Shortcuts =
        [
            new() { Key = "programas", Title = L.T("Desinstalar programas"), Text = L.T("Remove o programa e varre os resquícios."), Glyph = "" },
            new() { Key = "limpeza", Title = L.T("Liberar espaço"), Text = L.T("Temporários, caches, Lixeira e mais."), Glyph = "" },
            new() { Key = "sobras", Title = L.T("Sobras antigas"), Text = L.T("Pastas de programas que já saíram do PC."), Glyph = "" },
            new() { Key = "disco", Title = L.T("Analisador de disco"), Text = L.T("Veja o que ocupa espaço, pasta por pasta."), Glyph = "" },
            new() { Key = "inicializacao", Title = L.T("Inicialização"), Text = L.T("Escolha o que abre com o Windows."), Glyph = "" },
            new() { Key = "atualizacoes", Title = L.T("Atualizações"), Text = L.T("Atualize seus programas pelo winget."), Glyph = "" },
        ];
    }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand GoCommand { get; }

    public ObservableCollection<DriveRow> Drives { get; } = [];
    public ObservableCollection<HomeAlert> Alerts { get; } = [];
    public IReadOnlyList<HomeShortcut> Shortcuts { get; }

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
            return days == 0 ? L.T("Hoje") : days == 1 ? L.T("Ontem") : L.P(days, "Há {0} dia", "Há {0} dias");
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

    private string _alertsSummary = "";
    public string AlertsSummary { get => _alertsSummary; private set => Set(ref _alertsSummary, value); }

    protected override Task OnFirstShowAsync() => RefreshAsync();

    /// <summary>Atualiza os números baratos (unidades e estatísticas) sem refazer a análise.</summary>
    public void RefreshQuick()
    {
        LoadDrives();
        foreach (var p in new[] { nameof(TotalFreedText), nameof(TotalFreedDetail), nameof(UninstalledText), nameof(LastCleanupText), nameof(LastCleanupDetail), nameof(Greeting) })
            OnPropertyChanged(p);
    }

    private void LoadDrives()
    {
        Drives.Clear();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                Drives.Add(new DriveRow { Name = d.Name.TrimEnd('\\'), Label = d.VolumeLabel, Total = d.TotalSize, Free = d.AvailableFreeSpace });
            }
            catch { /* unidade que sumiu ou sem permissão */ }
        }
    }

    public async Task RefreshAsync()
    {
        if (IsAnalyzing) return;
        IsAnalyzing = true;
        RefreshQuick();
        CleanableText = "…";
        AlertsSummary = L.T("Analisando o computador…");
        try
        {
            var alerts = new List<HomeAlert>();

            foreach (var d in Drives.Where(d => d.IsLow))
                alerts.Add(new HomeAlert
                {
                    Level = "warn", Glyph = "", Target = "disco", ActionText = L.T("Analisar disco"),
                    Title = L.F("Pouco espaço em {0}", d.Name),
                    Text = L.F("Restam {0} ({1:0}% livre). Veja o que mais ocupa espaço.", Format.Bytes(d.Free), 100 - d.UsedPercent)
                });

            // o que dá para limpar com as categorias padrão (mesma análise da página Liberar espaço)
            var cats = CleanupService.BuildCategories().Where(c => c.DefaultSelected && c.IsAvailable && !c.SizeUnknown).ToList();
            await CleanupService.AnalyzeAsync(cats, CancellationToken.None);
            var cleanable = cats.Sum(c => c.SizeBytes);
            CleanableText = Format.Bytes(cleanable);
            if (cleanable > 500L * 1024 * 1024)
                alerts.Add(new HomeAlert
                {
                    Level = cleanable > 2L * 1024 * 1024 * 1024 ? "warn" : "info", Glyph = "", Target = "limpeza", ActionText = L.T("Liberar espaço"),
                    Title = L.F("{0} podem ser liberados", Format.Bytes(cleanable)),
                    Text = string.Join(", ", cats.Where(c => c.SizeBytes > 0).OrderByDescending(c => c.SizeBytes).Take(3).Select(c => L.T(c.Name))) + "."
                });

            var startup = await StartupService.LoadAsync();
            var enabled = startup.Count(i => i.IsEnabled && i.Source != StartupSource.Service);
            if (enabled >= 8)
                alerts.Add(new HomeAlert
                {
                    Level = enabled >= 15 ? "warn" : "info", Glyph = "", Target = "inicializacao", ActionText = L.T("Revisar"),
                    Title = L.P(enabled, "{0} programa abre com o Windows", "{0} programas abrem com o Windows"),
                    Text = L.T("Desativar os que você não usa deixa o computador ligar mais rápido.")
                });

            var schedule = SettingsService.Current.Schedule;
            var last = SettingsService.Current.Stats.LastCleanup;
            if (!schedule.Enabled && (last is null || (DateTime.Now - last.Value).TotalDays > 30))
                alerts.Add(new HomeAlert
                {
                    Glyph = "", Target = "limpeza", ActionText = L.T("Agendar"),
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
                    Glyph = "", Target = "backups", ActionText = L.T("Ver backups"),
                    Title = L.F("Backups ocupam {0}", Format.Bytes(backups)),
                    Text = L.T("Exclua os backups antigos que você não vai mais precisar restaurar.")
                });

            if (alerts.Count == 0)
                alerts.Add(new HomeAlert
                {
                    Level = "ok", Glyph = "", Title = L.T("Tudo certo por aqui"),
                    Text = L.T("Nenhum problema encontrado. Volte de vez em quando ou agende a limpeza automática.")
                });

            Alerts.Clear();
            foreach (var a in alerts.OrderByDescending(a => a.IsWarn)) Alerts.Add(a);
            var warn = alerts.Count(a => a.IsWarn);
            AlertsSummary = warn == 0 ? L.T("Nenhum alerta importante.") : L.P(warn, "{0} item pede atenção.", "{0} itens pedem atenção.");
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao montar o painel Início", ex);
            AlertsSummary = L.T("Não foi possível analisar tudo: ") + ex.Message;
        }
        finally { IsAnalyzing = false; }
    }
}

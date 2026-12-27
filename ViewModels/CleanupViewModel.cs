using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;
using LiberaEspaco.Services;
using LiberaEspaco.Views;

namespace LiberaEspaco.ViewModels;

/// <summary>Uma categoria no resumo da limpeza. Part: parte do total, em %.</summary>
public sealed record CleanupSummaryRow(string Name, string Glyph, string SizeText, double Part, string ToolTip);

/// <summary>Resumo mostrado quando a limpeza termina.</summary>
public sealed record CleanupSummary(string Title, string Subtitle, string DriveText, double DrivePercent, string DriveUsedText, IReadOnlyList<CleanupSummaryRow> Rows, string Failures)
{
    public static CleanupSummary Build(CleanupResult r, TimeSpan time, (long Free, long Total)? before, (long Free, long Total)? after)
    {
        var rows = r.Items.Where(i => i.Bytes > 0).OrderByDescending(i => i.Bytes)
            .Select(i => new CleanupSummaryRow(i.Name, i.Glyph, Format.Bytes(i.Bytes), i.Bytes * 100.0 / Math.Max(1, r.BytesFreed), i.Status)).ToList();
        var parts = new List<string> { L.P(r.FilesDeleted, "{0:N0} arquivo apagado", "{0:N0} arquivos apagados") };
        if (r.FilesSkipped > 0) parts.Add(CleanupService.SkippedText(r.FilesSkipped));
        parts.Add(time.TotalSeconds < 60 ? L.F("{0} s", Math.Max(1, (int)time.TotalSeconds)) : L.F("{0} min {1} s", (int)time.TotalMinutes, time.Seconds));
        var used = after is { Total: > 0 } a ? (a.Total - a.Free) * 100.0 / a.Total : double.NaN;
        return new((r.Canceled ? L.T("Cancelada: ") : "") + (r.BytesFreed > 0 ? L.F("{0} liberados", Format.Bytes(r.BytesFreed)) : L.T("Nada para liberar")),
            string.Join("  •  ", parts),
            before is { } b && after is { } n ? L.F("Livre no disco do Windows: {0} antes, {1} agora", Format.Bytes(b.Free), Format.Bytes(n.Free)) : "",
            used, double.IsNaN(used) ? "–" : used.ToString("0") + "%", rows,
            string.Join("\n", r.Items.Where(i => i.Failed).Select(i => i.Name + ": " + i.Status)));
    }
}

public sealed class CleanupViewModel : PageViewModel
{
    private CancellationTokenSource? _analyzeCts;

    public CleanupViewModel()
    {
        CategoriesView = CollectionViewSource.GetDefaultView(Categories);
        CategoriesView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CleanupCategory.Group)));
        Sort = new ListSort(CategoriesView, o => ((CleanupCategory)o).Group, o => ((CleanupCategory)o).Name,
            SortOption.Original(L.T("Ordem padrão")),
            SortOption.By<CleanupCategory>(L.T("Tamanho"), c => c.SizeBytes > 0 ? c.SizeBytes : null, descending: true),
            SortOption.By<CleanupCategory>(L.T("Nome"), c => c.Name));

        RefreshCommand = new RelayCommand(() => _ = AnalyzeAsync(), () => !IsBusy && !IsScanning);
        CloseResultCommand = new RelayCommand(() => Result = null);
        StopScanCommand = new RelayCommand(() => _analyzeCts?.Cancel(), () => IsScanning);
        CleanCommand = new RelayCommand(() => _ = CleanSelectedAsync(), () => !IsBusy && !IsScanning && Categories.Any(c => c.IsSelected && c.IsAvailable));
        SelectDefaultCommand = new RelayCommand(() => { foreach (var c in Categories) c.IsSelected = c.DefaultSelected && c.IsAvailable; });
        SelectAllCommand = new RelayCommand(() => { foreach (var c in Categories) c.IsSelected = c.IsAvailable; });
        SelectNoneCommand = new RelayCommand(() => { foreach (var c in Categories) c.IsSelected = false; });
        SaveScheduleCommand = new RelayCommand(() => _ = SafeAsync(SaveScheduleAsync), () => !IsBusy);
        UseSelectionForScheduleCommand = new RelayCommand(() =>
        {
            ScheduleCategoryIds = Categories.Where(c => c.IsSelected && c.IsAvailable).Select(c => c.Id).ToList();
            ScheduleDirty = true;
        }, () => Categories.Any(c => c.IsSelected && c.IsAvailable));

        var summary = new UiCoalescer(UpdateSummary);
        foreach (var c in CleanupService.BuildCategories())
        {
            c.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(CleanupCategory.IsSelected) or nameof(CleanupCategory.SizeBytes) or nameof(CleanupCategory.IsScanning))
                    summary.Request(); // a análise e a limpeza mudam as categorias fora da thread da interface
            };
            Categories.Add(c);
        }

        LoadSchedule();
        UpdateSummary();
    }

    protected override Task OnFirstShowAsync()
    {
        _ = SafeAsync(UpdateScheduleStatusAsync);
        return AnalyzeAsync();
    }

    public ObservableCollection<CleanupCategory> Categories { get; } = [];
    public ICollectionView CategoriesView { get; }
    public ListSort Sort { get; }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand StopScanCommand { get; }
    public RelayCommand CloseResultCommand { get; }

    private CleanupSummary? _result;
    /// <summary>Resumo da última limpeza, no lugar da lista até o usuário voltar.</summary>
    public CleanupSummary? Result { get => _result; internal set { if (Set(ref _result, value)) OnPropertyChanged(nameof(HasResult)); } }
    public bool HasResult => Result is not null;

    private static (long, long)? WindowsDrive()
    {
        try { var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!); return (d.AvailableFreeSpace, d.TotalSize); }
        catch (IOException) { return null; }
    }
    public RelayCommand CleanCommand { get; }
    public RelayCommand SelectDefaultCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand SelectNoneCommand { get; }
    public RelayCommand SaveScheduleCommand { get; }
    public RelayCommand UseSelectionForScheduleCommand { get; }

    private bool _isScanning;
    public bool IsScanning { get => _isScanning; private set { if (Set(ref _isScanning, value)) RelayCommand.Refresh(); } }

    private string _subtitle = "";
    public string Subtitle { get => _subtitle; private set => Set(ref _subtitle, value); }

    private string _summary = "";
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    private string _report = "";
    public string Report { get => _report; private set => Set(ref _report, value); }

    private long _totalBytes;
    public string TotalText => Format.Bytes(_totalBytes);

    private bool _showSchedule;
    /// <summary>Painel lateral da limpeza automática aberto.</summary>
    public bool ShowSchedule { get => _showSchedule; set => Set(ref _showSchedule, value); }

    private void UpdateSummary()
    {
        var sel = Categories.Where(c => c.IsSelected && c.IsAvailable).ToList();
        var bytes = sel.Sum(c => c.SizeBytes);
        Summary = sel.Count == 0
            ? L.T("Nenhuma categoria selecionada")
            : sel.Count + (sel.Count == 1 ? L.T(" categoria selecionada") : L.T(" categorias selecionadas")) + " • " + Format.Bytes(bytes)
              + (sel.Any(c => c.SizeUnknown) ? L.T(" + WinSxS") : "");
        _totalBytes = Categories.Where(c => c.IsAvailable).Sum(c => c.SizeBytes);
        OnPropertyChanged(nameof(TotalText));
        RelayCommand.Refresh();
    }

    private async Task AnalyzeAsync()
    {
        Result = null;
        _analyzeCts?.Cancel();
        _analyzeCts = new CancellationTokenSource();
        var ct = _analyzeCts.Token;
        IsScanning = true;
        Subtitle = L.T("Analisando o tamanho de cada categoria…");
        foreach (var c in Categories) { c.Status = ""; c.Failed = false; }
        try
        {
            await CleanupService.AnalyzeAsync(Categories, ct);
            Sort.Apply(); // os tamanhos mudaram
            var total = Categories.Where(c => c.IsAvailable).Sum(c => c.SizeBytes);
            Subtitle = total > 0 ? L.F("Até {0} podem ser liberados. Arquivos em uso são pulados.", Format.Bytes(total)) : L.T("Nada para limpar agora.");
        }
        catch (OperationCanceledException) { Subtitle = L.T("Análise cancelada."); }
        catch (Exception ex) { Log.Error("Análise de limpeza falhou", ex); Subtitle = L.T("Erro na análise: ") + ex.Message; }
        finally
        {
            if (_analyzeCts?.Token == ct) IsScanning = false;
            UpdateSummary();
        }
    }

    private async Task CleanSelectedAsync()
    {
        var selected = Categories.Where(c => c.IsSelected && c.IsAvailable).ToList();
        if (selected.Count == 0 || IsBusy) return;

        var bytes = selected.Sum(c => c.SizeBytes);
        var warnings = selected.Where(c => c.Warning.Length > 0).Select(c => c.Warning).Distinct().ToList();
        var msg = L.T("Limpar ") + selected.Count + (selected.Count == 1 ? L.T(" categoria") : L.T(" categorias")) + " (" + Format.Bytes(bytes) + ")?\n\n" +
                  string.Join("\n", selected.Select(c => "• " + c.Name + ": " + c.SizeText)) +
                  (warnings.Count > 0 ? "\n\n" + string.Join("\n", warnings) : "") +
                  L.T("\n\nOs arquivos são apagados definitivamente (não vão para a Lixeira).");
        if (!ConfirmDialog.Ask("cleanup.clean", L.T("Liberar espaço"), msg, L.T("Limpar agora"), danger: true)) return;

        // navegadores abertos travam os arquivos de cache, cookies e histórico
        var procs = selected.SelectMany(c => c.ProcessNames).Distinct().ToList();
        var running = CleanupService.RunningProcesses(procs);
        if (running.Count > 0)
        {
            var names = string.Join(", ", running.Select(CleanupService.BrowserDisplayName));
            var close = ConfirmDialog.Show(Owner, L.T("Navegadores abertos"),
                names + (running.Count == 1 ? L.T(" está aberto") : L.T(" estão abertos")) + L.T(". Enquanto estiverem abertos, parte do cache e dos dados de navegação não pode ser apagada.\n\n") +
                L.T("Fechar agora? Abas abertas costumam ser restauradas quando você abrir o navegador de novo."),
                L.T("Fechar e limpar"), cancelText: L.T("Limpar sem fechar"));
            if (!close) running = [];
        }

        await CleanAsync(selected, running);
    }

    /// <summary>Limpeza pelo ícone perto do relógio: só as categorias recomendadas, sem dados de navegação nem as que pedem um aviso. Devolve o texto da notificação, ou null se o usuário desistiu.</summary>
    public async Task<string?> QuickCleanAsync()
    {
        if (IsBusy || IsScanning) return L.T("Já há uma limpeza ou análise em andamento.");
        await AnalyzeAsync();
        var list = QuickCategories(Categories);
        if (list.Count == 0) return L.T("Nada para limpar agora.");
        if (!ConfirmDialog.Ask("cleanup.quick", L.T("Limpeza rápida"),
                string.Join("\n", list.Select(c => "• " + c.Name + ": " + c.SizeText)) + L.T("\n\nOs arquivos são apagados definitivamente (não vão para a Lixeira)."), L.T("Limpar agora"), danger: true)) return null;
        Report = "";
        await CleanAsync(list, []);
        return Report.Length > 0 ? Report : L.T("A limpeza não terminou. Abra o LiberaEspaço para ver o que houve.");
    }

    internal static List<CleanupCategory> QuickCategories(IEnumerable<CleanupCategory> all)
        => all.Where(c => c.DefaultSelected && c.IsAvailable && c.Warning.Length == 0 && c.Group != L.T(CleanupService.GroupPrivacy) && c.SizeBytes > 0).ToList();

    private async Task CleanAsync(List<CleanupCategory> selected, List<string> running)
    {
        await RunBusyAsync(L.T("Preparando a limpeza…"), async ct =>
        {
            if (running.Count > 0) await Task.Run(() => CleanupService.CloseProcesses(running), ct);
            var (before, clock) = (WindowsDrive(), System.Diagnostics.Stopwatch.StartNew());
            var r = await CleanupService.CleanAsync(selected, TextProgress(), ct);
            Result = CleanupSummary.Build(r, clock.Elapsed, before, WindowsDrive());
            // cancelar no meio não desfaz o que já foi apagado: o total liberado vale do mesmo jeito
            SettingsService.AddCleaned(r.BytesFreed);
            Report = (r.Canceled ? L.T("Cancelada: ") : "") + Format.Bytes(r.BytesFreed) + L.T(" liberados • ") + L.P(r.FilesDeleted, "{0:N0} arquivo apagado", "{0:N0} arquivos apagados") +
                     (r.FilesSkipped > 0 ? " • " + CleanupService.SkippedText(r.FilesSkipped) : "");
            Status((r.Canceled ? L.T("Limpeza: ") : L.T("Limpeza concluída: ")) + Report);
            Log.Info("Limpeza: " + Report);
        });
        UpdateSummary();
    }

    // ------------------------------------------------------------------------------------------------ agendamento

    public IReadOnlyList<KeyValuePair<string, string>> Frequencies { get; } =
    [
        new("daily", L.T("Todos os dias")),
        new("weekly", L.T("Toda semana")),
        new("monthly", L.T("Todo mês")),
    ];

    public IReadOnlyList<KeyValuePair<int, string>> WeekDays { get; } =
        ScheduledCleanup.DayLabels.Select((d, i) => new KeyValuePair<int, string>(i, d)).ToList();

    public IReadOnlyList<KeyValuePair<int, string>> MonthDays { get; } =
        Enumerable.Range(1, 28).Select(d => new KeyValuePair<int, string>(d, L.T("dia ") + d)).ToList();

    public IReadOnlyList<string> Times { get; } =
        Enumerable.Range(0, 48).Select(i => TimeSpan.FromMinutes(i * 30).ToString(@"hh\:mm")).ToList();

    private bool _scheduleEnabled;
    public bool ScheduleEnabled { get => _scheduleEnabled; set { if (Set(ref _scheduleEnabled, value)) ScheduleDirty = true; } }

    private KeyValuePair<string, string> _frequency;
    public KeyValuePair<string, string> Frequency
    {
        get => _frequency;
        set
        {
            if (!Set(ref _frequency, value)) return;
            OnPropertyChanged(nameof(IsWeekly));
            OnPropertyChanged(nameof(IsMonthly));
            ScheduleDirty = true;
        }
    }
    public bool IsWeekly => Frequency.Key == "weekly";
    public bool IsMonthly => Frequency.Key == "monthly";

    private KeyValuePair<int, string> _weekDay;
    public KeyValuePair<int, string> WeekDay { get => _weekDay; set { if (Set(ref _weekDay, value)) ScheduleDirty = true; } }

    private KeyValuePair<int, string> _monthDay;
    public KeyValuePair<int, string> MonthDay { get => _monthDay; set { if (Set(ref _monthDay, value)) ScheduleDirty = true; } }

    private string _time = "12:00";
    public string Time { get => _time; set { if (Set(ref _time, value)) ScheduleDirty = true; } }

    private List<string> _scheduleCategoryIds = [];
    public List<string> ScheduleCategoryIds
    {
        get => _scheduleCategoryIds;
        private set
        {
            _scheduleCategoryIds = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ScheduleCategoriesText));
            OnPropertyChanged(nameof(ScheduleCountText));
        }
    }

    public string ScheduleCountText => ScheduleCategoryIds.Count == 0 ? L.T("Nada escolhido") : L.P(ScheduleCategoryIds.Count, "{0} categoria", "{0} categorias");

    public string ScheduleCategoriesText
    {
        get
        {
            var names = Categories.Where(c => ScheduleCategoryIds.Contains(c.Id)).Select(c => c.Name).ToList();
            return names.Count == 0 ? L.T("Nenhuma categoria escolhida. Marque as categorias na lista e clique em \"Usar o que está marcado na lista\".") : string.Join(", ", names);
        }
    }

    private bool _scheduleDirty;
    public bool ScheduleDirty { get => _scheduleDirty; private set => Set(ref _scheduleDirty, value); }

    private string _scheduleStatus = "";
    public string ScheduleStatus { get => _scheduleStatus; private set => Set(ref _scheduleStatus, value); }

    private void LoadSchedule()
    {
        var s = SettingsService.Current.Schedule;
        _scheduleEnabled = s.Enabled;
        _frequency = Frequencies.FirstOrDefault(f => f.Key == s.Frequency, Frequencies[1]);
        _weekDay = WeekDays[Math.Clamp(s.Day, 0, 6)];
        _monthDay = MonthDays[Math.Clamp(s.Day, 1, 28) - 1];
        _time = Times.Contains(s.Time) ? s.Time : "12:00";
        _scheduleCategoryIds = s.Categories.Count > 0
            ? s.Categories.ToList()
            : Categories.Where(c => c.DefaultSelected && c.Group != L.T(CleanupService.GroupPrivacy)).Select(c => c.Id).ToList();
        _scheduleDirty = false;
        // consultar o Agendador é lento: fica para a primeira vez que a página abre
        ScheduleStatus = s.Enabled ? "" : L.T("Desativada.");
    }

    private async Task UpdateScheduleStatusAsync()
    {
        var s = SettingsService.Current.Schedule;
        var exists = s.Enabled && await Task.Run(ScheduledCleanup.TaskExists);
        ScheduleStatus = !s.Enabled
            ? L.T("Desativada.")
            : (exists ? L.T("Ativa: ") + ScheduledCleanup.Describe(s) + "." : L.T("Configurada, mas a tarefa do Windows não foi encontrada. Salve de novo para recriá-la."))
              + (s.LastRun is { } lr ? L.T("\nÚltima execução: ") + lr.ToString(L.T("dd/MM/yyyy HH:mm")) + " (" + s.LastResult + ")." : L.T("\nAinda não executou."));
    }

    private async Task SaveScheduleAsync()
    {
        var s = SettingsService.Current.Schedule;
        if (ScheduleEnabled && ScheduleCategoryIds.Count == 0)
        {
            ConfirmDialog.Show(Owner, L.T("Limpeza automática"), L.T("Escolha pelo menos uma categoria: marque na lista e clique em \"Usar o que está marcado na lista\"."), "OK", info: true);
            return;
        }
        var preview = new ScheduleSettings
        {
            Enabled = ScheduleEnabled,
            Frequency = Frequency.Key ?? "weekly",
            Day = (Frequency.Key ?? "weekly") == "monthly" ? MonthDay.Key : WeekDay.Key,
            Time = Time
        };
        var ask = ScheduleEnabled
            ? ConfirmDialog.Ask("cleanup.schedule-on", L.T("Limpeza automática"),
                L.T("Agendar a limpeza automática: ") + ScheduledCleanup.Describe(preview) + L.T(".\n\nCategorias: ") + ScheduleCategoriesText +
                L.T("\n\nNesse horário o Windows abre o LiberaEspaço em segundo plano, que apaga definitivamente os arquivos dessas categorias sem perguntar de novo."),
                L.T("Agendar"))
            : !s.Enabled || ConfirmDialog.Ask("cleanup.schedule-off", L.T("Limpeza automática"),
                L.T("Desativar a limpeza automática? A tarefa agendada do Windows será removida."), L.T("Desativar"));
        if (!ask) return;

        preview.Categories = ScheduleCategoryIds.ToList();
        string? error = null;
        await RunBusyAsync(L.T("Salvando o agendamento…"), ct => Task.Run(() => error = preview.Enabled ? ScheduledCleanup.CreateTask(preview) : ScheduledCleanup.DeleteTask(), ct));
        if (error is not null)
        {
            // as configurações só mudam se o Windows aceitou a tarefa
            ConfirmDialog.Show(Owner, L.T("Não foi possível salvar o agendamento"), error, "OK", info: true);
            return;
        }
        s.Enabled = preview.Enabled;
        s.Frequency = preview.Frequency;
        s.Day = preview.Day;
        s.Time = preview.Time;
        s.Categories = preview.Categories;
        SettingsService.Save();
        ScheduleDirty = false;
        await UpdateScheduleStatusAsync();
        Status(s.Enabled ? L.T("Limpeza automática agendada: ") + ScheduledCleanup.Describe(s) + "." : L.T("Limpeza automática desativada."));
    }
}

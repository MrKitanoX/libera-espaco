using LiberaEspaco.Infrastructure;
using LiberaEspaco.Services;
using LiberaEspaco.Views;

namespace LiberaEspaco.ViewModels;

/// <summary>Um serviço de DNS na página Internet.</summary>
public sealed class DnsChoice(DnsProvider provider) : ObservableObject
{
    public DnsProvider Provider { get; } = provider;
    public string Id => Provider.Id;
    public string Name => Provider.Name;
    public string Description => Provider.Description;
    public string? Tooltip => Provider.V4.Count == 0 ? null : string.Join("\n", Provider.V4.Concat(Provider.V6));

    private bool _isSelected, _isCurrent, _isFastest;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }
    public bool IsFastest { get => _isFastest; set => Set(ref _isFastest, value); }

    private string _timeText = "";
    public string TimeText { get => _timeText; set => Set(ref _timeText, value); }
}

public sealed class DnsViewModel : PageViewModel
{
    private DnsState? _state;

    public DnsViewModel()
    {
        var providers = DnsService.Providers();
        Choices = [.. providers.Select(p => new DnsChoice(p)), new DnsChoice(new DnsProvider(DnsService.CustomId, L.T("Outro servidor"), L.T("Digite os endereços."), [], []))];
        foreach (var c in Choices) c.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(DnsChoice.IsSelected) && c.IsSelected) SelectionChanged(); };
        ApplyCommand = new RelayCommand(() => _ = ApplyAsync(), () => CanApply);
        CompareCommand = new RelayCommand(() => _ = CompareAsync(), () => !IsBusy && _state is not null);
        UndoCommand = new RelayCommand(() => _ = UndoAsync(), () => !IsBusy && CanUndo);
    }

    public IReadOnlyList<DnsChoice> Choices { get; }
    public RelayCommand ApplyCommand { get; }
    public RelayCommand CompareCommand { get; }
    public RelayCommand UndoCommand { get; }
    public bool NeedsAdmin => !MainViewModel.IsElevated;

    private DnsChoice? Selected => Choices.FirstOrDefault(c => c.IsSelected);
    public bool IsCustom => Selected?.Id == DnsService.CustomId;

    private string _custom1 = "", _custom2 = "";
    public string Custom1 { get => _custom1; set { if (Set(ref _custom1, value)) RelayCommand.Refresh(); } }
    public string Custom2 { get => _custom2; set { if (Set(ref _custom2, value)) RelayCommand.Refresh(); } }

    private string _currentText = "", _message = "";
    public string CurrentText { get => _currentText; private set => Set(ref _currentText, value); }
    public string Message { get => _message; private set => Set(ref _message, value); }
    private bool _isError;
    public bool IsError { get => _isError; private set => Set(ref _isError, value); }

    public bool CanUndo => !NeedsAdmin && _state is not null && SettingsService.Current.DnsBackup is { } b && b.AdapterId == _state.AdapterId
                           && !(b.V4.SequenceEqual(_state.Manual4) && b.V6.SequenceEqual(_state.Manual6));

    private bool CanApply => !IsBusy && !NeedsAdmin && _state is not null && Selected is { } s && (s.Id == DnsService.CustomId ? Custom() is not null : !s.IsCurrent);

    /// <summary>Endereços digitados, ou null se algum for inválido ou faltar.</summary>
    private (List<string> V4, List<string> V6)? Custom()
    {
        var typed = new[] { Custom1, Custom2 }.Where(t => t.Trim().Length > 0).ToList();
        var servers = typed.Select(DnsService.Normalize).ToList();
        if (servers.Count == 0 || servers.Contains(null)) return null;
        var unique = servers.Select(s => s!).Distinct().ToList();
        // só IPv6 deixaria o IPv4 sem o servidor escolhido
        var v4 = unique.Where(s => !s.Contains(':')).ToList();
        return v4.Count == 0 ? null : (v4, unique.Where(s => s.Contains(':')).ToList());
    }

    private void SelectionChanged()
    {
        OnPropertyChanged(nameof(IsCustom));
        RelayCommand.Refresh();
    }

    protected override Task OnFirstShowAsync() => RefreshAsync();

    public async Task RefreshAsync()
    {
        Show(await Task.Run(DnsService.Read));
    }

    private void Show(DnsState? state)
    {
        _state = state;
        var providers = Choices.Where(c => c.Id != DnsService.CustomId).Select(c => c.Provider).ToList();
        var current = state is null ? null : DnsService.Identify(providers, state)?.Id ?? DnsService.CustomId;
        foreach (var c in Choices) c.IsCurrent = c.Id == current;
        if (Selected is null && Choices.FirstOrDefault(c => c.IsCurrent) is { } now) now.IsSelected = true;
        if (state is not null && current == DnsService.CustomId && Custom1.Length == 0)
        {
            var manual = state.Manual4.Concat(state.Manual6).ToList();
            Custom1 = manual.ElementAtOrDefault(0) ?? "";
            Custom2 = manual.ElementAtOrDefault(1) ?? "";
        }
        CurrentText = state is null ? L.T("Sem conexão com a internet")
            : L.T("Em uso:") + " " + (current == DnsService.CustomId ? "" : Choices.First(c => c.Id == current).Name + "  •  ") + string.Join(", ", state.InUse.Take(2));
        if (NeedsAdmin && Message.Length == 0) Say(L.T("Abra o LiberaEspaço como administrador para trocar."));
        OnPropertyChanged(nameof(CanUndo));
        RelayCommand.Refresh();
    }

    private void Say(string text, bool error = false) { IsError = error; Message = text; }

    // ------------------------------------------------------------------------------------------------ ações

    private Task CompareAsync() => RunBusyAsync(L.T("Comparando os servidores…"), async ct =>
    {
        Say(L.T("Comparando os servidores…"));
        foreach (var c in Choices) { c.TimeText = ""; c.IsFastest = false; }
        try
        {
            var state = await Task.Run(DnsService.Read, ct);
            Show(state);
            var jobs = Choices.Select(c => (Choice: c, Server: c.Id switch
            {
                DnsService.AutomaticId => state?.Automatic.FirstOrDefault(),
                DnsService.CustomId => Custom()?.V4.FirstOrDefault(),
                _ => c.Provider.V4[0]
            })).Where(j => j.Server is not null).ToList();
            var results = await Task.WhenAll(jobs.Select(async j =>
            {
                var ms = await DnsService.MeasureAsync(j.Server!, 7, ct);
                j.Choice.TimeText = ms is { } v ? v.ToString(v < 10 ? "0.0" : "0") + " ms" : L.T("sem resposta");
                return (j.Choice, Ms: ms);
            }));
            var best = results.Where(r => r.Ms is not null).OrderBy(r => r.Ms).Select(r => r.Choice).FirstOrDefault();
            if (best is null) { Say(L.T("Nenhum servidor respondeu nesta rede."), true); return; }
            best.IsFastest = true;
            Say(L.F("{0} respondeu mais rápido agora. Isso muda o tempo para começar a abrir um site, não a velocidade de download.", best.Name));
        }
        catch { Say(""); throw; }
    }, readOnly: true);

    private async Task ApplyAsync()
    {
        if (!CanApply || Selected is not { } choice || _state is not { } state) return;
        var (v4, v6) = choice.Id == DnsService.CustomId ? Custom()!.Value : (choice.Provider.V4.ToList(), choice.Provider.V6.ToList());
        var target = v4.Count == 0 ? choice.Name : choice.Name + " (" + string.Join(", ", v4.Concat(v6).Take(2)) + ")";
        if (!ConfirmDialog.Ask("internet.dns", L.T("Trocar o servidor DNS"),
                L.F("Usar {0} na conexão \"{1}\"?", target, state.AdapterName) + "\n\n" + L.T("O servidor é testado antes. Se os sites pararem de abrir, a configuração anterior volta sozinha. Em redes de empresa ou com VPN, endereços internos podem deixar de funcionar."),
                L.T("Trocar DNS"))) return;
        await ChangeAsync(state, v4, v6, L.F("Pronto: agora o DNS é {0}.", choice.Name));
    }

    private async Task UndoAsync()
    {
        if (_state is not { } state || SettingsService.Current.DnsBackup is not { } backup) return;
        await ChangeAsync(state, backup.V4, backup.V6, L.T("A configuração anterior de DNS voltou."));
    }

    private Task ChangeAsync(DnsState state, IReadOnlyList<string> v4, IReadOnlyList<string> v6, string done) => RunBusyAsync(L.T("Trocando o DNS…"), async ct =>
    {
        Say(L.T("Trocando o DNS…"));
        try
        {
            var error = await DnsService.ApplyAsync(state, v4, v6, ct);
            Say(error ?? done, error is not null);
            Status(Message);
        }
        catch { Say(""); throw; }
        finally
        {
            foreach (var c in Choices) c.IsSelected = false;
            await RefreshAsync();
        }
    });
}

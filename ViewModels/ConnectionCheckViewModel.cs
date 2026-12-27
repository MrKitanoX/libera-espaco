using LiberaEspaco.Infrastructure;
using LiberaEspaco.Services;

namespace LiberaEspaco.ViewModels;

/// <summary>Diagnóstico da conexão na página Internet.</summary>
public sealed class ConnectionCheckViewModel : PageViewModel
{
    public ConnectionCheckViewModel() => RunCommand = new RelayCommand(() => _ = RunAsync(), () => !IsBusy);

    public RelayCommand RunCommand { get; }

    private CheckReport? _report;
    public CheckReport? Report { get => _report; internal set { if (Set(ref _report, value)) { OnPropertyChanged(nameof(HasReport)); OnPropertyChanged(nameof(ShowHint)); } } }
    public bool HasReport => Report is not null;
    public bool ShowHint => Report is null;

    private Task RunAsync() => RunBusyAsync(L.T("Testando a conexão…"), async ct =>
    {
        Report = null;
        var r = await ConnectionCheck.RunAsync(ct);
        Report = r;
        Status(r.Title + ".");
        Log.Info("Diagnóstico da conexão: " + r.Title + " (" + string.Join("; ", r.Steps.Select(s => s.Name + ": " + s.Detail)) + ")");
    }, readOnly: true);
}

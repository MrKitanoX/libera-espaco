using System.Windows;
using LiberaEspaco.Services;

namespace LiberaEspaco.Infrastructure;

/// <summary>Texto da barra de status, compartilhado por todas as páginas.</summary>
public static class AppStatus
{
    public static event Action<string>? Changed;
    public static void Set(string text) => Changed?.Invoke(text);
}

/// <summary>Base das páginas: estado de ocupado, progresso, cancelamento e acesso à janela para diálogos.</summary>
public abstract class PageViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;

    protected PageViewModel()
    {
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy && _cts is not null);
    }

    public RelayCommand CancelCommand { get; }

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; protected set { if (Set(ref _isBusy, value)) RelayCommand.Refresh(); } }

    private string _busyText = "";
    public string BusyText { get => _busyText; protected set => Set(ref _busyText, value); }

    private double _progress = -1;
    /// <summary>0..100, ou negativo para indeterminado.</summary>
    public double Progress
    {
        get => _progress;
        protected set { if (Set(ref _progress, value)) OnPropertyChanged(nameof(IsIndeterminate)); }
    }
    public bool IsIndeterminate => Progress < 0;

    private bool _loadedOnce;
    /// <summary>Chamado ao abrir a página pela primeira vez.</summary>
    public void EnsureLoaded()
    {
        if (_loadedOnce) return;
        _loadedOnce = true;
        _ = SafeAsync(OnFirstShowAsync);
    }

    protected virtual Task OnFirstShowAsync() => Task.CompletedTask;

    protected static Window? Owner => Application.Current?.MainWindow;

    protected static void Status(string text) => AppStatus.Set(text);

    protected static void Ui(Action a)
    {
        var d = Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) a(); else d.BeginInvoke(a);
    }

    /// <summary>Executa um trabalho longo com indicador de ocupado e cancelamento.</summary>
    protected async Task RunBusyAsync(string text, Func<CancellationToken, Task> work)
    {
        if (IsBusy) return;
        _cts = new CancellationTokenSource();
        IsBusy = true;
        BusyText = text;
        Progress = -1;
        try { await work(_cts.Token); }
        catch (OperationCanceledException) { Status(L.T("Operação cancelada.")); }
        catch (Exception ex)
        {
            Log.Error("Falha em " + GetType().Name, ex);
            Status(L.T("Erro: ") + ex.Message);
        }
        finally
        {
            IsBusy = false;
            _cts = null;
            Progress = -1;
            RelayCommand.Refresh();
        }
    }

    protected static async Task SafeAsync(Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex) { Log.Error("Falha ao carregar página", ex); Status("Erro: " + ex.Message); }
    }

    protected IProgress<string> TextProgress() => new Progress<string>(s => BusyText = s);
}

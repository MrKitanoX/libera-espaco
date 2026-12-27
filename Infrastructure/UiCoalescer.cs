using System.Windows;
using System.Windows.Threading;

namespace LiberaEspaco.Infrastructure;

/// <summary>
/// Junta vários pedidos seguidos numa única execução na thread da interface. Marcar 5 mil itens de uma vez dispara 5 mil avisos,
/// e recalcular o total a cada um travaria a janela.
/// </summary>
public sealed class UiCoalescer(Action action)
{
    private int _pending;

    public void Request()
    {
        if (Interlocked.Exchange(ref _pending, 1) == 1) return;
        var d = Application.Current?.Dispatcher;
        if (d is null) Run(); else d.BeginInvoke(Run, DispatcherPriority.DataBind);
    }

    private void Run()
    {
        Interlocked.Exchange(ref _pending, 0);
        action();
    }
}
